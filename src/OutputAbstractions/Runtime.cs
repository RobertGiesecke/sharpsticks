using System.Runtime.CompilerServices;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.OutputAbstractions;

//public sealed class Runtime : IOutputRuntimeContext, IDisposable
public sealed class Runtime<TInputDevice, TOutputDevice>
	: IOutputRuntimeContext<TInputDevice, TOutputDevice>, IButtonSinkContext
	where TInputDevice : JoystickDevice
	where TOutputDevice : OutputDevice
{
	public string Name { get; }
	private readonly DebugLogger? _DebugLogger;
	private readonly ImmutableArray<OutputAxisRoute> _AxisRoutes;
	private readonly OutputButtonState[] _OutputButtonStates;
	// Final-apply sink per output-button state index (vJoy button / key / mouse / scroll),
	// built once from each target so the apply loop never does a lookup.
	private readonly ImmutableArray<IButtonStateSink> _Sinks;
	private readonly ImmutableArray<OutputButtonWithBindings> _ButtonRoutes;
	private readonly ImmutableArray<OutputAxisToButtonRoute> _AxisToButtonRoutes;
	private long? _AxisZoneNextDeadlineTicks;
	private readonly FrozenDictionary<ButtonTarget, OutputButtonStateIndex> _OutputStateIndexByTarget;
	private readonly ImmutableArray<TInputDevice> _Devices;
	private readonly ImmutableArray<TOutputDevice> _OutputDevices;
	private readonly FrozenDictionary<uint, TOutputDevice> _OutputDevicesById;
	private readonly MacroEngine? _Macros;
	private readonly ITimeSource _Time;
	private readonly IInputSynthesizer? _InputSynthesizer;
	private readonly bool _InitializeInputSynthesizer;
	private readonly ImmutableArray<OutputMouseAxisRoute> _MouseAxisRoutes;
	private readonly ImmutableArray<OutputScrollAxisRoute> _ScrollAxisRoutes;
	private long _MouseMoveLastTicks;
	private bool _MouseMoveHasLast;
	private long _ScrollLastTicks;
	private bool _ScrollHasLast;
	private readonly LayerRoutingTable _LayerTable;
	private LayerSelection _ActiveSelection;
	private int _CycledLayerId;
	private readonly LayerCycleState[] _LayerCycles;
	private readonly LayerHoldState[] _LayerHolds;
	private bool _HasActivatedInitialLayer;
	private readonly long[] _AxisInactiveSince;
	private readonly long[] _MouseInactiveSince;
	private readonly long[] _ScrollInactiveSince;
	private readonly bool[] _ContinuousByLayer;

	private sealed class LayerCycleState
	{
		public required int DeviceIndex { get; init; }
		public required int ButtonNumber { get; init; }
		public required int[] Layers { get; init; }
		public bool WasPressed;
	}

	private readonly record struct LayerHoldState(int DeviceIndex, int ButtonNumber, int LayerId, bool Inverted);

	// Frame-cadence floor (ms) while a continuous integrator (mouse/scroll movement or a
	// time-integrating axis modifier) is live; null when none, so the loop idles on events.
	private readonly int? _ContinuousTickMs;
	private const int DefaultUpdateIntervalMs = 4;

	public ImmutableArray<TOutputDevice> OutputDevices => _OutputDevices;
	public FrozenDictionary<int, TInputDevice> DevicesById { get; }
	public FrozenDictionary<int, int> DeviceIndexesById { get; }
	public ImmutableArray<TInputDevice> Devices => _Devices;
	public ITimeSource TimeSource => _Time;
	public IInputSynthesizer? InputSynthesizer => _InputSynthesizer;

	int IRuntimeContext.ResolveLayer(LayerReference layer) =>
		_LayerTable.LayerIds.TryGetValue(layer, out var layerId)
			? layerId
			: throw new InvalidOperationException($"Unknown layer '{layer.LayerName}'.");

	void IRuntimeContext.ActivateLayer(int layerId)
	{
		ValidateLayerId(layerId);
		_CycledLayerId = layerId;
	}

	void IRuntimeContext.DeactivateLayer(int layerId)
	{
		ValidateLayerId(layerId);
		if (_CycledLayerId == layerId)
			_CycledLayerId = 0;
	}

	void IRuntimeContext.CycleLayers(ReadOnlySpan<int> layerIds) => CycleLayerSelection(layerIds);

	public OutputButtonStateIndex? TryGetOutputStateIndex(OutputButtonBinding binding) =>
		_OutputStateIndexByTarget.TryGetValue(binding, out var index) ? index : null;

	IInputSynthesizer? IButtonSinkContext.Synthesizer => _InputSynthesizer;

	IButtonStateSink IButtonSinkContext.CreateOutputButtonSink(OutputButtonBinding binding) =>
		new OutputButtonSink(_OutputDevicesById[binding.OutputDeviceId], binding.ButtonNumber);

	private record struct OutputButtonState
	{
		public int Pressers;
		public int Suppressors;
		public bool WasRouteAssertingLastFrame;

		// Last state pushed to the sink, so the apply loop only fires on a change — key/
		// mouse sinks emit down/up events and the scroll sink pulses, so re-applying the
		// same state every frame would spam events (vJoy SetButtonState was idempotent).
		public bool LastApplied;

		public static void IncrementPressers(ref OutputButtonState outputButtonState) => outputButtonState.Pressers++;

		public static void IncrementSuppressors(ref OutputButtonState outputButtonState) =>
			outputButtonState.Suppressors++;

		public static void DecrementSuppressors(ref OutputButtonState outputButtonState) =>
			outputButtonState.Suppressors--;

		public static void DecrementPressers(ref OutputButtonState outputButtonState) => outputButtonState.Pressers--;
	}

	/// <summary>
	/// One entry per distinct output button (route- or macro-targeted, or both).
	/// Tracks current assertions across all sources via <see cref="OutputButtonState.Pressers"/>
	/// and macro release-overrides via <see cref="OutputButtonState.Suppressors"/>. The button is
	/// held when <c>Pressers &gt; 0 &amp;&amp; Suppressors == 0</c>.
	/// </summary>
	private sealed class OutputButtonWithBindings
	{
		public required OutputButtonStateIndex OutputButtonStateIndex { get; init; }
		public required ButtonTarget Target { get; init; }

		public required bool IsFirstBinding { get; init; }
		public required bool IsLastBinding { get; init; }
		public required ButtonBinding? ButtonBinding { get; init; }
		public required int SourceDeviceIndex { get; init; }
		public required int RouteIndex { get; init; }
	}

	private sealed class OutputAxisRoute
	{
		public required TOutputDevice OutputDevice { get; init; }
		public required int SourceDeviceIndex { get; init; }
		public required TInputDevice SourceDevice { get; init; }
		public required AxisBinding Source { get; init; }
		public required Axis OutputAxis { get; init; }
		public required double Scale { get; init; }
		public required double Offset { get; init; }
		public required IAxisModifier? Modifier { get; init; }
		public required IRuntimeAxisModifier? RuntimeModifier { get; init; }
	}

	private sealed class OutputMouseAxisRoute
	{
		public required int SourceDeviceIndex { get; init; }
		public required TInputDevice SourceDevice { get; init; }
		public required AxisBinding Source { get; init; }
		public required MouseDirection Direction { get; init; }
		public required double Sensitivity { get; init; }
		public required IRuntimeAxisModifier? RuntimeModifier { get; init; }

		// Sub-pixel remainder carried across frames so slow movement isn't lost to
		// integer truncation.
		public double Accumulator;
	}

	private sealed class OutputScrollAxisRoute
	{
		public required int SourceDeviceIndex { get; init; }
		public required TInputDevice SourceDevice { get; init; }
		public required AxisBinding Source { get; init; }
		public required ScrollAxis Axis { get; init; }
		public required MouseScrollUnit Unit { get; init; }
		public required double Sensitivity { get; init; }
		public required IRuntimeAxisModifier? RuntimeModifier { get; init; }

		// Sub-step remainder carried across frames so slow scrolling isn't lost to
		// integer truncation.
		public double Accumulator;
	}

	private sealed class OutputAxisToButtonRoute
	{
		public required int SourceDeviceIndex { get; init; }
		public required TInputDevice SourceDevice { get; init; }
		public required AxisBinding Source { get; init; }
		public required double Min { get; init; }
		public required double Max { get; init; }
		public required bool IncludeMax { get; init; }
		public required bool Inverted { get; init; }
		public required AxisZoneTriggerMode Mode { get; init; }
		public required long PulseDurationTicks { get; init; }
		public required OutputButtonStateIndex OutputButtonStateIndex { get; init; }

		public ZoneActivation Zone;
	}

	// Per-zone Hold/Pulse state, shared by vJoy-button and mouse-button zones.
	private struct ZoneActivation
	{
		public bool IsAsserting;
		public long PulseDeadlineTicks;
		public bool PulseCooldown;
	}

	/// <summary>
	/// Advances one zone's Hold/Pulse state for this frame and returns whether it is
	/// asserting. <c>Hold</c> asserts while in range; <c>Pulse</c> asserts for
	/// <paramref name="pulseDurationTicks"/> on entering range, then waits (cooldown)
	/// until the axis leaves the zone. The earliest live pulse deadline is folded into
	/// <paramref name="earliestDeadline"/> so the run loop can wake to end the pulse.
	/// </summary>
	private static bool AdvanceZoneActivation(
		bool inRange,
		AxisZoneTriggerMode mode,
		long pulseDurationTicks,
		long now,
		ref ZoneActivation zone,
		ref long? earliestDeadline)
	{
		if (mode == AxisZoneTriggerMode.Hold)
		{
			zone.IsAsserting = inRange;
			return inRange;
		}

		if (zone.IsAsserting)
		{
			if (now >= zone.PulseDeadlineTicks)
			{
				zone.IsAsserting = false;
				zone.PulseCooldown = inRange;
			}
			else if (earliestDeadline is null || zone.PulseDeadlineTicks < earliestDeadline)
			{
				earliestDeadline = zone.PulseDeadlineTicks;
			}
		}
		else if (zone.PulseCooldown)
		{
			if (!inRange)
			{
				zone.PulseCooldown = false;
			}
		}
		else if (inRange)
		{
			zone.IsAsserting = true;
			zone.PulseDeadlineTicks = now + pulseDurationTicks;
			if (earliestDeadline is null || zone.PulseDeadlineTicks < earliestDeadline)
			{
				earliestDeadline = zone.PulseDeadlineTicks;
			}
		}

		return zone.IsAsserting;
	}

	public Runtime(
		string name,
		DebugLogger? debugLogger,
		PooledDictionary<int, TInputDevice> devices,
		ImmutableArray<ButtonToTargetRoute> buttonToTargetRoutes,
		ImmutableArray<AxisRoute> axisRoutes,
		ImmutableArray<ButtonMacroRoute> macroRoutes,
		ImmutableArray<AxisZoneRoute> axisZoneRoutes,
		ImmutableArray<AxisToMouseRoute> axisToMouseRoutes,
		ImmutableArray<AxisToScrollRoute> axisToScrollRoutes,
		ImmutableArray<OutputButtonBinding> auxiliaryOutputButtons,
		ITimeSource timeSource,
		ImmutableArray<TOutputDevice> outputDevices,
		IInputSynthesizer? inputSynthesizer = null,
		bool initializeInputSynthesizer = true,
		TimeSpan? updateInterval = null,
		LayerRoutingTable? layerTable = null)
	{
		Name = name;
		_DebugLogger = debugLogger;
		_Time = timeSource;
		_InputSynthesizer = inputSynthesizer;
		_InitializeInputSynthesizer = initializeInputSynthesizer;
		_Devices = [..devices.Values];
		DevicesById = devices.ToFrozenDictionary();
		{
			using var indexesById = new PooledDictionary<int, int>(_Devices.Length);
			for (var index = 0; index < _Devices.Length; index++)
			{
				var joystickDevice = _Devices[index];
				indexesById.Add(joystickDevice.DeviceId, index);
			}

			DeviceIndexesById = indexesById.ToFrozenDictionary();
		}
		_LayerTable = layerTable ?? LayerRoutingTable.Build([Layer.Main], [], [], [], [], [], [], [], []);
		_ActiveSelection = _LayerTable.Selections[0];
		_LayerCycles = _LayerTable.Cycles.Select(cycle => new LayerCycleState
		{
			DeviceIndex = DeviceIndexesById[cycle.Source.DeviceId],
			ButtonNumber = cycle.Source.ButtonNumber,
			Layers = cycle.Layers.Select(layer => _LayerTable.LayerIds[layer]).ToArray(),
		}).ToArray();
		_LayerHolds = _LayerTable.Holds.Select(hold => new LayerHoldState(
			DeviceIndexesById[hold.Source.DeviceId], hold.Source.ButtonNumber,
			_LayerTable.LayerIds[hold.Layer], hold.Inverted)).ToArray();
		using var outputDeviceIndexes = outputDevices
			.Select((device, index) => new { device.DeviceId, Index = index })
			.ToPooledDictionary(t => t.DeviceId, t => t.Index);

		// Every distinct button-like target (vJoy button, mouse button, …) gets an
		// OutputButtonState slot; macro / axis-zone targets get an OutputButtonWithBindings
		// entry too so ApplyButtons can OR their held sets in for them.
		using var allOutputButtons = new PooledSet<ButtonTarget>();

		using var mergedObjectsLookup = new PooledDictionary<IMergeableObject, IMergeableObject>();
		var mergeObjectContext = new MergeObjectContext
		{
			MergedObjects = mergedObjectsLookup,
		};

		var mergedButtonToTargetRoutes = buttonToTargetRoutes.MergeOrGetAll(mergeObjectContext);
		var mergedAuxiliaryOutputButtons = auxiliaryOutputButtons.MergeOrGetAll(mergeObjectContext);
		var mergedMacroRoutes = macroRoutes.MergeOrGetAll(mergeObjectContext);
		var mergedAxisRoutes = axisRoutes.MergeOrGetAll(mergeObjectContext);
		var mergedAxisZoneRoutes = axisZoneRoutes.MergeOrGetAll(mergeObjectContext);
		var mergedAxisToMouseRoutes = axisToMouseRoutes.MergeOrGetAll(mergeObjectContext);
		var mergedAxisToScrollRoutes = axisToScrollRoutes.MergeOrGetAll(mergeObjectContext);

		foreach (var route in mergedButtonToTargetRoutes)
		{
			allOutputButtons.Add(route.Target);
		}

		foreach (var binding in mergedAuxiliaryOutputButtons)
		{
			allOutputButtons.Add(binding);
		}

		foreach (var route in mergedAxisZoneRoutes)
		{
			allOutputButtons.Add(route.Target);
		}

		// Source button → target, grouped per target for the OR-merge in ApplyButtons.
		using var buttonSourcesByTarget = mergedButtonToTargetRoutes
			.Select((route, index) => (route, index))
			.GroupBy(item => item.route.Target)
			.ToPooledDictionary(g => g.Key, g => g.Select(item => (item.route.Source, item.index)).ToArray());

		{
			using var flattenedButtonBindings = new PooledList<OutputButtonWithBindings>();
			using var outputButtonsStates = new PooledList<OutputButtonState>(allOutputButtons.Count);
			using var outputStateIndexByTarget = new PooledDictionary<ButtonTarget, OutputButtonStateIndex>(allOutputButtons.Count);

			foreach (var target in allOutputButtons)
			{
				outputButtonsStates.Add(new());
				var outputButtonStateIndex = new OutputButtonStateIndex(outputButtonsStates.Count - 1);
				outputStateIndexByTarget.Add(target, outputButtonStateIndex);
				var sources = buttonSourcesByTarget.GetValueOrDefault(target, []);
				if (sources is not { Length: > 0 })
				{
					flattenedButtonBindings.Add(new()
					{
						OutputButtonStateIndex = outputButtonStateIndex,
						Target = target,
						ButtonBinding = null,
						SourceDeviceIndex = -1,
						RouteIndex = -1,
						IsFirstBinding = true,
						IsLastBinding = true,
					});
					continue;
				}
				var lastIndex = sources.Length - 1;
				for (var i = 0; i < sources.Length; i++)
				{
					var (source, routeIndex) = sources[i];
					flattenedButtonBindings.Add(new()
					{
						OutputButtonStateIndex = outputButtonStateIndex,
						Target = target,
						ButtonBinding = source,
						SourceDeviceIndex = DeviceIndexesById[source.DeviceId],
						RouteIndex = routeIndex,
						IsFirstBinding = i == 0,
						IsLastBinding = i == lastIndex,
					});
				}
			}

			_OutputButtonStates = [..outputButtonsStates.Span];
			_OutputStateIndexByTarget = outputStateIndexByTarget.ToFrozenDictionary();
			_ButtonRoutes =
			[
				..flattenedButtonBindings.Span,
			];
		}

		_AxisRoutes =
		[
			..mergedAxisRoutes.Select(route => new OutputAxisRoute
			{
				// ReSharper disable once AccessToDisposedClosure
				OutputDevice = outputDevices[outputDeviceIndexes[route.OutputBinding.OutputDeviceId]],
				SourceDeviceIndex = DeviceIndexesById[route.Source.DeviceId],
				SourceDevice = DevicesById[route.Source.DeviceId],
				Source = route.Source,
				OutputAxis = route.OutputBinding.Axis,
				Scale = route.Scale,
				Offset = route.Offset,
				Modifier = route.Modifier,
				RuntimeModifier = route.Modifier?.CreateModifierRuntimeContext(this),
			})
		];
		_AxisInactiveSince = new long[_AxisRoutes.Length];
		Array.Fill(_AxisInactiveSince, -1L);
		_OutputDevices = outputDevices;
		_OutputDevicesById = outputDevices.ToFrozenDictionary(device => device.DeviceId);

		// Build the apply sink for each output-button state index, once, from its target.
		var sinks = new IButtonStateSink[_OutputButtonStates.Length];
		foreach (var (target, index) in _OutputStateIndexByTarget)
		{
			sinks[index.Value] = target.CreateRuntimeSink(this);
		}

		_Sinks = [..sinks];
		
		_AxisToButtonRoutes =
		[
			..mergedAxisZoneRoutes.Select(route => new OutputAxisToButtonRoute
			{
				SourceDeviceIndex = DeviceIndexesById[route.Source.DeviceId],
				SourceDevice = DevicesById[route.Source.DeviceId],
				Source = route.Source,
				Min = route.Min,
				Max = route.Max,
				IncludeMax = route.IncludeMax,
				Inverted = route.Inverted,
				Mode = route.Mode,
				PulseDurationTicks = (long)(route.PulseDuration.TotalSeconds * timeSource.Frequency),
				OutputButtonStateIndex = _OutputStateIndexByTarget[route.Target],
			})
		];
		_MouseAxisRoutes =
		[
			..mergedAxisToMouseRoutes.Select(route =>
			{
				if (route.Movement.Kind != MovementKind.Relative)
				{
					throw new NotSupportedException(
						"Only relative mouse movement is implemented; absolute is not yet supported.");
				}

				return new OutputMouseAxisRoute
				{
					SourceDeviceIndex = DeviceIndexesById[route.Source.DeviceId],
					SourceDevice = DevicesById[route.Source.DeviceId],
					Source = route.Source,
					Direction = route.Direction,
					Sensitivity = route.Sensitivity,
					RuntimeModifier = route.Modifier?.CreateModifierRuntimeContext(this),
				};
			})
		];
		_ScrollAxisRoutes =
		[
			..mergedAxisToScrollRoutes.Select(route => new OutputScrollAxisRoute
			{
				SourceDeviceIndex = DeviceIndexesById[route.Source.DeviceId],
				SourceDevice = DevicesById[route.Source.DeviceId],
				Source = route.Source,
				Axis = route.Axis,
				Unit = route.Unit,
				Sensitivity = route.Sensitivity,
				RuntimeModifier = route.Modifier?.CreateModifierRuntimeContext(this),
			})
		];
		_MouseInactiveSince = new long[_MouseAxisRoutes.Length];
		_ScrollInactiveSince = new long[_ScrollAxisRoutes.Length];
		Array.Fill(_MouseInactiveSince, -1L);
		Array.Fill(_ScrollInactiveSince, -1L);
		// Relative mouse/scroll movement and time-integrating axis modifiers keep changing
		// between device events, so they need a steady tick to converge smoothly.
		var needsContinuousTick = !_MouseAxisRoutes.IsEmpty
			|| !_ScrollAxisRoutes.IsEmpty
			|| _AxisRoutes.Any(route => route.RuntimeModifier is IContinuousRuntimeModifier);
		_ContinuousTickMs = needsContinuousTick
			? Math.Max(1, (int)Math.Round(updateInterval?.TotalMilliseconds ?? DefaultUpdateIntervalMs))
			: null;
		_ContinuousByLayer = new bool[_LayerTable.Selections.Length];
		for (var layer = 0; layer < _ContinuousByLayer.Length; layer++)
		{
			var selection = _LayerTable.Selections[layer];
			_ContinuousByLayer[layer] = selection.Mouse.Any(active => active) || selection.Scroll.Any(active => active);
			for (var axis = 0; axis < _AxisRoutes.Length; axis++)
				_ContinuousByLayer[layer] |= selection.Axes[axis] && _AxisRoutes[axis].RuntimeModifier is IContinuousRuntimeModifier;
		}

		_CurrentStates = new JoystickState?[DevicesById.Count];
		_LastReportedReadFailure = new();
		var hasLayerHooks = _LayerTable.LifecycleActions.Any(actions =>
			!actions.OnActivated.IsDefaultOrEmpty || !actions.OnDeactivated.IsDefaultOrEmpty);
		_Macros = mergedMacroRoutes.IsEmpty && !hasLayerHooks
			? null
			: new MacroEngine(
				mergedMacroRoutes,
				_LayerTable.LifecycleActions,
				DeviceIndexesById,
				this,
				IncrementPressers,
				DecrementPressers,
				IncrementSuppressors,
				DecrementSuppressors);
	}

	private ref OutputButtonState GetRefOutputButtonState(OutputButtonStateIndex b) => 
		ref _OutputButtonStates[b.Value];

	private void IncrementPressers(OutputButtonStateIndex b)
	{
		ref var x = ref GetRefOutputButtonState(b);
		OutputButtonState.IncrementPressers(ref x);
	}

	private void DecrementPressers(OutputButtonStateIndex b)
	{
		ref var x = ref GetRefOutputButtonState(b);
		OutputButtonState.DecrementPressers(ref x);
	}

	private void IncrementSuppressors(OutputButtonStateIndex b)
	{
		ref var x = ref GetRefOutputButtonState(b);
		OutputButtonState.IncrementSuppressors(ref x);
	}

	private void DecrementSuppressors(OutputButtonStateIndex b)
	{
		ref var x = ref GetRefOutputButtonState(b);
		OutputButtonState.DecrementSuppressors(ref x);
	}

	private readonly JoystickState?[] _CurrentStates;
	private readonly PooledSet<int> _LastReportedReadFailure;

	public void Run(CancellationToken cancellationToken, DebugLogger? debugLogger = null)
	{
		debugLogger ??= _DebugLogger;
		try
		{
			// Prepare the synthesizer backend (e.g. create the uinput device) as the
			// runtime starts, unless the build opted out; first use covers it lazily.
			if (_InitializeInputSynthesizer)
			{
				_InputSynthesizer?.EnsureInitialized();
			}

			LogStartup(debugLogger);

			var waitHandles = new WaitHandle[Devices.Length + 1];
			for (var index = 0; index < Devices.Length; index++)
			{
				waitHandles[index] = Devices[index].DataAvailable;
			}

			var cancelIndex = waitHandles.Length - 1;
			waitHandles[cancelIndex] = cancellationToken.WaitHandle;

			while (true)
			{
				var timeout = ComputeWaitTimeoutMs();
				if (WaitHandle.WaitAny(waitHandles, timeout) == cancelIndex)
				{
					break;
				}

				ProcessFrame(debugLogger);
			}
		}
		finally
		{
			foreach (var outputDevice in _OutputDevices)
			{
				outputDevice.Dispose();
			}
		}
	}

	public int ComputeWaitTimeoutMs()
	{
		long? deadline = null;
		if (_Macros?.NextDeadlineTicks is { } macroDeadline)
		{
			deadline = macroDeadline;
		}

		if (_AxisZoneNextDeadlineTicks is { } zoneDeadline &&
		    (deadline is null || zoneDeadline < deadline))
		{
			deadline = zoneDeadline;
		}

		int ms;
		if (deadline is null)
		{
			ms = Timeout.Infinite;
		}
		else
		{
			var remaining = deadline.Value - _Time.GetTimestamp();
			if (remaining <= 0)
			{
				return 0;
			}

			// Round UP: truncating a sub-millisecond remainder to 0 would make
			// WaitAny return immediately and spin full frames until the
			// deadline actually passes.
			var msLong = (remaining * 1000 + _Time.Frequency - 1) / _Time.Frequency;
			ms = msLong > int.MaxValue ? int.MaxValue : (int)msLong;
		}

		// A continuous integrator floors the wait so ProcessFrame runs at least this often
		// even with no device events; a real event still wins the WaitAny race and dispatches
		// immediately, so this only adds frames during input gaps.
		if (_ContinuousTickMs is { } tick && _ContinuousByLayer[_ActiveLayerId] && (ms == Timeout.Infinite || tick < ms))
		{
			ms = tick;
		}

		return ms;
	}

	public void ProcessFrame(DebugLogger? debugLogger = null)
	{
		debugLogger ??= _DebugLogger;

		var currentStates = _CurrentStates;
		currentStates.AsSpan().Clear();

		for (var deviceIndex = 0; deviceIndex < _Devices.Length; deviceIndex++)
		{
			var device = _Devices[deviceIndex];
			if (device.TryReadState(out var state, out var error))
			{
				currentStates[deviceIndex] = state;
				_LastReportedReadFailure.Remove(device.DeviceId);
			}
			else if (_LastReportedReadFailure.Add(device.DeviceId) && error is not null)
			{
				Console.Error.WriteLine(error);
			}
		}

		SelectLayer(currentStates);
		var shouldLogNow = debugLogger?.ShouldLogNow() is true;

		_Macros?.Step(currentStates, _ActiveSelection.Macros);
		SelectLayer(currentStates);
		StepAxisZones(currentStates);
		ApplyButtons(currentStates, shouldLogNow ? debugLogger : null);
		ApplyAxes(currentStates, shouldLogNow ? debugLogger : null);
		StepMouseAxes(currentStates);
		StepScrollAxes(currentStates);
		// Commit this frame's synthesized events (macro keys + mouse moves/buttons/scroll)
		// in one batch. No-op when no synthesizer is configured or none were emitted.
		_InputSynthesizer?.Flush();
	}

	private int _ActiveLayerId;

	private void ValidateLayerId(int layerId)
	{
		if ((uint)layerId >= (uint)_LayerTable.Selections.Length)
			throw new ArgumentOutOfRangeException(nameof(layerId));
	}

	private void CycleLayerSelection(ReadOnlySpan<int> layerIds)
	{
		if (layerIds.IsEmpty)
			throw new InvalidOperationException("A layer cycle must have at least one layer.");

		var currentIndex = -1;
		for (var index = 0; index < layerIds.Length; index++)
		{
			ValidateLayerId(layerIds[index]);
			if (layerIds[index] == _CycledLayerId)
			{
				currentIndex = index;
				break;
			}
		}
		_CycledLayerId = layerIds[(currentIndex + 1) % layerIds.Length];
	}

	private void SelectLayer(JoystickState?[] states)
	{
		foreach (var cycle in _LayerCycles)
		{
			var pressed = states[cycle.DeviceIndex] is { } state && state.IsButtonPressed(cycle.ButtonNumber);
			if (pressed && !cycle.WasPressed)
				CycleLayerSelection(cycle.Layers);
			cycle.WasPressed = pressed;
		}

		var selected = _CycledLayerId;
		foreach (var hold in _LayerHolds)
		{
			if (
				states[hold.DeviceIndex] is { } state
				&& state.IsButtonPressed(hold.ButtonNumber) != hold.Inverted
			)
				selected = hold.LayerId;
		}
		var isInitialActivation = !_HasActivatedInitialLayer;
		if (isInitialActivation)
		{
			_HasActivatedInitialLayer = true;
			foreach (var layerId in _LayerTable.Ancestries[selected])
				_Macros?.ActivateLayer(layerId);
		}
		if (selected == _ActiveLayerId)
			return;

		if (!isInitialActivation)
		{
			var previousAncestry = _LayerTable.Ancestries[_ActiveLayerId];
			var nextAncestry = _LayerTable.Ancestries[selected];
			var sharedAncestryLength = 0;
			while (
				sharedAncestryLength < previousAncestry.Length
				&& sharedAncestryLength < nextAncestry.Length
				&& previousAncestry[sharedAncestryLength] == nextAncestry[sharedAncestryLength]
			)
				sharedAncestryLength++;
			for (var index = previousAncestry.Length - 1; index >= sharedAncestryLength; index--)
				_Macros?.DeactivateLayer(previousAncestry[index]);
			for (var index = sharedAncestryLength; index < nextAncestry.Length; index++)
				_Macros?.ActivateLayer(nextAncestry[index]);
		}

		var now = _Time.GetTimestamp();
		var previous = _ActiveSelection;
		var next = _LayerTable.Selections[selected];
		_Macros?.CancelInactive(previous.Macros, next.Macros);
		for (var i = 0; i < _AxisRoutes.Length; i++)
		{
			if (previous.Axes[i] && !next.Axes[i])
				_AxisInactiveSince[i] = now;
			else if (!previous.Axes[i] && next.Axes[i])
				Resume(_AxisRoutes[i].RuntimeModifier, _AxisInactiveSince[i], now);
			if (previous.Axes[i] && !next.Axes[i])
				_AxisRoutes[i].OutputDevice.SetAxisValue(_AxisRoutes[i].OutputAxis, 0.0);
		}
		for (var i = 0; i < _MouseAxisRoutes.Length; i++)
		{
			if (previous.Mouse[i] && !next.Mouse[i]) _MouseInactiveSince[i] = now;
			else if (!previous.Mouse[i] && next.Mouse[i]) Resume(_MouseAxisRoutes[i].RuntimeModifier, _MouseInactiveSince[i], now);
		}
		for (var i = 0; i < _ScrollAxisRoutes.Length; i++)
		{
			if (previous.Scroll[i] && !next.Scroll[i]) _ScrollInactiveSince[i] = now;
			else if (!previous.Scroll[i] && next.Scroll[i]) Resume(_ScrollAxisRoutes[i].RuntimeModifier, _ScrollInactiveSince[i], now);
		}
		if (!previous.Mouse.Contains(true) && next.Mouse.Contains(true))
		{
			_MouseMoveLastTicks = now;
			_MouseMoveHasLast = true;
		}
		if (!previous.Scroll.Contains(true) && next.Scroll.Contains(true))
		{
			_ScrollLastTicks = now;
			_ScrollHasLast = true;
		}
		_ActiveSelection = next;
		_ActiveLayerId = selected;
	}

	private static void Resume(IRuntimeAxisModifier? modifier, long since, long now)
	{
		if (modifier is ISuspendableRuntimeModifier suspendable && since >= 0)
			suspendable.SkipInactiveTime(now - since);
	}

	[MethodImpl(MethodImplOptions.AggressiveOptimization)]
	private void StepMouseAxes(JoystickState?[] states)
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
			if (!_ActiveSelection.Mouse[i]) continue;
			var route = _MouseAxisRoutes[i];
			if (states[route.SourceDeviceIndex] is not { } state)
			{
				continue;
			}

			var value = route.SourceDevice.ReadNormalizedAxisValue(state, route.Source);
			if (route.RuntimeModifier is { } m)
			{
				value = m.Apply(value, states);
			}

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

	[MethodImpl(MethodImplOptions.AggressiveOptimization)]
	private void StepScrollAxes(JoystickState?[] states)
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
			if (!_ActiveSelection.Scroll[i]) continue;
			var route = _ScrollAxisRoutes[i];
			if (states[route.SourceDeviceIndex] is not { } state)
			{
				continue;
			}

			var value = route.SourceDevice.ReadNormalizedAxisValue(state, route.Source);
			if (route.RuntimeModifier is { } m)
			{
				value = m.Apply(value, states);
			}

			// Sensitivity is notches/sec at full deflection; high-res emits 1/120-notch steps.
			var unitScale = route.Unit == MouseScrollUnit.HighResolution ? HiResUnitsPerNotch : 1.0;
			route.Accumulator += value * route.Sensitivity * unitScale * elapsedSeconds;
			var step = (int)route.Accumulator; // truncates toward zero; remainder carries
			route.Accumulator -= step;
			if (step == 0)
			{
				continue;
			}

			if (route.Unit == MouseScrollUnit.HighResolution)
			{
				if (route.Axis == ScrollAxis.Vertical)
				{
					hiResVertical += step;
				}
				else
				{
					hiResHorizontal += step;
				}
			}
			else if (route.Axis == ScrollAxis.Vertical)
			{
				notchVertical += step;
			}
			else
			{
				notchHorizontal += step;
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

	// One detent = 120 high-res units (kernel/Windows WHEEL_DELTA convention).
	private const double HiResUnitsPerNotch = 120.0;

	private void StepAxisZones(JoystickState?[] states)
	{
		if (_AxisToButtonRoutes.IsEmpty)
		{
			_AxisZoneNextDeadlineTicks = null;
			return;
		}

		var now = _Time.GetTimestamp();
		long? earliestDeadline = null;

		for (var i = 0; i < _AxisToButtonRoutes.Length; i++)
		{
			var route = _AxisToButtonRoutes[i];
			var inRange = false;
			if (_ActiveSelection.Zones[i] && states[route.SourceDeviceIndex] is { } state)
			{
				var value = route.SourceDevice.ReadNormalizedAxisValue(state, route.Source);
				var inBand = value >= route.Min &&
				             (route.IncludeMax ? value <= route.Max : value < route.Max);
				// Inverted asserts outside the band; a missing device stays unasserted either way.
				inRange = route.Inverted ? !inBand : inBand;
			}

			var wasAsserting = route.Zone.IsAsserting;
			var asserting = _ActiveSelection.Zones[i] && AdvanceZoneActivation(
				inRange, route.Mode, route.PulseDurationTicks, now, ref route.Zone, ref earliestDeadline);
			if (!_ActiveSelection.Zones[i]) route.Zone = default;

			if (asserting == wasAsserting)
			{
				continue;
			}

			if (asserting)
			{
				OutputButtonState.IncrementPressers(ref _OutputButtonStates[route.OutputButtonStateIndex.Value]);
			}
			else
			{
				OutputButtonState.DecrementPressers(ref _OutputButtonStates[route.OutputButtonStateIndex.Value]);
			}
		}

		_AxisZoneNextDeadlineTicks = earliestDeadline;
	}

	[MethodImpl(MethodImplOptions.AggressiveOptimization)]
	private void ApplyButtons(JoystickState?[] states, DebugLogger? debugLines)
	{
		// Bindings are laid out flat but grouped per output button, each group
		// running from IsFirstBinding to IsLastBinding. Within a group the
		// bindings OR together: the first pressed one wins, at which point we
		// fast-forward to the group's last binding — emulating the old inner-loop
		// `break` — and apply the state there. A group with no press falls
		// through to its last binding and applies "released". OutputButtonStateIndex,
		// OutputDevice and TargetButton are identical across a group, so applying
		// on the last binding is equivalent to applying on the one that asserted.
		var routes = _ButtonRoutes;
		for (var i = 0; i < routes.Length; i++)
		{
			ButtonBinding? assertingBinding = null;

			while (true)
			{
				var route = routes[i];
				if (route is { SourceDeviceIndex: >= 0, ButtonBinding: { } buttonBinding } &&
				    _ActiveSelection.Buttons[route.RouteIndex] &&
				    states[route.SourceDeviceIndex] is { } state &&
				    state.IsButtonPressed(buttonBinding.ButtonNumber))
				{
					assertingBinding = buttonBinding;
					while (!routes[i].IsLastBinding)
					{
						i++;
					}

					break;
				}

				if (route.IsLastBinding)
				{
					break;
				}

				i++;
			}

			UpdateRouteButtonState(assertingBinding, routes[i], debugLines);
		}
	}

	// Precondition: called only for a group's last binding (IsLastBinding).
	private void UpdateRouteButtonState(
		in ButtonBinding? assertingBinding,
		in OutputButtonWithBindings route,
		DebugLogger? debugLines)
	{
		var routeAsserting = assertingBinding is not null;
		ref var x = ref _OutputButtonStates[route.OutputButtonStateIndex.Value];

		if (routeAsserting != x.WasRouteAssertingLastFrame)
		{
			if (routeAsserting)
			{
				// A macro Release is a force-release of the current direct assertion,
				// not a debt that consumes a future press. If the route was already up
				// when the macro released it, its next rising edge starts a fresh press
				// cycle and reconciles every macro route's stale release override.
				_Macros?.ClearSuppressionFor(route.OutputButtonStateIndex);
				OutputButtonState.IncrementPressers(ref x);
			}
			else
			{
				OutputButtonState.DecrementPressers(ref x);
				// Falling edge ends the macro suppression window: a route's
				// next press cycle should be free to assert again.
				_Macros?.ClearSuppressionFor(route.OutputButtonStateIndex);
			}

			x.WasRouteAssertingLastFrame = routeAsserting;
		}

		var isPressed = x is { Pressers: > 0, Suppressors: 0 };
		if (isPressed == x.LastApplied)
		{
			return;
		}

		x.LastApplied = isPressed;

		debugLines?.WriteLine(
			$"{(assertingBinding is { } bound
				? Utils.FormatInterpolation($"button {bound.DeviceId}:{bound.ButtonNumber} -> ")
				: isPressed
					? Utils.FormatInterpolation($"macro -> ")
					: NumberFormattingDebugInterpolatedStringHandler.Empty())}" +
			$"output {route.Target.ToString()} = {(isPressed ? "down" : "up")}");

		_Sinks[route.OutputButtonStateIndex.Value].SetButtonState(isPressed);
	}

	[MethodImpl(MethodImplOptions.AggressiveOptimization)]
	private void ApplyAxes(JoystickState?[] states, DebugLogger? debugLines)
	{
		for (var i = 0; i < _AxisRoutes.Length; i++)
		{
			if (!_ActiveSelection.Axes[i]) continue;
			var route = _AxisRoutes[i];
			if (states[route.SourceDeviceIndex] is not { } state)
			{
				continue;
			}

			var device = route.SourceDevice;

			var sample = device.ReadAxisDebugSample(state, route.Source);
			var output = sample.NormalizedValue * route.Scale + route.Offset;
			if (route.RuntimeModifier is { } m)
			{
				output = m.Apply(output, states);
			}

			route.OutputDevice.SetAxisValue(route.OutputAxis, output);
			debugLines?.WriteLine(
				$"axis {route.Source.DeviceId}" +
				$"/{route.Source.Axis}" +
				$" -> " +
				$"output{route.OutputDevice.DeviceId}" +
				$"/{route.OutputAxis}" +
				$" raw={sample.RawValue}" +
				$" range={sample.RangeMin}" +
				$"..{sample.RangeMax}" +
				$" decoder={sample.DecoderKind}" +
				$" norm={sample.NormalizedValue}" +
				$" out={output}; {(
					route.RuntimeModifier is not IRuntimeAxisDebugView debugView
						? NumberFormattingDebugInterpolatedStringHandler.Empty()
						: debugView.GetDebugView())}");
		}
	}

	private void LogStartup(DebugLogger? debugLogger)
	{
		if (debugLogger is null)
		{
			return;
		}

		using var sortedDevices = DevicesById.Values.ToPooledList();
		sortedDevices.Sort(JoystickDevice.DeviceIdComparer);
		foreach (var device in sortedDevices)
		{
			debugLogger.WriteLine(
				$"device {device.DeviceId}: {device.Name} " +
				$"(instance '{device.InstanceName}', " +
				$"axes={device.Capabilities.NumAxes}, " +
				$"buttons={device.Capabilities.NumButtons}, " +
				$"povs={device.Capabilities.NumPovs})");
		}
	}

	public void Dispose()
	{
		_Macros?.Dispose();
		_LastReportedReadFailure.Dispose();
		DisposeDevices(DevicesById.Values);
		foreach (var outputDevice in _OutputDevices)
		{
			outputDevice.Dispose();
		}
	}

	internal static void DisposeDevices(IEnumerable<JoystickDevice> devices)
	{
		foreach (var device in devices)
		{
			device.Dispose();
		}
	}
}
