using System.Globalization;
using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

// Output axes that are smoothed, whatever drives them. A runtime without one pays one check for it in each route and one in each frame.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>An output axis that goes to its value over time.</summary>
	private sealed class SmoothedOutput(SmoothingFilter filter, int place, StartPosition? start) : ITunableModifier
	{
		public SmoothingFilter Filter { get; } = filter;

		/// <summary>Null without one. It can also be over.</summary>
		public StartPosition? Start { get; } = start;

		/// <summary>In <see cref="LayerRoutingTable.AxisOutputs"/>.</summary>
		public int Place { get; } = place;

		/// <summary>Where the route or the layer wants it. Not a number as long as nobody has said it.</summary>
		public double Target { get; set; } = double.NaN;

		/// <summary>The output is here now, without any way to it.</summary>
		public void Put(double position)
		{
			Target = position;
			Filter.StartFrom(position);
		}

		/// <summary>Nobody knows where the output is. It starts at the next value.</summary>
		public void Forget()
		{
			Target = double.NaN;
			Filter.Forget();
		}

		public object? Prepare(IAxisModifier parameters) => parameters as Smoothing;
		public void Take(object prepared) => Filter.Take((Smoothing)prepared);
	}

	private SmoothedOutput[]? _SmoothedOutputs;
	private long _SmoothedAt;

	/// <summary>Called once by the builder, before the first frame.</summary>
	/// <param name="smoothed">What is smoothed.</param>
	/// <param name="starts">What waits somewhere until it is moved. That is the same place, before the smoothing.</param>
	internal void UseSmoothing(ImmutableArray<SmoothedAxisOutput> smoothed, ImmutableArray<StartAxisOutput> starts)
	{
		_HasStartPositions = !starts.IsEmpty;
		_StartsWithoutRoute = FindStartsWithoutRoute(starts);
		var outputs = _LayerTable.AxisOutputs;
		using var found = new PooledList<SmoothedOutput>();
		for (var place = 0; place < outputs.Length; place++)
		{
			var route = _AxisRoutes[outputs[place]];
			var binding = new OutputAxisBinding(route.OutputDevice.DeviceId, route.OutputAxis);
			Smoothing? smoothing = null;
			foreach (var output in smoothed)
			{
				if (output.Output == binding)
				{
					smoothing = output.Smoothing;
					break;
				}
			}

			StartPosition? start = null;
			foreach (var output in starts)
			{
				if (output.Output == binding)
				{
					start = new(output.Position);
				}
			}

			if (smoothing is null && start is null)
			{
				continue;
			}

			// Without any time it only passes the values on.
			var one = new SmoothedOutput(new(smoothing ?? new Smoothing { Over = TimeSpan.Zero }, Smoothing.FullAxis), place, start);
			found.Add(one);
			if (smoothing?.Id is { } id)
			{
				_Tuning?.Add(id, one);
			}

			foreach (var other in _AxisRoutes)
			{
				if (ReferenceEquals(other.OutputDevice, route.OutputDevice) && other.OutputAxis == route.OutputAxis)
				{
					other.Smoothed = one;
					other.HasDetour = true;
				}
			}
		}

		if (found.Count == 0 && _StartsWithoutRoute is null)
		{
			return;
		}

		_SmoothedOutputs = [..found.Span];
		_SmoothedAt = _Time.GetTimestamp();
		_FrameRequest ??= new();
		_ContinuousTickMs = _UpdateIntervalMs;
	}

	/// <summary>To where a route or the layer wants the axis: at once, or over time if it is smoothed.</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static void Write(OutputAxisRoute route, double position)
	{
		if (route.HasDetour)
		{
			WriteWithDetour(route, position);
		}
		else
		{
			route.OutputDevice.SetAxisValue(route.OutputAxis, position);
		}
	}

	/// <summary>At once, also if the axis is smoothed. It goes on from there.</summary>
	private static void WriteAtOnce(OutputAxisRoute route, double position)
	{
		route.Smoothed?.Put(position);
		if (route.Moved is { } moved)
		{
			// A step that holds it writes its own position again afterwards.
			moved.Last = Math.Clamp(position, -1.0, 1.0);
			moved.IsWritten = false;
		}

		route.OutputDevice.SetAxisValue(route.OutputAxis, position);
	}

	/// <summary>After all routes: what they want, and what the layer wants without them, is known then.</summary>
	private void StepSmoothedOutputs(SmoothedOutput[] smoothed)
	{
		var now = _Time.GetTimestamp();
		var elapsed = (now - _SmoothedAt) / (double)_Time.Frequency;
		_SmoothedAt = now;
		if (_StartsWithoutRoute is { } starts)
		{
			_StartsWithoutRoute = null;
			WriteStarts(starts);
		}

		foreach (var output in smoothed)
		{
			if (output.Start is { IsHeld: true } start && IsHeldAtStart(output, start))
			{
				continue;
			}

			if (double.IsNaN(output.Target))
			{
				continue;
			}

			var state = _ActiveSelection.Outputs[output.Place];
			if (state.Route >= 0 && _AxisLost[_AxisRoutes[state.Route].SourceSlot.Index] != LossCause.None)
			{
				// Its device is gone. That isn't a move of anybody, so the axis is let go at once.
				output.Filter.Start(output.Target);
			}

			var position = output.Filter.Step(output.Target, elapsed);
			if (!output.Filter.IsSettled)
			{
				_FrameRequest!.IsWanted = true;
			}

			var route = _AxisRoutes[_LayerTable.AxisOutputs[output.Place]];
			if (!route.OutputDevice.IsReleased)
			{
				route.OutputDevice.SetAxisValue(route.OutputAxis, position);
			}

			if (_Trace is { } trace && state.Route >= 0)
			{
				trace.RecordPosition(state.Route, AxisArithmetic.Output(position));
			}
		}
	}

	/// <summary>Only while something is lost. A route that is smoothed goes at once to where its input rests then.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private void LetGoOfLostAxes()
	{
		foreach (var route in _AxisRoutes)
		{
			if (route.RuntimeModifier is ILettingGoRuntimeModifier modifier && _AxisLost[route.SourceSlot.Index] != LossCause.None
			    // With its other input, a merged axis goes on as before.
			    && (modifier is not ITwoInputsRuntimeModifier { SecondInput: { } second } || _AxisLost[second.Index] != LossCause.None))
			{
				modifier.LetGo();
			}
		}
	}

	/// <summary>Somebody else had these devices, so nobody knows where their axes are.</summary>
	private void ForgetSmoothed(PooledList<TOutputDevice> devices)
	{
		foreach (var output in _SmoothedOutputs ?? [])
		{
			if (devices.Contains(_AxisRoutes[_LayerTable.AxisOutputs[output.Place]].OutputDevice))
			{
				output.Forget();
			}
		}
	}

	/// <summary>The axes stay where they are, and go on from there.</summary>
	private void ContinueSmoothed(Runtime<TInputDevice, TOutputDevice> old)
	{
		// They were written long ago, or the profile has only got them now.
		_StartsWithoutRoute = null;
		foreach (var output in _SmoothedOutputs ?? [])
		{
			output.Start?.End();
			var mine = _AxisRoutes[_LayerTable.AxisOutputs[output.Place]];
			foreach (var before in old._SmoothedOutputs ?? [])
			{
				var route = old._AxisRoutes[old._LayerTable.AxisOutputs[before.Place]];
				if (route.OutputDevice.DeviceId == mine.OutputDevice.DeviceId && route.OutputAxis == mine.OutputAxis)
				{
					output.Start?.ContinueFrom(before.Start);
					output.Filter.ContinueFrom(before.Filter);
					output.Target = before.Target;
					_SmoothedAt = old._SmoothedAt;
				}
			}
		}
	}

	private string NameOfSmoothed(SmoothedOutput output)
	{
		var route = _AxisRoutes[_LayerTable.AxisOutputs[output.Place]];
		return string.Create(CultureInfo.InvariantCulture, $"smoothed {route.OutputDevice.DeviceId} {route.OutputAxis}");
	}
}
