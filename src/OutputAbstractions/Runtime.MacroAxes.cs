using System.Globalization;

namespace SharpSticks.OutputAbstractions;

// Output axes that steps of macros move. What changed last counts: a step holds the axis until its route gets a new value. A runtime without
// such a step pays one check in each frame.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>How far an input has to move until its route takes the axis back. Less is the trembling of a stick that nobody touches.</summary>
	private const double TakeoverDistance = 0.02;

	/// <summary>One output axis that steps can move.</summary>
	private sealed class MacroAxis(ITimeSource time, TOutputDevice device, Axis axis) : IOutputAxisMover
	{
		private double _From;
		private double _To;
		private long _StartedAt;
		private long _DurationTicks;

		public TOutputDevice Device { get; } = device;
		public Axis Axis { get; } = axis;

		/// <summary>In <see cref="LayerRoutingTable.AxisOutputs"/>. Negative if no route has it in any layer.</summary>
		public int Place { get; init; } = -1;

		/// <summary>The inputs of each route to this axis, by route: a merged one has several. Empty for all other routes.</summary>
		public int[][] Inputs { get; init; } = [];

		/// <summary>Where those inputs were when the step began.</summary>
		public double[] Bases { get; init; } = [];

		/// <summary>It goes there in a pause, if no route has the axis.</summary>
		public BlockedAxisOutput? WhilePaused { get; set; }

		/// <summary>A step has put it somewhere, and nothing else has taken it since.</summary>
		public bool IsHeld { get; private set; }

		public bool IsMoving { get; private set; }

		/// <summary>The step was in this frame.</summary>
		public bool IsNew { get; set; }

		/// <summary>The inputs have to be read once more before they can take over.</summary>
		public bool NeedsBases { get; set; }

		/// <summary>Where the step wants it now.</summary>
		public double Position { get; private set; }

		/// <summary>The last value that anybody has given the output. Steps start from there.</summary>
		public double Last { get; set; }

		/// <summary>The output has <see cref="Position"/> already.</summary>
		public bool IsWritten { get; set; }

		public void MoveTo(double position, long durationTicks)
		{
			_From = IsHeld ? Position : Last;
			_To = position;
			_StartedAt = time.GetTimestamp();
			_DurationTicks = durationTicks;
			Position = durationTicks == 0 ? position : _From;
			IsHeld = true;
			IsMoving = durationTicks != 0;
			IsNew = true;
			IsWritten = false;
		}

		/// <summary>Where it is now.</summary>
		public void Stop() => IsMoving = false;

		public void Advance()
		{
			if (!IsMoving)
			{
				return;
			}

			var share = (time.GetTimestamp() - _StartedAt) / (double)_DurationTicks;
			IsMoving = share < 1.0;
			Position = IsMoving ? _From + (_To - _From) * share : _To;
			IsWritten = false;
		}

		public void LetGo()
		{
			IsHeld = false;
			IsMoving = false;
			IsNew = false;
			IsWritten = false;
		}

		/// <summary>No frame has run for that long, and the output may be somewhere else since.</summary>
		public void Skip(long ticks)
		{
			_StartedAt += ticks;
			IsWritten = false;
		}

		/// <summary>After <see cref="HoldAt"/>: the rest of the way, with the same clock.</summary>
		public void GoOnAs(MacroAxis before)
		{
			IsMoving = before.IsMoving;
			(_From, _To, _StartedAt, _DurationTicks) = (before._From, before._To, before._StartedAt, before._DurationTicks);
		}

		/// <summary>It was held there before this runtime began.</summary>
		public void HoldAt(double position)
		{
			Last = position;
			Position = position;
			IsHeld = true;
			NeedsBases = true;
			IsWritten = false;
		}
	}

	private MacroAxis[]? _MacroAxes;

	IOutputAxisMover? IRuntimeContext.TryGetAxisMover(OutputAxisBinding axis)
	{
		if (_AxisSourceRegistry is null)
		{
			throw RegistrationClosed();
		}

		foreach (var known in _MacroAxes ?? [])
		{
			if (known.Device.DeviceId == axis.OutputDeviceId && known.Axis == axis.Axis)
			{
				return known;
			}
		}

		if (!_OutputDevicesById.TryGetValue(axis.OutputDeviceId, out var device))
		{
			return null;
		}

		var inputs = new int[_AxisRoutes.Length][];
		var most = 0;
		for (var index = 0; index < inputs.Length; index++)
		{
			var route = _AxisRoutes[index];
			inputs[index] = ReferenceEquals(route.OutputDevice, device) && route.OutputAxis == axis.Axis ? InputsOf(route) : [];
			most = Math.Max(most, inputs[index].Length);
		}

		var moved = new MacroAxis(_Time, device, axis.Axis)
		{
			Place = PlaceOf(device, axis.Axis),
			Inputs = inputs,
			Bases = new double[most],
		};
		foreach (var route in _AxisRoutes)
		{
			if (ReferenceEquals(route.OutputDevice, device) && route.OutputAxis == axis.Axis)
			{
				route.Moved = moved;
				route.HasDetour = true;
			}
		}

		_FrameRequest ??= new();
		_MacroAxes = [..(_MacroAxes ?? []), moved];
		return moved;
	}

	private int PlaceOf(TOutputDevice device, Axis axis)
	{
		var outputs = _LayerTable.AxisOutputs;
		for (var place = 0; place < outputs.Length; place++)
		{
			if (ReferenceEquals(_AxisRoutes[outputs[place]].OutputDevice, device) && _AxisRoutes[outputs[place]].OutputAxis == axis)
			{
				return place;
			}
		}

		return -1;
	}

	private int[] InputsOf(OutputAxisRoute route)
	{
		using var slots = new PooledList<int>();
		slots.Add(route.SourceSlot.Index);
		using var steps = new PooledList<IAxisModifier>();
		ModifierChain.AddSteps(route.Modifier, steps);
		foreach (var step in steps)
		{
			if (step is MergeAxesModifier merged)
			{
				slots.Add(RegisterAxisSource(merged.Second).Index);
			}
		}

		return [..slots.Span];
	}

	/// <summary>Before the routes, which then leave the axes alone that are still held.</summary>
	private void StepMacroAxes(MacroAxis[] moved)
	{
		foreach (var axis in moved)
		{
			if (!axis.IsHeld)
			{
				continue;
			}

			var route = RouteTo(axis);
			if (axis.IsNew || axis.NeedsBases)
			{
				TakeBases(axis, route);
				// It doesn't wait for its route any longer.
				if (axis.IsNew && axis.Place >= 0)
				{
					_AxisRoutes[_LayerTable.AxisOutputs[axis.Place]].Smoothed?.Start?.End();
				}
			}
			else if (route >= 0 && HasInputMoved(axis, route))
			{
				axis.LetGo();
				continue;
			}

			axis.IsNew = false;
			axis.Advance();
			if (axis.IsMoving)
			{
				_FrameRequest!.IsWanted = true;
			}

			WriteMoved(axis);
		}
	}

	/// <summary>After the routes were recorded: their axes are somewhere else than they say.</summary>
	private void TraceMacroAxes(RuntimeTrace trace)
	{
		foreach (var axis in _MacroAxes ?? [])
		{
			if (axis.IsHeld && RouteTo(axis) is >= 0 and var route)
			{
				trace.RecordPosition(route, AxisArithmetic.Output(axis.Position));
			}
		}
	}

	/// <summary>Writes only what is new.</summary>
	private void WriteMoved(MacroAxis axis)
	{
		if (axis.IsWritten || axis.Device.IsReleased)
		{
			return;
		}

		axis.IsWritten = true;
		axis.Last = axis.Position;
		if (axis.Place >= 0 && _AxisRoutes[_LayerTable.AxisOutputs[axis.Place]].Smoothed is { } smoothed)
		{
			smoothed.Target = axis.Position;
		}
		else
		{
			axis.Device.SetAxisValue(axis.Axis, axis.Position);
		}
	}

	/// <returns>The route that has the axis in the active layer, or a negative number.</returns>
	private int RouteTo(MacroAxis axis) => axis.Place < 0 ? -1 : _ActiveSelection.Outputs[axis.Place].Route;

	private void TakeBases(MacroAxis axis, int route)
	{
		axis.NeedsBases = false;
		if (route < 0)
		{
			return;
		}

		var inputs = axis.Inputs[route];
		for (var index = 0; index < inputs.Length; index++)
		{
			axis.Bases[index] = _AxisValues[inputs[index]];
		}
	}

	private bool HasInputMoved(MacroAxis axis, int route)
	{
		var inputs = axis.Inputs[route];
		for (var index = 0; index < inputs.Length; index++)
		{
			if (_AxisAvailable[inputs[index]] && Math.Abs(_AxisValues[inputs[index]] - axis.Bases[index]) > TakeoverDistance)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>A route or the layer wants the axis somewhere, and it is smoothed or a step can move it.</summary>
	private static void WriteWithDetour(OutputAxisRoute route, double position)
	{
		if (route.Moved is { } moved)
		{
			if (moved.IsHeld)
			{
				return;
			}

			moved.Last = Math.Clamp(position, -1.0, 1.0);
		}

		if (route.Smoothed is { } smoothed)
		{
			smoothed.Target = position;
		}
		else
		{
			route.OutputDevice.SetAxisValue(route.OutputAxis, position);
		}
	}

	/// <summary>The layer has changed what it wants of an axis.</summary>
	/// <param name="place">In <see cref="LayerRoutingTable.AxisOutputs"/>.</param>
	/// <param name="staysWithoutRoute">The new layer has no route for it and leaves it where it is.</param>
	/// <returns>Whether a step has it, and keeps it.</returns>
	private bool KeepsMoved(int place, bool staysWithoutRoute)
	{
		if (HeldAt(place) is not { } axis)
		{
			return false;
		}

		// A step that came in the same frame as the change, or because of it, is the later one.
		if (axis.IsNew || staysWithoutRoute)
		{
			axis.NeedsBases = true;
			return true;
		}

		axis.LetGo();
		return false;
	}

	/// <returns>Null if no step has the axis.</returns>
	private MacroAxis? HeldAt(int place)
	{
		foreach (var axis in _MacroAxes ?? [])
		{
			if (axis.Place == place && axis.IsHeld)
			{
				return axis;
			}
		}

		return null;
	}

	/// <summary>An axis that no route has, and that a step has moved, goes to what was set for a pause, or to the center. It comes back afterwards.</summary>
	private void PauseMacroAxes()
	{
		foreach (var axis in _MacroAxes ?? [])
		{
			axis.IsWritten = false;
			// It is a part of the macro, which has ended.
			axis.Stop();
			if (!axis.IsHeld || axis.Device.IsReleased || axis.WhilePaused is { IsKept: true } || RouteTo(axis) >= 0)
			{
				continue;
			}

			if (axis.Place < 0)
			{
				axis.Device.SetAxisValue(axis.Axis, axis.WhilePaused?.Position ?? 0.0);
				continue;
			}

			var rest = _ActiveSelection.Outputs[axis.Place].Rest;
			WriteAtOnce(_AxisRoutes[_LayerTable.AxisOutputs[axis.Place]], axis.WhilePaused?.Position ?? (rest.IsKept ? 0.0 : rest.Position));
		}
	}

	private void ContinueMacroAxes(Runtime<TInputDevice, TOutputDevice> old)
	{
		foreach (var before in old._MacroAxes ?? [])
		{
			MacroAxis? mine = null;
			foreach (var axis in _MacroAxes ?? [])
			{
				if (axis.Device.DeviceId == before.Device.DeviceId && axis.Axis == before.Axis)
				{
					mine = axis;
				}
			}

			if (mine is not null)
			{
				mine.Last = before.Last;
				if (before.IsHeld)
				{
					mine.HoldAt(before.Position);
					mine.GoOnAs(before);
				}
			}
			else if (before.IsHeld && !old.IsPaused && _OutputDevicesById.TryGetValue(before.Device.DeviceId, out var device))
			{
				// No step moves it any more, so it goes to where the layer wants it. A route writes it in the next frame.
				var place = PlaceOf(device, before.Axis);
				if (place < 0)
				{
					device.SetAxisValue(before.Axis, 0.0);
				}
				else if (_ActiveSelection.Outputs[place] is { Route: < 0, Rest.IsKept: false } state)
				{
					Write(_AxisRoutes[_LayerTable.AxisOutputs[place]], state.Rest.Position);
				}
			}
		}
	}

	private static string NameOfMacroAxis(MacroAxis axis) => string.Create(CultureInfo.InvariantCulture, $"macro {axis.Device.DeviceId} {axis.Axis}");
}