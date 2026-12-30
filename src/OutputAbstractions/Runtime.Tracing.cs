using System.Runtime.CompilerServices;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.OutputAbstractions;

// Watching a running profile. While nobody does, a frame pays one null check for it (in ProcessFrame).
// While somebody does, the methods here run instead of ApplyAxes, StepMouseAxes and StepScrollAxes: the
// same work, and each value is recorded where it is computed. Computing it a second time would see
// modifiers that have already moved on.
public sealed partial class Runtime<TInputDevice, TOutputDevice> : ITraceableRuntime
{
	/// <summary>Not null only while somebody watches. Set by the watcher's thread.</summary>
	private volatile RuntimeTrace? _Trace;

	/// <summary>Null unless tracing was enabled, so other runtimes don't wait for one more handle.</summary>
	private AutoResetEvent? _TraceFrameRequested;

	/// <summary>By axis slot: the place in <see cref="_JoystickAxisSlots"/>, or -1.</summary>
	private int[] _TraceJoystickAxes = [];

	/// <summary>By route number, only of those with a modifier: what its modifiers do one after the other. Null for a single one.</summary>
	private StepRecorder?[] _TraceSteps = [];

	/// <summary>By button route: its source and its output.</summary>
	private (int SourceSlot, int OutputState)[] _TraceButtons = [];

	/// <summary>By macro route: its source.</summary>
	private readonly ImmutableArray<int> _MacroSourceSlots;

	/// <summary>In the order axes, mouse, scroll, buttons, zones, macros. Only known if built by <see cref="RuntimeBuilder"/>.</summary>
	internal ImmutableArray<RuntimeRoute> Routes { get; init; } = [];

	ImmutableArray<RuntimeRoute> ITraceableRuntime.Routes => Routes;

	ImmutableArray<ButtonTarget> ITraceableRuntime.OutputButtons =>
		[.._OutputStateIndexByTarget.OrderBy(static button => button.Value.Value).Select(static button => button.Key)];

	string? ITraceableRuntime.ChosenLayer => ((ITraceableRuntime)this).LayerNames[_CycledLayerId];

	ImmutableArray<string> ITraceableRuntime.LayerNames =>
		[.._LayerTable.LayerIds.OrderBy(static layer => layer.Value).Select(static layer => layer.Key.LayerName)];

	private int TraceMouseStart => _AxisRoutes.Length;
	private int TraceScrollStart => TraceMouseStart + _MouseAxisRoutes.Length;
	private int TraceButtonStart => TraceScrollStart + _ScrollAxisRoutes.Length;
	private int TraceZoneStart => TraceButtonStart + _TraceButtons.Length;
	private int TraceMacroStart => TraceZoneStart + _AxisToButtonRoutes.Length;

	RuntimeTrace ITraceableRuntime.EnableTrace()
	{
		if (_TraceFrameRequested is not null)
		{
			throw new InvalidOperationException("The runtime is already traced.");
		}

		var joystickAxes = new int[_AxisValues.Length];
		Array.Fill(joystickAxes, -1);
		for (var index = 0; index < _JoystickAxisSlots.Length; index++)
		{
			joystickAxes[_JoystickAxisSlots[index].Slot] = index;
		}

		_TraceJoystickAxes = joystickAxes;

		var buttons = new (int, int)[_ButtonRoutes.Count(static route => route.RouteIndex >= 0)];
		foreach (var route in _ButtonRoutes)
		{
			if (route.RouteIndex >= 0)
			{
				buttons[route.RouteIndex] = (route.SourceSlot, route.OutputButtonStateIndex.Value);
			}
		}

		_TraceButtons = buttons;
		_TraceSteps =
		[
			.._AxisRoutes.Select(static route => StepsOf(route.RuntimeModifier)),
			.._MouseAxisRoutes.Select(static route => StepsOf(route.RuntimeModifier)),
			.._ScrollAxisRoutes.Select(static route => StepsOf(route.RuntimeModifier)),
		];
		var count = TraceMacroStart + _MacroSourceSlots.Length;
		var stepStarts = new int[count + 1];
		for (var number = 0; number < count; number++)
		{
			stepStarts[number + 1] = stepStarts[number] + (number < _TraceSteps.Length ? _TraceSteps[number]?.Count ?? 0 : 0);
		}

		_ControlBindings = [..Controls.Select(JoystickControls.BindingOf)];
		_TraceFrameRequested = new(false);
		return new(count, Controls.Length, _Macros?.MaxHeld ?? 0, stepStarts, _Time, _TraceFrameRequested, trace => _Trace = trace);
	}

	private static StepRecorder? StepsOf(IRuntimeAxisModifier? modifier) => (modifier as ISteppedRuntimeModifier)?.Steps;

	/// <summary>The modifier of a route, and what its steps do if somebody watches the route.</summary>
	private double ApplyTraced(RuntimeTrace trace, int number, bool isWatched, IRuntimeAxisModifier modifier, double value)
	{
		if (!isWatched || _TraceSteps[number] is not { } steps)
		{
			return modifier.Apply(value, _Frame);
		}

		steps.IsOn = true;
		var modified = modifier.Apply(value, _Frame);
		steps.IsOn = false;
		// The second half of a fine axis takes the value of the first one, and the steps with it.
		trace.RecordSteps(number, steps);
		return modified;
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private void ApplyAxesTraced(RuntimeTrace trace, DebugLogger? debugLines)
	{
		var request = trace.BeginFrame(_ActiveLayerId, _Time.GetTimestamp());
		var watched = request.Routes;
		ApplyAxesTraced(trace, watched, debugLines);
		StepMouseAxesTraced(trace, watched);
		StepScrollAxesTraced(trace, watched);
		RecordButtons(trace, watched);
		if (request.Controls)
		{
			RecordControls(trace);
		}

		trace.EndFrame();
	}

	/// <summary><see cref="ApplyAxes"/>, recorded. A change to one belongs in the other.</summary>
	private void ApplyAxesTraced(RuntimeTrace trace, bool[] watched, DebugLogger? debugLines)
	{
		for (var i = 0; i < _AxisRoutes.Length; i++)
		{
			var route = _AxisRoutes[i];
			var slot = route.SourceSlot.Index;
			var active = _ActiveSelection.Axes[i];
			if (!active || !_AxisAvailable[slot])
			{
				if (watched[i])
				{
					trace.Record(i, SampleAxis(slot, active));
				}

				continue;
			}

			var scaled = AxisArithmetic.Route(_AxisValues[slot], route.Scale, route.Offset);
			var output = scaled;
			if (route.RuntimeModifier is { } m)
			{
				output = ApplyTraced(trace, i, watched[i], m, output);
			}

			route.OutputDevice.SetAxisValue(route.OutputAxis, output);
			if (watched[i])
			{
				trace.Record(i, SampleAxis(slot, active) with
				{
					Scaled = scaled,
					Modified = output,
					Output = AxisArithmetic.Output(output),
					Blend = (route.RuntimeModifier as IBlendingRuntimeModifier)?.Blend,
				});
			}

			if (debugLines is not null)
			{
				LogAxisRoute(route, output, debugLines);
			}
		}
	}

	/// <summary><see cref="StepMouseAxes"/>, recorded. A change to one belongs in the other.</summary>
	private void StepMouseAxesTraced(RuntimeTrace trace, bool[] watched)
	{
		if (_MouseAxisRoutes.IsEmpty)
		{
			return;
		}

		var now = _Time.GetTimestamp();
		var elapsedSeconds = _MouseMoveHasLast ? (now - _MouseMoveLastTicks) / (double)_Time.Frequency : 0.0;
		_MouseMoveLastTicks = now;
		_MouseMoveHasLast = true;

		var dx = 0;
		var dy = 0;
		for (var i = 0; i < _MouseAxisRoutes.Length; i++)
		{
			var route = _MouseAxisRoutes[i];
			var active = _ActiveSelection.Mouse[i];
			var number = TraceMouseStart + i;
			if (!active || !_Frame.IsAxisAvailable(route.SourceSlot))
			{
				if (watched[number])
				{
					trace.Record(number, SampleAxis(route.SourceSlot.Index, active));
				}

				continue;
			}

			var value = ApplySpeed(trace, watched, number, route.SourceSlot, route.RuntimeModifier);
			route.Accumulator += value * route.Sensitivity * elapsedSeconds;
			var step = (int)route.Accumulator; // truncates toward zero; remainder carries
			route.Accumulator -= step;

			if (route.Direction == MouseDirection.X)
			{
				dx += step;
			}
			else
			{
				dy += step;
			}
		}

		if (dx != 0 || dy != 0)
		{
			_InputSynthesizer?.MoveMouseRelative(dx, dy);
		}
	}

	/// <summary><see cref="StepScrollAxes"/>, recorded. A change to one belongs in the other.</summary>
	private void StepScrollAxesTraced(RuntimeTrace trace, bool[] watched)
	{
		if (_ScrollAxisRoutes.IsEmpty)
		{
			return;
		}

		var now = _Time.GetTimestamp();
		var elapsedSeconds = _ScrollHasLast ? (now - _ScrollLastTicks) / (double)_Time.Frequency : 0.0;
		_ScrollLastTicks = now;
		_ScrollHasLast = true;

		var notchVertical = 0;
		var notchHorizontal = 0;
		var hiResVertical = 0;
		var hiResHorizontal = 0;
		for (var i = 0; i < _ScrollAxisRoutes.Length; i++)
		{
			var route = _ScrollAxisRoutes[i];
			var active = _ActiveSelection.Scroll[i];
			var number = TraceScrollStart + i;
			if (!active || !_Frame.IsAxisAvailable(route.SourceSlot))
			{
				if (watched[number])
				{
					trace.Record(number, SampleAxis(route.SourceSlot.Index, active));
				}

				continue;
			}

			var value = ApplySpeed(trace, watched, number, route.SourceSlot, route.RuntimeModifier);
			var isHighResolution = route.Unit == MouseScrollUnit.HighResolution;
			route.Accumulator += value * route.Sensitivity * (isHighResolution ? HiResUnitsPerNotch : 1.0) * elapsedSeconds;
			var step = (int)route.Accumulator; // truncates toward zero; remainder carries
			route.Accumulator -= step;

			switch (isHighResolution, route.Axis == ScrollAxis.Vertical)
			{
				case (true, true):
					hiResVertical += step;
					break;
				case (true, false):
					hiResHorizontal += step;
					break;
				case (false, true):
					notchVertical += step;
					break;
				case (false, false):
					notchHorizontal += step;
					break;
			}
		}

		if (notchVertical != 0 || notchHorizontal != 0)
		{
			_InputSynthesizer?.Scroll(notchVertical, notchHorizontal, MouseScrollUnit.Notch);
		}

		if (hiResVertical != 0 || hiResHorizontal != 0)
		{
			_InputSynthesizer?.Scroll(hiResVertical, hiResHorizontal, MouseScrollUnit.HighResolution);
		}
	}

	/// <summary>The part that mouse and scroll routes share. They have no scale, so that stage equals the input.</summary>
	private double ApplySpeed(RuntimeTrace trace, bool[] watched, int number, AxisSourceSlot source, IRuntimeAxisModifier? modifier)
	{
		var value = _Frame.GetAxisValue(source);
		var modified = modifier is not null ? ApplyTraced(trace, number, watched[number], modifier, value) : value;
		if (watched[number])
		{
			trace.Record(number, SampleAxis(source.Index, active: true) with
			{
				Scaled = value,
				Modified = modified,
				Output = AxisArithmetic.Output(modified),
				Blend = (modifier as IBlendingRuntimeModifier)?.Blend,
			});
		}

		return modified;
	}

	/// <summary>Buttons, zones and macros have run already. Their states are still there, so nothing is computed again.</summary>
	private void RecordButtons(RuntimeTrace trace, bool[] watched)
	{
		var start = TraceButtonStart;
		for (var i = 0; i < _TraceButtons.Length; i++)
		{
			if (watched[start + i])
			{
				var (source, output) = _TraceButtons[i];
				var active = _ActiveSelection.Buttons[i];
				var hasOutput = active && _ButtonsAvailable[source];
				var isHeld = _OutputButtonStates[output].LastApplied;
				trace.Record(start + i, SampleButton(source, active) with { Output = hasOutput ? AsNumber(isHeld) : null });
				trace.RecordPresses(start + i, _ButtonsPressed[source], hasOutput && isHeld);
			}
		}

		start = TraceZoneStart;
		for (var i = 0; i < _AxisToButtonRoutes.Length; i++)
		{
			if (watched[start + i])
			{
				var route = _AxisToButtonRoutes[i];
				var active = _ActiveSelection.Zones[i];
				var hasOutput = active && _Frame.IsAxisAvailable(route.SourceSlot);
				var isHeld = route.Zone.IsAsserting;
				trace.Record(start + i, SampleAxis(route.SourceSlot.Index, active) with { Output = hasOutput ? AsNumber(isHeld) : null });
				trace.RecordPresses(start + i, false, hasOutput && isHeld);
			}
		}

		start = TraceMacroStart;
		for (var i = 0; i < _MacroSourceSlots.Length; i++)
		{
			if (watched[start + i])
			{
				// What it holds down, also after its button is up again or its mode is left.
				trace.Record(start + i, SampleButton(_MacroSourceSlots[i], _ActiveSelection.Macros[i]));
				trace.RecordPresses(start + i, _ButtonsPressed[_MacroSourceSlots[i]], false);
				_Macros!.RecordHeld(trace, start + i, i);
			}
		}
	}

	private RouteSample SampleAxis(int slot, bool active)
	{
		if (!_AxisAvailable[slot])
		{
			return new() { Active = active };
		}

		var sample = new RouteSample { Active = active, Available = true, Normalized = _AxisValues[slot] };
		// An axis that isn't there has its neutral value, and nothing that was read.
		if (_TraceJoystickAxes[slot] is var joystickAxis and >= 0 && _AxisLost[slot] == LossCause.None && _CurrentStates[_JoystickAxisSlots[joystickAxis].DeviceIndex].HasValue)
		{
			ref readonly var source = ref _JoystickAxisSlots[joystickAxis];
			var raw = source.Device!.ReadAxisDebugSample(
				in Nullable.GetValueRefOrDefaultRef(in _CurrentStates[source.DeviceIndex]), source.Binding);
			sample = sample with { Raw = raw.RawValue, RawMin = raw.RangeMin, RawMax = raw.RangeMax };
		}

		return sample;
	}

	private RouteSample SampleButton(int slot, bool active) => _ButtonsAvailable[slot]
		? new() { Active = active, Available = true, Normalized = AsNumber(_ButtonsPressed[slot]) }
		: new() { Active = active };

	private static double AsNumber(bool pressed) => pressed ? 1.0 : 0.0;
}
