using System.Globalization;
using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

// Output axes that are somewhere until their route moves them. They are among the smoothed ones, so nothing else pays for them.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>Where an output axis waits.</summary>
	private sealed class StartPosition(double position)
	{
		/// <summary>The route that wants the axis, and where it wanted it at first. -1 as long as there is none.</summary>
		private int _Route = -1;
		private double _First;

		public double Position => position;
		public bool IsHeld { get; private set; } = true;

		public void End() => IsHeld = false;

		/// <summary>It waits only if the other one still does.</summary>
		public void ContinueFrom(StartPosition? other)
		{
			IsHeld = other is { IsHeld: true };
			_Route = -1;
		}

		/// <param name="route">The one that works now. Negative for none, or while its input has no value of its own.</param>
		/// <param name="wanted">Where it wants the axis.</param>
		/// <returns>Whether the axis still waits.</returns>
		public bool Hold(int route, double wanted)
		{
			if (route < 0 || route != _Route)
			{
				// Another one wants it elsewhere without anybody having moved anything.
				(_Route, _First) = (route, wanted);
			}
			else if (Math.Abs(wanted - _First) > StartAxisOutput.Tolerance)
			{
				IsHeld = false;
			}

			return IsHeld;
		}
	}

	private bool _HasStartPositions;

	/// <summary>Axes that no route writes. Null as soon as they are there.</summary>
	private ImmutableArray<StartAxisOutput>? _StartsWithoutRoute;

	private ImmutableArray<StartAxisOutput>? FindStartsWithoutRoute(ImmutableArray<StartAxisOutput> starts)
	{
		ImmutableArray<StartAxisOutput> found =
			[..starts.Where(start => !_AxisRoutes.Any(route => route.OutputDevice.DeviceId == start.Output.OutputDeviceId && route.OutputAxis == start.Output.Axis))];
		return found.IsEmpty ? null : found;
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private void WriteStarts(ImmutableArray<StartAxisOutput> starts)
	{
		foreach (var start in starts)
		{
			if (!_OutputDevicesById.TryGetValue(start.Output.OutputDeviceId, out var device) || device.IsReleased)
			{
				continue;
			}

			if (_MacroAxes?.FirstOrDefault(axis => ReferenceEquals(axis.Device, device) && axis.Axis == start.Output.Axis) is { } moved)
			{
				if (moved.IsHeld)
				{
					continue;
				}

				moved.Last = start.Position;
			}

			device.SetAxisValue(start.Output.Axis, start.Position);
		}
	}

	/// <summary>Keeps the axis where it waits, or finds that its route has moved it.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private bool IsHeldAtStart(SmoothedOutput output, StartPosition start)
	{
		var active = _ActiveSelection.Outputs[output.Place].Route;
		if (active >= 0 && _AxisRoutes[active].SourceSlot.Index is var slot && (!_AxisAvailable[slot] || _AxisLost[slot] != LossCause.None))
		{
			active = -1;
		}

		if (!start.Hold(active, output.Target))
		{
			return false;
		}

		// A smoothed one goes on from here afterwards.
		output.Filter.StartFrom(start.Position);
		var route = _AxisRoutes[_LayerTable.AxisOutputs[output.Place]];
		if (!route.OutputDevice.IsReleased)
		{
			route.OutputDevice.SetAxisValue(route.OutputAxis, start.Position);
		}

		if (route.Moved is { } moved)
		{
			// A step of a macro goes on from here, not from where the route would have it.
			moved.Last = start.Position;
		}

		if (_Trace is { } trace && active >= 0)
		{
			trace.RecordPosition(active, start.Position);
		}

		return true;
	}

	private string NameOfStart(SmoothedOutput output)
	{
		var route = _AxisRoutes[_LayerTable.AxisOutputs[output.Place]];
		return string.Create(CultureInfo.InvariantCulture, $"start {route.OutputDevice.DeviceId} {route.OutputAxis}");
	}
}
