using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using SharpSticks.InputSynthesis.Calls;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.OutputAbstractions;

//public sealed class Runtime : IOutputRuntimeContext, IDisposable
public sealed partial class Runtime<TInputDevice, TOutputDevice>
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
	// Those among them that are not of the library. Null without any.
	private readonly ExtensionOutputs? _ExtensionOutputs;
	private readonly ImmutableArray<OutputButtonWithBindings> _ButtonRoutes;
	private readonly ImmutableArray<OutputAxisToButtonRoute> _AxisToButtonRoutes;
	private long? _AxisZoneNextDeadlineTicks;
	private readonly FrozenDictionary<ButtonTarget, OutputButtonStateIndex> _OutputStateIndexByTarget;
	private readonly ImmutableArray<TInputDevice> _Devices;
	// What is read each frame, by device index. An entry is null while its device is missing. Only the frame loop writes it.
	private readonly TInputDevice?[] _DeviceSlots;
	private readonly int[] _DeviceSlotIds;
	private readonly ImmutableArray<TOutputDevice> _OutputDevices;
	private readonly FrozenDictionary<uint, TOutputDevice> _OutputDevicesById;
	private readonly MacroEngine? _Macros;
	private readonly ITimeSource _Time;
	// Where the frame sends mouse movement, without the detour through _HeldInputs.
	private readonly IInputSynthesizer? _InputSynthesizer;

	// What routes and macros press goes through here, so that it can be released when the runtime ends.
	private readonly HeldInputSynthesizer? _HeldInputs;

	// In front of _HeldInputs, for everything that presses keys or mouse buttons.
	private readonly MacroInputs? _MacroInputs;
	private readonly bool _OwnsDevices;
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
	// Why the layer is the one it is. Only a watcher wants to know, and it changes only with the layer.
	private LayerChangeCause _CycledLayerCause;
	private bool _IsActiveLayerHeld;
	// Both are empty in a runtime that keeps its layer, see KeepLayer.
	private LayerCycleState[] _LayerCycles;
	private LayerHoldState[] _LayerHolds;
	private bool _HasActivatedInitialLayer;
	private readonly long[] _AxisInactiveSince;
	private readonly long[] _MouseInactiveSince;
	private readonly long[] _ScrollInactiveSince;
	private readonly bool[] _ContinuousByLayer;

	private sealed class LayerCycleState
	{
		public required ButtonSourceSlot Source { get; init; }
		/// <summary>Empty for a button that goes back to the layer before.</summary>
		public required int[] Layers { get; init; }
		public bool WasPressed;
	}

	private readonly record struct LayerHoldState(ButtonSourceSlot Source, int LayerId, bool Inverted);

	// Per-kind source slots: every distinct source is evaluated once per frame into the
	// flat value arrays below, by one monomorphic loop per kind (ResolveSources), so routes
	// and modifiers read by index and never dispatch on the kind of input.
	private readonly record struct JoystickAxisSlot(int Slot, int DeviceIndex, TInputDevice? Device, AxisBinding Binding);

	private readonly record struct JoystickButtonSlot(int Slot, int DeviceIndex, int ButtonNumber);

	// Pressed while the hats' bits under the mask equal the value (HatStates.Test).
	private readonly record struct JoystickHatSlot(int Slot, int DeviceIndex, ushort Mask, ushort Value);

	private readonly record struct KeySlot(int Slot, int Usage);

	private readonly record struct MouseButtonSlot(int Slot, MouseButton Button);

	private readonly record struct ConditionSlot(int Slot, IRuntimeCondition Condition);

	// Mutable: a virtual stick keeps its position here between frames.
	private struct MouseAxisSlot
	{
		public required int Slot;
		public required MouseAxis Axis;
		public required MouseAxisMode Mode;
		public required double Scale;
		public required int RecenterSlot;
		public double Position;
	}

	// Build-time registries, released once the runtime is built (registration is then closed).
	private PooledDictionary<INumberSource, int>? _AxisSourceRegistry = new();
	private PooledDictionary<IButtonSource, int>? _ButtonSourceRegistry = new();
	private PooledList<JoystickAxisSlot>? _JoystickAxisSlotBuilder = new();
	private PooledList<JoystickButtonSlot>? _JoystickButtonSlotBuilder = new();
	private PooledList<JoystickHatSlot>? _JoystickHatSlotBuilder = new();
	private PooledList<KeySlot>? _KeySlotBuilder = new();
	private PooledList<MouseButtonSlot>? _MouseButtonSlotBuilder = new();
	private PooledList<ConditionSlot>? _ConditionSlotBuilder = new();
	private PooledList<MouseAxisSlot>? _MouseAxisSlotBuilder = new();
	private PooledList<MouseAxisBinding>? _MouseAxisSourceBuilder = new();

	// Host inputs, opened on the first source that needs them.
	private readonly IHostInputFactory? _HostInput;

	/// <summary>Set by all processes that the profile watches, and by sources with data from outside. Null without any.</summary>
	private AutoResetEvent? _ConditionChanged;

	private MouseDevice? _Mouse;
	private KeyboardDevice? _Keyboard;
	private MouseState? _MouseState;
	private KeyboardState? _KeyboardState;
	private MouseState _LastMouseState;
	private bool _HasLastMouseState;

	private readonly JoystickAxisSlot[] _JoystickAxisSlots;
	private readonly JoystickButtonSlot[] _JoystickButtonSlots;
	private readonly JoystickHatSlot[] _JoystickHatSlots;
	private readonly KeySlot[] _KeySlots;
	private readonly MouseButtonSlot[] _MouseButtonSlots;
	private readonly ConditionSlot[] _ConditionSlots;
	private readonly MouseAxisSlot[] _MouseAxisSlots;

	// The bindings of _MouseAxisSlots, in their order. Only a handover reads them. A MouseStick isn't among them.
	private readonly ImmutableArray<MouseAxisBinding> _MouseAxisSources;
	private readonly double[] _AxisValues;
	private readonly bool[] _AxisAvailable;
	private readonly bool[] _ButtonsPressed;
	private readonly bool[] _ButtonsAvailable;
	private readonly InputFrame _Frame;

	// Frame-cadence floor (ms) while a continuous integrator (mouse/scroll movement or a
	// time-integrating axis modifier) is live; null when none, so the loop idles on events.
	private int? _ContinuousTickMs;
	private readonly int _UpdateIntervalMs;

	// Null if no modifier wants to ask. Then a frame has nothing to do for it.
	private FrameRequest? _FrameRequest;
	private const int DefaultUpdateIntervalMs = 4;

	public ImmutableArray<TOutputDevice> OutputDevices => _OutputDevices;
	public FrozenDictionary<int, TInputDevice> DevicesById { get; }
	public FrozenDictionary<int, int> DeviceIndexesById { get; }
	public ImmutableArray<TInputDevice> Devices => _Devices;
	public ITimeSource TimeSource => _Time;
	FrameRequest? IRuntimeContext.FrameRequest => _FrameRequest ??= _AxisSourceRegistry is null ? throw RegistrationClosed() : new();
	bool ITraceableRuntime.RequestsFrames => _FrameRequest is not null;
	public IInputSynthesizer? InputSynthesizer => _MacroInputs;

	int IRuntimeContext.ResolveLayer(LayerReference layer) =>
		_LayerTable.LayerIds.TryGetValue(layer, out var layerId)
			? layerId
			: throw new InvalidOperationException($"Unknown layer '{layer.LayerName}'.");

	void IRuntimeContext.ActivateLayer(int layerId)
	{
		ValidateLayerId(layerId);
		if (_KeepsLayer)
		{
			return;
		}

		ChooseLayer(layerId, LayerChangeCause.Macro);
	}

	void IRuntimeContext.DeactivateLayer(int layerId)
	{
		ValidateLayerId(layerId);
		if (_CycledLayerId == layerId && !_KeepsLayer)
		{
			ChooseLayer(0, LayerChangeCause.Macro);
		}
	}

	void IRuntimeContext.BackToPreviousLayer()
	{
		if (!_KeepsLayer)
		{
			BackToPreviousLayer(LayerChangeCause.Macro);
		}
	}

	void IRuntimeContext.CycleLayers(ReadOnlySpan<int> layerIds)
	{
		if (!_KeepsLayer)
		{
			CycleLayerSelection(layerIds, LayerChangeCause.Macro);
		}
	}

	public OutputButtonStateIndex? TryGetOutputStateIndex(OutputButtonBinding binding) => TryGetTargetStateIndex(binding);

	public OutputButtonStateIndex? TryGetTargetStateIndex(ButtonTarget target) =>
		_OutputStateIndexByTarget.TryGetValue(target, out var index) ? index : null;

	IInputSynthesizer? IButtonSinkContext.Synthesizer => _MacroInputs;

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
		public required IButtonSource? ButtonSource { get; init; }
		/// <summary>Button source slot index; -1 for a target without a button source.</summary>
		public required int SourceSlot { get; init; }
		public required int RouteIndex { get; init; }
	}

	private sealed class OutputAxisRoute
	{
		public required TOutputDevice OutputDevice { get; init; }
		public required AxisSourceSlot SourceSlot { get; init; }
		// Only used to log the raw sample of a joystick source.
		public required int SourceDeviceIndex { get; init; }
		public required IAxisSource Source { get; init; }
		public required Axis OutputAxis { get; init; }

		/// <summary>Null if the output axis isn't smoothed. All routes to the same one have the same.</summary>
		public SmoothedOutput? Smoothed { get; set; }

		/// <summary>Null if no step of a macro moves the output axis. All routes to the same one have the same.</summary>
		public MacroAxis? Moved { get; set; }

		/// <summary>One of these two is there, so what a route writes doesn't just go to the device.</summary>
		public bool HasDetour { get; set; }
		public required double Scale { get; init; }
		public required double Offset { get; init; }
		public required IAxisModifier? Modifier { get; init; }
		public required IRuntimeAxisModifier? RuntimeModifier { get; init; }
	}

	private sealed class OutputMouseAxisRoute
	{
		public required AxisSourceSlot SourceSlot { get; init; }
		public required IAxisSource Source { get; init; }
		public required IAxisModifier? Modifier { get; init; }
		public required MouseDirection Direction { get; init; }
		public required double Sensitivity { get; init; }
		public required IRuntimeAxisModifier? RuntimeModifier { get; init; }

		// Sub-pixel remainder carried across frames so slow movement isn't lost to
		// integer truncation.
		public double Accumulator;
	}

	private sealed class OutputScrollAxisRoute
	{
		public required AxisSourceSlot SourceSlot { get; init; }
		public required IAxisSource Source { get; init; }
		public required IAxisModifier? Modifier { get; init; }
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
		public required AxisSourceSlot SourceSlot { get; init; }
		public required IAxisSource Source { get; init; }
		public required double Min { get; init; }
		public required double Max { get; init; }
		public required bool IncludeMax { get; init; }
		public required bool Inverted { get; init; }
		public required AxisZoneTriggerMode Mode { get; init; }
		public required TimeSpan? OwnPulse { get; init; }
		public required FollowedSettings<ZoneSettings> Settings { get; init; }
		public required ZoneEntry Entry { get; init; }
		public required OutputButtonStateIndex OutputButtonStateIndex { get; init; }

		public ZoneActivation Zone;

		/// <summary>Only for one with an <see cref="Entry"/>.</summary>
		public ZoneSide Side;

		/// <summary>Of a pulse that begins now. It keeps this until it is over.</summary>
		public double PulseSeconds => OwnPulse?.TotalSeconds ?? Settings.Current.PulseMs / 1000.0;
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
	/// the pulse of the route on entering range, then waits (cooldown)
	/// until the axis leaves the zone. The earliest live pulse deadline is folded into
	/// <paramref name="earliestDeadline"/> so the run loop can wake to end the pulse.
	/// </summary>
	private bool AdvanceZoneActivation(
		bool inRange,
		OutputAxisToButtonRoute route,
		long now,
		ref long? earliestDeadline)
	{
		ref var zone = ref route.Zone;
		if (route.Mode == AxisZoneTriggerMode.Hold)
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
			zone.PulseDeadlineTicks = now + (long)(route.PulseSeconds * _Time.Frequency);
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
		LayerRoutingTable? layerTable = null,
		IHostInputFactory? hostInput = null,
		ImmutableArray<IButtonSource> unusedStates = default,
		bool readsUnusedStates = false,
		bool enableLiveTuning = false,
		DeviceOwnership deviceOwnership = DeviceOwnership.Runtime,
		ImmutableArray<int> missingDeviceIds = default,
		LostDevices lostDevices = LostDevices.Neutral,
		ImmutableArray<ButtonTarget> auxiliaryTargets = default,
		bool opensExtensionOutputs = true,
		ICollection<IDisposable>? opened = null,
		bool opensOutsideSources = true,
		List<IOutsideRuntimeSource>? outsideSources = null,
		ImmutableArray<OutputRules> outputs = default,
		SettingsSource? settings = null,
		IButtonSource? pauseWhilePressed = null,
		IMacroHost? macroHost = null,
		IOutputDeviceFactory? macroHostFactory = null)
	{
		// Before anything that may follow them.
		_Settings = settings;
		_GivenMacroHost = macroHost;
		_MacroHostFactory = macroHostFactory;
		_OpensExtensions = opensExtensionOutputs;
		// If something after this fails, nobody has this runtime, and whoever builds it closes them.
		opened?.Add(_Connections);
		_OpensOutsideSources = opensOutsideSources;
		_OutsideSources = outsideSources ?? [];
		_OwnsDevices = deviceOwnership == DeviceOwnership.Runtime;
		Name = name;
		// Before the first modifier is made: a curve asks for it.
		_Tuning = enableLiveTuning ? new() : null;
		_HostInput = hostInput;
		_DebugLogger = debugLogger;
		_Time = timeSource;
		// Two runtimes that are given the same one share what is held, for a handover.
		_HeldInputs = inputSynthesizer switch
		{
			null => null,
			HeldInputSynthesizer held => held,
			_ => new(inputSynthesizer),
		};
		_MacroInputs = _HeldInputs is null ? null : new(_HeldInputs);
		_InputSynthesizer = _HeldInputs?.Inner;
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

			// After the connected ones, so that a setup where nothing is missing is laid out as it always was.
			foreach (var missingId in missingDeviceIds.IsDefault ? [] : missingDeviceIds)
			{
				indexesById.Add(missingId, indexesById.Count);
			}

			DeviceIndexesById = indexesById.ToFrozenDictionary();
		}
		_DeviceSlots = new TInputDevice?[DeviceIndexesById.Count];
		_DeviceSlotIds = new int[_DeviceSlots.Length];
		_Devices.AsSpan().CopyTo(_DeviceSlots!);
		foreach (var (slotId, index) in DeviceIndexesById)
		{
			_DeviceSlotIds[index] = slotId;
		}

		_Held = new HeldButtons[_DeviceSlots.Length];
		_LostIsNeutral = lostDevices == LostDevices.Neutral;
		_LayerTable = layerTable ?? LayerRoutingTable.Build([Layer.Main], [], [], [], [], [], [], [], []);
		_ActiveSelection = _LayerTable.Selections[0];
		_CycledLayerId = _LayerTable.Start;
		// Before everything else, see UsePauseButton.
		_PauseButton = pauseWhilePressed is null ? null : UsePauseButton(pauseWhilePressed);
		_LayerCycles =
		[
			.._LayerTable.Cycles.Select(cycle => new LayerCycleState
			{
				Source = RegisterButtonSource(cycle.Source),
				Layers = cycle.Layers.Select(layer => _LayerTable.LayerIds[layer]).ToArray(),
			}),
			.._LayerTable.Backs.Select(back => new LayerCycleState { Source = RegisterButtonSource(back.Source), Layers = [] }),
		];
		_LayerHolds = _LayerTable.Holds.Select(hold => new LayerHoldState(
			RegisterButtonSource(hold.Source),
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

		foreach (var target in auxiliaryTargets.IsDefault ? [] : auxiliaryTargets)
		{
			allOutputButtons.Add(target);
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
						ButtonSource = null,
						SourceSlot = -1,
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
						ButtonSource = source,
						SourceSlot = RegisterButtonSource(source).Index,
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
				SourceSlot = RegisterAxisSource(route.Source),
				SourceDeviceIndex = route.Source is AxisBinding joystickAxis ? DeviceIndexesById[joystickAxis.DeviceId] : -1,
				Source = route.Source,
				OutputAxis = route.OutputBinding.Axis,
				Scale = route.Scale,
				Offset = route.Offset,
				Modifier = route.Modifier,
				RuntimeModifier = CreateModifier(route, route.Modifier),
			})
		];
		_AxisInactiveSince = new long[_AxisRoutes.Length];
		Array.Fill(_AxisInactiveSince, -1L);
		_OutputDevices = outputDevices;
		_OutputDevicesById = outputDevices.ToFrozenDictionary(device => device.DeviceId);

		// Build the apply sink for each output-button state index, once, from its target.
		var sinks = new IButtonStateSink[_OutputButtonStates.Length];
		if (!outputs.IsDefaultOrEmpty || _OutputStateIndexByTarget.Any(static entry => entry.Key.IsOfExtension))
		{
			_ExtensionOutputs = new(opensExtensionOutputs, _Connections, _Settings);
			opened?.Add(_ExtensionOutputs);
		}

		foreach (var (target, index) in _OutputStateIndexByTarget)
		{
			if (!target.IsOfExtension)
			{
				sinks[index.Value] = target.CreateRuntimeSink(this);
				continue;
			}

			sinks[index.Value] = _ExtensionOutputs!.Open(target, this);
		}

		_Sinks = [..sinks];
		
		_AxisToButtonRoutes =
		[
			..mergedAxisZoneRoutes.Select(route => new OutputAxisToButtonRoute
			{
				SourceSlot = RegisterAxisSource(route.Source),
				Source = route.Source,
				Min = route.Min,
				Max = route.Max,
				IncludeMax = route.IncludeMax,
				Inverted = route.Inverted,
				Mode = route.Mode,
				OwnPulse = route.PulseDuration,
				Settings = Follow(route.Settings),
				Entry = route.Entry,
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
					SourceSlot = RegisterAxisSource(route.Source),
					Source = route.Source,
					Modifier = route.Modifier,
					Direction = route.Direction,
					Sensitivity = route.Sensitivity,
					RuntimeModifier = CreateModifier(route, route.Modifier),
				};
			})
		];
		_ScrollAxisRoutes =
		[
			..mergedAxisToScrollRoutes.Select(route => new OutputScrollAxisRoute
			{
				SourceSlot = RegisterAxisSource(route.Source),
				Source = route.Source,
				Modifier = route.Modifier,
				Axis = route.Axis,
				Unit = route.Unit,
				Sensitivity = route.Sensitivity,
				RuntimeModifier = CreateModifier(route, route.Modifier),
			})
		];
		_MouseInactiveSince = new long[_MouseAxisRoutes.Length];
		_ScrollInactiveSince = new long[_ScrollAxisRoutes.Length];
		Array.Fill(_MouseInactiveSince, -1L);
		Array.Fill(_ScrollInactiveSince, -1L);
		var updateIntervalMs = Math.Max(1, (int)Math.Round(updateInterval?.TotalMilliseconds ?? DefaultUpdateIntervalMs));
		_CurrentStates = new JoystickState?[_DeviceSlots.Length];
		_HasReportedFailure = new bool[_DeviceSlots.Length + 2];
		_FailureMessages = [.._HasReportedFailure.Select(static _ => new ReadFailureMessage())];
		var hasLayerHooks = _LayerTable.LifecycleActions.Any(actions =>
			!actions.OnActivated.IsDefaultOrEmpty || !actions.OnDeactivated.IsDefaultOrEmpty);
		_Macros = mergedMacroRoutes.IsEmpty && !hasLayerHooks
			? null
			: new MacroEngine(
				mergedMacroRoutes,
				_LayerTable.LifecycleActions,
				this,
				_MacroInputs,
				updateIntervalMs * _Time.Frequency / 1000,
				IncrementPressers,
				DecrementPressers,
				IncrementSuppressors,
				DecrementSuppressors);
		// The engine has registered these sources already, so this adds none.
		_MacroSourceSlots = [..mergedMacroRoutes.Select(route => RegisterButtonSource(route.Binding).Index)];

		_ValueOutputs = OpenValueOutputs(outputs);

		if (readsUnusedStates)
		{
			foreach (var state in unusedStates)
			{
				try
				{
					AddButtonSource(state);
				}
				catch (Exception exception)
				{
					// Nothing uses it, so the rest is still worth reading. It just has no value.
					Console.Error.WriteLine($"{state} can't be read: {exception.Message}");
				}
			}
		}

		// Every route, modifier and macro has registered its sources: close registration
		// and lay the slots out for the per-frame resolve.
		_JoystickAxisSlots = [.._JoystickAxisSlotBuilder!.Span];
		_JoystickButtonSlots = [.._JoystickButtonSlotBuilder!.Span];
		_JoystickHatSlots = [.._JoystickHatSlotBuilder!.Span];
		_KeySlots = [.._KeySlotBuilder!.Span];
		_MouseButtonSlots = [.._MouseButtonSlotBuilder!.Span];
		_ConditionSlots = [.._ConditionSlotBuilder!.Span];
		_MouseAxisSlots = [.._MouseAxisSlotBuilder!.Span];
		_MouseAxisSources = [.._MouseAxisSourceBuilder!.Span];
		_MouseAxisSourceBuilder.Dispose();
		_MouseAxisSourceBuilder = null;
		_ComputedSlots = [.._ComputedSlotBuilder!.Span];
		_ComputedSources = [.._ComputedSourceBuilder!.Span];
		_Presses = PressesOf(_ComputedSlots);
		if (!readsUnusedStates && !unusedStates.IsDefaultOrEmpty)
		{
			_Unused = AddUnusedStates(unusedStates);
		}

		_ConditionSources = [.._ConditionSourceBuilder!.Span];

		// Relative mouse/scroll movement, time-integrating axis modifiers and computed sources keep
		// changing between device events, so they need a steady tick to converge smoothly.
		var hasContinuousSource = HasContinuousComputedSource;
		var needsContinuousTick = !_MouseAxisRoutes.IsEmpty
			|| !_ScrollAxisRoutes.IsEmpty
			|| hasContinuousSource
			|| _FrameRequest is not null
			|| _AxisRoutes.Any(route => route.RuntimeModifier is IContinuousRuntimeModifier);
		_UpdateIntervalMs = updateIntervalMs;
		_ContinuousTickMs = needsContinuousTick ? updateIntervalMs : null;
		_ContinuousByLayer = new bool[_LayerTable.Selections.Length];
		for (var layer = 0; layer < _ContinuousByLayer.Length; layer++)
		{
			var selection = _LayerTable.Selections[layer];
			// A computed source goes on in every layer: also one that no route reads there can select layers.
			_ContinuousByLayer[layer] = hasContinuousSource || selection.Mouse.Any(active => active) || selection.Scroll.Any(active => active);
			for (var axis = 0; axis < _AxisRoutes.Length; axis++)
				_ContinuousByLayer[layer] |= selection.Axes[axis] && _AxisRoutes[axis].RuntimeModifier is IContinuousRuntimeModifier;
		}

		_AxisValues = new double[_AxisSourceRegistry!.Count];
		_AxisAvailable = new bool[_AxisValues.Length];
		_ButtonsPressed = new bool[_ButtonSourceRegistry!.Count];
		_ButtonsAvailable = new bool[_ButtonsPressed.Length];
		_AxisLost = new LossCause[_AxisValues.Length];
		_ButtonsLost = new LossCause[_ButtonsPressed.Length];
		_ProblemReporters = FindProblemReporters();
		_NextDevices = [.._DeviceSlots];
		_AxisNeutral = [.._JoystickAxisSlots.Select(static slot => slot.Binding.NeutralValue)];
		UseLacking(FindLacking(_DeviceSlots));
		_Frame = new(_CurrentStates, _AxisValues, _AxisAvailable, _ButtonsPressed, _ButtonsAvailable) { AxesLost = _AxisLost, ButtonsLost = _ButtonsLost };
		_AxisSourceRegistry.Dispose();
		_ButtonSourceRegistry.Dispose();
		_JoystickAxisSlotBuilder.Dispose();
		_JoystickButtonSlotBuilder.Dispose();
		_JoystickHatSlotBuilder.Dispose();
		_KeySlotBuilder.Dispose();
		_MouseButtonSlotBuilder.Dispose();
		_ConditionSlotBuilder.Dispose();
		_ConditionSourceBuilder.Dispose();
		_ConditionSourceBuilder = null;
		_MouseAxisSlotBuilder.Dispose();
		_ComputedSlotBuilder.Dispose();
		_ComputedSourceBuilder.Dispose();
		_ComputedPath?.Dispose();
		_ComputedSlotBuilder = null;
		_ComputedSourceBuilder = null;
		_ComputedPath = null;
		_AxisSourceRegistry = null;
		_ButtonSourceRegistry = null;
		_JoystickAxisSlotBuilder = null;
		_JoystickButtonSlotBuilder = null;
		_JoystickHatSlotBuilder = null;
		_KeySlotBuilder = null;
		_MouseButtonSlotBuilder = null;
		_ConditionSlotBuilder = null;
		_MouseAxisSlotBuilder = null;
	}

	/// <summary>Makes the runtime object of a route's modifier, and remembers what that reads.</summary>
	private IRuntimeAxisModifier? CreateModifier(IRoute route, IAxisModifier? modifier)
	{
		if (modifier is null)
		{
			return null;
		}

		_SourceReads!.Reader = route;
		var runtime = modifier.CreateModifierRuntimeContext(this);
		_SourceReads.Reader = null;
		return runtime;
	}

	/// <param name="source">A value too: it has a place among the axes, but nothing that wants an axis gets it.</param>
	private AxisSourceSlot AddAxisSource(INumberSource source)
	{
		var registry = _AxisSourceRegistry ?? throw RegistrationClosed();
		_SourceReads?.Add(source);
		if (registry.TryGetValue(source, out var existing))
		{
			return new(existing);
		}

		var slot = registry.Count;
		switch (source)
		{
			case IComputedAxisSource computed:
				slot = AddComputedAxis(computed);
				break;
			case ComputedAxisBinding computed:
				slot = AddComputedAxis(computed);
				break;
			case IComputedValueSource computed:
				slot = AddComputedValue(computed);
				break;
			case AxisBinding binding:
				_JoystickAxisSlotBuilder!.Add(new(
					slot, DeviceIndexesById[binding.DeviceId], _DeviceSlots[DeviceIndexesById[binding.DeviceId]], binding));
				break;
			case MouseAxisBinding mouseAxis:
			{
				if (!(mouseAxis.CountsPerUnit > 0))
				{
					throw new InvalidOperationException(
						$"{mouseAxis}: CountsPerUnit must be positive.");
				}

				if (mouseAxis is { Mode: MouseAxisMode.VirtualStick, Recenter: { } button } && IsComputed(button))
				{
					slot = AddMouseStick(mouseAxis, button);
					break;
				}

				EnsureMouse();
				// Buttons resolve before axes each frame, so the recenter slot is current.
				var recenterSlot = mouseAxis is { Mode: MouseAxisMode.VirtualStick, Recenter: { } recenter }
					? AddButtonSource(recenter).Index
					: -1;
				_MouseAxisSourceBuilder!.Add(mouseAxis);
				_MouseAxisSlotBuilder!.Add(new()
				{
					Slot = slot,
					Axis = mouseAxis.Axis,
					Mode = mouseAxis.Mode,
					Scale = (mouseAxis.Invert ? -1.0 : 1.0) / mouseAxis.CountsPerUnit,
					RecenterSlot = recenterSlot,
				});
				break;
			}
			default:
				throw new NotSupportedException($"Axis source {source} is not supported by this runtime.");
		}

		registry.Add(source, slot);
		return new(slot);
	}

	private void EnsureMouse() =>
		_Mouse ??= _HostInput?.OpenMouse()
			?? throw new NotSupportedException("The profile reads the mouse, but this platform provides no mouse input.");

	private void EnsureKeyboard() =>
		_Keyboard ??= _HostInput?.OpenKeyboard()
			?? throw new NotSupportedException("The profile reads the keyboard, but this platform provides no keyboard input.");

	private ButtonSourceSlot AddButtonSource(IButtonSource source)
	{
		var registry = _ButtonSourceRegistry ?? throw RegistrationClosed();
		_SourceReads?.Add(source);
		if (registry.TryGetValue(source, out var existing))
		{
			return new(existing);
		}

		var slot = registry.Count;
		switch (source)
		{
			case IComputedButtonSource computed:
				slot = AddComputedButton(computed);
				break;
			case AxisZoneState zone:
				slot = AddZone(zone);
				break;
			case ToggleState toggle:
				slot = AddToggle(toggle);
				break;
			case InvertedButton inverted:
				slot = AddInverted(inverted);
				break;
			case CombinedState combined:
				slot = AddCombined(combined);
				break;
			case ComparedState compared:
				slot = AddCompared(compared);
				break;
			case RangeState range:
				slot = AddRange(range);
				break;
			case LayerState layer:
				slot = AddLayerState(layer);
				break;
			case PressState press:
				slot = AddPress(press);
				break;
			case ButtonBinding binding:
				_JoystickButtonSlotBuilder!.Add(new(slot, DeviceIndexesById[binding.DeviceId], binding.ButtonNumber));
				break;
			case HatBinding hat:
				var (mask, value) = HatStates.Test(hat.HatNumber, hat.Direction);
				_JoystickHatSlotBuilder!.Add(new(slot, DeviceIndexesById[hat.DeviceId], mask, value));
				break;
			case KeyBinding key:
				if (key.Key.UsagePage != Key.KeyboardUsagePage || key.Key.Usage >= KeyboardState.KeyCount)
				{
					throw new NotSupportedException(
						$"{key}: only keys on the HID keyboard page can be read as input.");
				}

				EnsureKeyboard();
				_KeySlotBuilder!.Add(new(slot, key.Key.Usage));
				break;
			case MouseButtonBinding mouseButton:
				if ((uint)(mouseButton.Button.Index - 1) >= 64)
				{
					throw new NotSupportedException($"{mouseButton}: mouse buttons are 1..64.");
				}

				EnsureMouse();
				_MouseButtonSlotBuilder!.Add(new(slot, mouseButton.Button));
				break;
			case IConditionSource condition:
				var hostInput = _HostInput is null ? null : new SharedConditionHostInput(_HostInput, _ConditionChanged ??= new(false));
				_ConditionSlotBuilder!.Add(new(slot, condition.OpenCondition(hostInput)));
				_ConditionSourceBuilder!.Add(condition);
				break;
			default:
				throw new NotSupportedException($"Button source {source} is not supported by this runtime.");
		}

		registry.Add(source, slot);
		return new(slot);
	}

	private static InvalidOperationException RegistrationClosed() =>
		new("Input sources can only be registered while the runtime is being built.");

	/// <summary>
	/// Evaluates every registered source once for this frame. One loop per source kind, each
	/// monomorphic, so the only dispatch left is the device's own normalization.
	/// </summary>
	[MethodImpl(MethodImplOptions.AggressiveOptimization)]
	private void ResolveSources()
	{
		var states = _CurrentStates;
		// Buttons first: a mouse virtual stick reads its recenter button.
		var buttonsPressed = _ButtonsPressed;
		var buttonsAvailable = _ButtonsAvailable;
		foreach (ref readonly var slot in _JoystickButtonSlots.AsSpan())
		{
			ref readonly var entry = ref states[slot.DeviceIndex];
			var available = entry.HasValue;
			buttonsAvailable[slot.Slot] = available;
			buttonsPressed[slot.Slot] = available &&
				Nullable.GetValueRefOrDefaultRef(in entry).IsButtonPressed(slot.ButtonNumber);
		}

		foreach (ref readonly var slot in _JoystickHatSlots.AsSpan())
		{
			ref readonly var entry = ref states[slot.DeviceIndex];
			var available = entry.HasValue;
			buttonsAvailable[slot.Slot] = available;
			buttonsPressed[slot.Slot] = available &&
				(Nullable.GetValueRefOrDefaultRef(in entry).Hats.Bits & slot.Mask) == slot.Value;
		}

		if (_KeySlots.Length != 0)
		{
			var keyboardAvailable = _KeyboardState.HasValue;
			ref readonly var keyboard = ref Nullable.GetValueRefOrDefaultRef(in _KeyboardState);
			foreach (ref readonly var slot in _KeySlots.AsSpan())
			{
				buttonsAvailable[slot.Slot] = keyboardAvailable;
				buttonsPressed[slot.Slot] = keyboardAvailable && keyboard.IsKeyDown(slot.Usage);
			}
		}

		var mouseAvailable = _MouseState.HasValue;
		ref readonly var mouse = ref Nullable.GetValueRefOrDefaultRef(in _MouseState);
		foreach (ref readonly var slot in _MouseButtonSlots.AsSpan())
		{
			buttonsAvailable[slot.Slot] = mouseAvailable;
			buttonsPressed[slot.Slot] = mouseAvailable && mouse.IsButtonPressed(slot.Button);
		}

		foreach (ref readonly var slot in _ConditionSlots.AsSpan())
		{
			buttonsAvailable[slot.Slot] = true;
			buttonsPressed[slot.Slot] = slot.Condition.IsActive;
		}

		var axisValues = _AxisValues;
		var axisAvailable = _AxisAvailable;
		foreach (ref readonly var slot in _JoystickAxisSlots.AsSpan())
		{
			ref readonly var entry = ref states[slot.DeviceIndex];
			if (entry.HasValue)
			{
				// There is a state only for a device that is there.
				axisValues[slot.Slot] = slot.Device!.ReadNormalizedAxisValue(
					in Nullable.GetValueRefOrDefaultRef(in entry), slot.Binding);
				axisAvailable[slot.Slot] = true;
			}
			else
			{
				axisValues[slot.Slot] = 0.0;
				axisAvailable[slot.Slot] = false;
			}
		}

		// A device that is lost counts as let go: its buttons are released and its axes are in neutral.
		if (_IsStateMissing | _HadLost)
		{
			ResolveLost();
		}

		if (_MouseAxisSlots.Length != 0)
		{
			ResolveMouseAxes(mouseAvailable, in mouse);
		}

		if (_ComputedSlots.Length != 0)
		{
			ResolveComputedSources();
		}
	}

	private void ResolveMouseAxes(bool mouseAvailable, in MouseState mouse)
	{
		// Movement since the previous frame that had a mouse state; the first one only
		// takes the baseline.
		long deltaX = 0, deltaY = 0, deltaWheel = 0;
		if (mouseAvailable)
		{
			if (_HasLastMouseState)
			{
				deltaX = mouse.X - _LastMouseState.X;
				deltaY = mouse.Y - _LastMouseState.Y;
				deltaWheel = mouse.Wheel - _LastMouseState.Wheel;
			}

			_LastMouseState = mouse;
			_HasLastMouseState = true;
		}

		var axisValues = _AxisValues;
		var axisAvailable = _AxisAvailable;
		var buttonsPressed = _ButtonsPressed;
		foreach (ref var slot in _MouseAxisSlots.AsSpan())
		{
			var delta = slot.Axis switch
			{
				MouseAxis.X => deltaX,
				MouseAxis.Y => deltaY,
				_ => deltaWheel,
			} * slot.Scale;
			if (slot.Mode == MouseAxisMode.Delta)
			{
				axisValues[slot.Slot] = delta;
			}
			else
			{
				// The position holds while the mouse is unavailable; only movement and the
				// recenter button change it.
				slot.Position = slot.RecenterSlot >= 0 && buttonsPressed[slot.RecenterSlot]
					? 0.0
					: Math.Clamp(slot.Position + delta, -1.0, 1.0);
				axisValues[slot.Slot] = mouseAvailable ? slot.Position : 0.0;
			}

			axisAvailable[slot.Slot] = mouseAvailable;
		}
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

	/// <summary>Whether it was said that something can't be read: by device, then the mouse and the keyboard.</summary>
	private readonly bool[] _HasReportedFailure;

	/// <summary>By the same places.</summary>
	private readonly ReadFailureMessage[] _FailureMessages;

	private int MouseFailure => _DeviceSlots.Length;
	private int KeyboardFailure => _DeviceSlots.Length + 1;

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

			var waitHandles = TakeWaitHandles(cancellationToken);
			var cancelIndex = waitHandles.Length - 1;
			if (_LostIsNeutral && (Array.IndexOf(_DeviceSlots, null) >= 0 || _Lacking is not null))
			{
				// What is missing from the start counts as let go, and the outputs say so before anything moves.
				_DevicesChanged.Set();
			}

			if (_HasStartPositions)
			{
				_DevicesChanged.Set();
			}

			if (_OutsideSources.Count > 0)
			{
				// Data that is there already counts at once, and what waits for its data is at rest.
				_DevicesChanged.Set();
			}

			if (_PauseWhen is not null || _PauseUnless is not null || _PauseButton is not null)
			{
				RunPausing(waitHandles, cancellationToken, debugLogger);
				return;
			}

			while (true)
			{
				var timeout = ComputeWaitTimeoutMs();
				if (WaitHandle.WaitAny(waitHandles, timeout) == cancelIndex)
				{
					break;
				}

				ProcessFrame(debugLogger);
				if (_AreWaitHandlesStale)
				{
					if (_IsStopWanted)
					{
						break;
					}

					// A device came or went in this frame. The one that went is closed already.
					waitHandles = TakeWaitHandles(cancellationToken);
					cancelIndex = waitHandles.Length - 1;
				}
			}
		}
		finally
		{
			// Otherwise a key that a macro or a held button has down stays down in the system when the script ends.
			if (_OwnsDevices)
			{
				try
				{
					// First, because one of them may press keys itself.
					EndTest(isLast: true);
					EndSend();
					_ExtensionOutputs?.ReleaseAll();
				}
				finally
				{
					_HeldInputs?.ReleaseAll();
					foreach (var outputDevice in _OutputDevices)
					{
						try
						{
							// A vJoy device keeps what was written last, so a button or a hat would stay pressed in the game.
							outputDevice.ReleaseButtons();
						}
						finally
						{
							outputDevice.Dispose();
						}
					}
				}
			}

			KeepLastLayer();

			// The process may end before anybody else writes them. Last, because it can wait for whoever reads them.
			foreach (var message in _FailureMessages)
			{
				message.Execute();
			}
		}
	}

	public int ComputeWaitTimeoutMs()
	{
		if (_Send is { IsHolding: true } holding)
		{
			// There is no frame until then, so nothing else is due.
			return MillisecondsUntil(holding.NextTicks);
		}

		if (_AreLayerStatesOld)
		{
			return 0;
		}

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

		if ((_Presses.Length != 0 || _Unused is not null) && NextPressDeadline() is { } pressDeadline &&
		    (deadline is null || pressDeadline < deadline))
		{
			deadline = pressDeadline;
		}

		if (_Send is { } send && (deadline is null || send.NextTicks < deadline))
		{
			deadline = send.NextTicks;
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
		// So does a modifier that asked in the last frame, until it has come to rest.
		if (_ContinuousTickMs is { } tick && (_ContinuousByLayer[_ActiveLayerId] || _FrameRequest is { IsWanted: true }) && (ms == Timeout.Infinite || tick < ms))
		{
			ms = tick;
		}

		return ms;
	}

	public void ProcessFrame(DebugLogger? debugLogger = null)
	{
		debugLogger ??= _DebugLogger;
		if (_Send is { } send && HoldForSend(send))
		{
			return;
		}

		if (_Tuning is { HasPending: true } tuning)
		{
			tuning.ApplyPending();
		}

		if (_FrameRequest is { } request)
		{
			request.IsWanted = false;
		}

		ReadInputs();
		ResolveSources();
		var layer = _ActiveLayerId;
		SelectLayer();
		var shouldLogNow = debugLogger?.ShouldLogNow() is true;

		_Macros?.Step(_Frame, _ActiveSelection.Macros);
		SelectLayer();
		if (_HasLayerStates)
		{
			NoteLayerChange(layer != _ActiveLayerId);
		}

		if (_HadLost)
		{
			LetGoOfLostAxes();
		}

		StepAxisZones();
		ApplyButtons(shouldLogNow ? debugLogger : null);
		if (_Hats is { } hats)
		{
			WriteHats(hats);
		}

		if (_MouseMoves is { } moves)
		{
			StepMouseMoves(moves);
		}

		if (_MacroAxes is { } moved)
		{
			StepMacroAxes(moved);
		}

		if (_Trace is { } trace)
		{
			ApplyAxesTraced(trace, shouldLogNow ? debugLogger : null);
			TraceMacroAxes(trace);
		}
		else
		{
			ApplyAxes(shouldLogNow ? debugLogger : null);
			StepMouseAxes();
			StepScrollAxes();
		}

		if (_SmoothedOutputs is { } smoothed)
		{
			StepSmoothedOutputs(smoothed);
		}

		if (_ValueOutputs is { } outputs)
		{
			ShowValues(outputs);
		}

		// Commit this frame's synthesized events (macro keys + mouse moves/buttons/scroll)
		// in one batch. No-op when no synthesizer is configured or none were emitted.
		_InputSynthesizer?.Flush();
	}

	/// <summary>The state of every device as it is now.</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private void ReadInputs()
	{
		var currentStates = _CurrentStates;
		currentStates.AsSpan().Clear();

		if (Volatile.Read(ref _HasPendingDevices))
		{
			ApplyPendingDevices();
		}

		var devices = _DeviceSlots;
		var held = _Held;
		_IsStateMissing = false;
		for (var deviceIndex = 0; deviceIndex < devices.Length; deviceIndex++)
		{
			// A device that is missing isn't read, so it costs nothing.
			if (devices[deviceIndex] is not { } device)
			{
				_IsStateMissing = true;
				continue;
			}

			// The device writes its state where the frame reads it. A state is large, and on the way through a local
			// it would be copied once more for every device in every frame.
			ref var entry = ref currentStates[deviceIndex];
			if (device.TryReadState(out Unsafe.AsRef(in Nullable.GetValueRefOrDefaultRef(in entry)), out var error))
			{
				if (JoystickStateEntry.CanMarkInPlace)
				{
					JoystickStateEntry.MarkAsRead(ref entry);
				}
				else
				{
					JoystickStateEntry.AssignAsRead(ref entry);
				}

				if (held[deviceIndex].IsActive)
				{
					entry = WithoutHeld(deviceIndex, in Nullable.GetValueRefOrDefaultRef(in entry));
				}

				_HasReportedFailure[deviceIndex] = false;
			}
			else
			{
				// Whatever the device has written there doesn't count.
				entry = null;
				_IsStateMissing = true;
				if (!_HasReportedFailure[deviceIndex])
				{
					_HasReportedFailure[deviceIndex] = true;
					OnReadFailed(deviceIndex, error);
				}
			}
		}

		if (_Mouse is not null)
		{
			_MouseState = ReadHostState(_Mouse.TryReadState(out var mouseState, out var mouseError),
				mouseState, mouseError, MouseFailure);
		}

		if (_Keyboard is not null)
		{
			_KeyboardState = ReadHostState(_Keyboard.TryReadState(out var keyboardState, out var keyboardError),
				keyboardState, keyboardError, KeyboardFailure);
		}
	}

	private T? ReadHostState<T>(bool succeeded, T state, string? error, int failure) where T : struct
	{
		if (succeeded)
		{
			_HasReportedFailure[failure] = false;
			return state;
		}

		if (!_HasReportedFailure[failure])
		{
			_HasReportedFailure[failure] = true;
			if (error is not null)
			{
				_FailureMessages[failure].Write(error);
			}
		}

		return null;
	}

	private int _ActiveLayerId;

	private void ValidateLayerId(int layerId)
	{
		if ((uint)layerId >= (uint)_LayerTable.Selections.Length)
			throw new ArgumentOutOfRangeException(nameof(layerId));
	}

	private void CycleLayerSelection(ReadOnlySpan<int> layerIds, LayerChangeCause cause)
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
		ChooseLayer(layerIds[(currentIndex + 1) % layerIds.Length], cause);
	}

	private void SelectLayer()
	{
		var frame = _Frame;
		foreach (var cycle in _LayerCycles)
		{
			var pressed = frame.IsButtonPressed(cycle.Source);
			if (pressed && !cycle.WasPressed)
			{
				if (cycle.Layers.Length == 0)
				{
					BackToPreviousLayer(LayerChangeCause.Cycle);
				}
				else
				{
					CycleLayerSelection(cycle.Layers, LayerChangeCause.Cycle);
				}
			}

			cycle.WasPressed = pressed;
		}

		var selected = _CycledLayerId;
		foreach (var hold in _LayerHolds)
		{
			// An unavailable hold button selects nothing, inverted or not. Neither does one without its data from outside.
			if (frame.IsButtonAvailable(hold.Source) && frame.IsButtonPressed(hold.Source) != hold.Inverted
				&& !(hold.Inverted && IsLetGo(_ButtonsLost[hold.Source.Index])))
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

		SwitchTo(selected);
	}

	/// <summary>Makes a layer the active one, without its hooks.</summary>
	private void SwitchTo(int selected)
	{
		var now = _Time.GetTimestamp();
		var previous = _ActiveSelection;
		var next = _LayerTable.Selections[selected];
		_Macros?.CancelInactive(previous.Macros, next.Macros);
		for (var i = 0; i < _AxisRoutes.Length; i++)
		{
			if (previous.Axes[i] && !next.Axes[i])
				_AxisInactiveSince[i] = now;
			else if (!previous.Axes[i] && next.Axes[i])
				ResumeAxis(i, previous.Axes, next.Axes, now);
		}
		RestAxisOutputs(previous, next);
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
		// A hold that ends uncovers the layer below it, however that one was chosen.
		var isHeld = selected != _CycledLayerId;
		_Trace?.RecordLayerChange(new(selected, _ActiveLayerId,
			isHeld || _IsActiveLayerHeld ? LayerChangeCause.Hold : _CycledLayerCause));
		_IsActiveLayerHeld = isHeld;
		_ActiveSelection = next;
		_ActiveLayerId = selected;
		_Settings?.Pick(selected);
	}

	/// <summary>An axis route begins to work again.</summary>
	/// <param name="index">Which one.</param>
	/// <param name="before">Which ones have worked until now.</param>
	/// <param name="after">Which ones work from now on.</param>
	/// <param name="now">The time.</param>
	private void ResumeAxis(int index, ImmutableArray<bool> before, ImmutableArray<bool> after, long now)
	{
		var modifier = _AxisRoutes[index].RuntimeModifier;
		var since = _AxisInactiveSince[index];
		if (modifier is ISharingRuntimeModifier { SharedState: var shared } sharing)
		{
			sharing.BeginFrame();
			for (var other = 0; other < _AxisRoutes.Length; other++)
			{
				if (other == index || !Shares(other, shared))
				{
					continue;
				}

				// It never stood still, or the other one has said it already.
				if (before[other] || other < index && after[other])
				{
					return;
				}

				since = Math.Max(since, _AxisInactiveSince[other]);
			}
		}

		Resume(modifier, since, now);
	}

	private bool Shares(int axisRoute, object state) =>
		_AxisRoutes[axisRoute].RuntimeModifier is ISharingRuntimeModifier other && ReferenceEquals(other.SharedState, state);

	private static void Resume(IRuntimeAxisModifier? modifier, long since, long now)
	{
		if (modifier is ISuspendableRuntimeModifier suspendable && since >= 0)
			suspendable.SkipInactiveTime(now - since);
	}

	[MethodImpl(MethodImplOptions.AggressiveOptimization)]
	private void StepMouseAxes()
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
			if (!_Frame.IsAxisAvailable(route.SourceSlot))
			{
				continue;
			}

			var value = _Frame.GetAxisValue(route.SourceSlot);
			if (route.RuntimeModifier is { } m)
			{
				value = m.Apply(value, _Frame);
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
	private void StepScrollAxes()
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
			if (!_Frame.IsAxisAvailable(route.SourceSlot))
			{
				continue;
			}

			var value = _Frame.GetAxisValue(route.SourceSlot);
			if (route.RuntimeModifier is { } m)
			{
				value = m.Apply(value, _Frame);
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

	private void StepAxisZones()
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
			if (route.Entry != ZoneEntry.Any)
			{
				NoteSide(route);
			}

			if (_ActiveSelection.Zones[i] && _Frame.IsAxisAvailable(route.SourceSlot))
			{
				var value = _Frame.GetAxisValue(route.SourceSlot);
				var inBand = value >= route.Min &&
				             (route.IncludeMax ? value <= route.Max : value < route.Max) &&
				             route.Side.Allows(route.Entry);
				// Inverted asserts outside the band; a missing device stays unasserted either way.
				inRange = route.Inverted ? !inBand : inBand;
			}

			var wasAsserting = route.Zone.IsAsserting;
			var asserting = _ActiveSelection.Zones[i] && AdvanceZoneActivation(
				inRange, route, now, ref earliestDeadline);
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
	private void ApplyButtons(DebugLogger? debugLines)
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
		var pressed = _ButtonsPressed;
		for (var i = 0; i < routes.Length; i++)
		{
			IButtonSource? assertingBinding = null;

			while (true)
			{
				var route = routes[i];
				if (route is { SourceSlot: >= 0, ButtonSource: { } buttonBinding } &&
				    _ActiveSelection.Buttons[route.RouteIndex] &&
				    pressed[route.SourceSlot])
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
		in IButtonSource? assertingBinding,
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

		if (debugLines is not null)
		{
			LogButtonRoute(assertingBinding, route, isPressed, debugLines);
		}

		_Sinks[route.OutputButtonStateIndex.Value].SetButtonState(isPressed);
	}

	// Out of line on purpose: built inline, the interpolated-string handler's stack frame is
	// paid by every button route each frame even with logging off (~30 % of a frame under AOT).
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static void LogButtonRoute(IButtonSource? assertingBinding, OutputButtonWithBindings route, bool isPressed, DebugLogger debugLines)
	{
		debugLines.WriteLine(
			$"{(assertingBinding is ButtonBinding bound
				? Utils.FormatInterpolation($"button {bound.DeviceId}:{bound.ButtonNumber} -> ")
				: assertingBinding is { } otherSource
				? Utils.FormatInterpolation($"button {otherSource.ToString()} -> ")
				: isPressed
					? Utils.FormatInterpolation($"macro -> ")
					: NumberFormattingDebugInterpolatedStringHandler.Empty())}" +
			$"output {route.Target.ToString()} = {(isPressed ? "down" : "up")}");
	}

	[MethodImpl(MethodImplOptions.AggressiveOptimization)]
	private void ApplyAxes(DebugLogger? debugLines)
	{
		var values = _AxisValues;
		var available = _AxisAvailable;
		for (var i = 0; i < _AxisRoutes.Length; i++)
		{
			if (!_ActiveSelection.Axes[i]) continue;
			var route = _AxisRoutes[i];
			var slot = route.SourceSlot.Index;
			if (!available[slot])
			{
				continue;
			}

			var output = AxisArithmetic.Route(values[slot], route.Scale, route.Offset);
			if (route.RuntimeModifier is { } m)
			{
				output = m.Apply(output, _Frame);
			}

			Write(route, output);
			if (debugLines is not null)
			{
				LogAxisRoute(route, output, debugLines);
			}
		}
	}

	private void LogAxisRoute(OutputAxisRoute route, double output, DebugLogger debugLines)
	{
		if (route.Source is not AxisBinding joystickAxis || _DeviceSlots[route.SourceDeviceIndex] is not { } sourceDevice
		    || !_CurrentStates[route.SourceDeviceIndex].HasValue || !sourceDevice.HasAxis(joystickAxis.Axis))
		{
			debugLines.WriteLine(
				$"axis {route.Source.ToString()}" +
				$" -> " +
				$"output{route.OutputDevice.DeviceId}" +
				$"/{route.OutputAxis}" +
				$" norm={_Frame.GetAxisValue(route.SourceSlot)}" +
				$" out={output}");
			return;
		}

		var sample = sourceDevice.ReadAxisDebugSample(
			_CurrentStates[route.SourceDeviceIndex].GetValueOrDefault(), joystickAxis);
		debugLines.WriteLine(
			$"axis {joystickAxis.DeviceId}" +
			$"/{joystickAxis.Axis}" +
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

	public void Dispose() => DisposeAllButExtensions().Dispose();

	public IDisposable DisposeAllButExtensions()
	{
		EndTest(isLast: true);
		_Tuning?.Dispose();
		IgnoreReporters();
		_Macros?.Dispose();
		DisposeCalls();
		DisposeDevices();
		_Mouse?.Dispose();
		_Keyboard?.Dispose();
		foreach (var slot in AllConditionSlots)
		{
			slot.Condition.Dispose();
		}

		_PauseWhen?.Dispose();
		_PauseUnless?.Dispose();
		_ConditionChanged?.Dispose();
		// What they show or press ends now, and not when somebody gets around to closing them.
		Exception? failed = null;
		try
		{
			_ExtensionOutputs?.ReleaseAll();
		}
		catch (Exception exception)
		{
			failed = exception;
		}

		if (_OwnsDevices)
		{
			foreach (var outputDevice in _OutputDevices)
			{
				outputDevice.Dispose();
			}
		}

		return new ExtensionParts(_OutsideSources, _ExtensionOutputs, _Connections, _OwnsDevices ? Companions : null, failed);
	}

	/// <summary>What is left of a runtime after <see cref="DisposeAllButExtensions"/>.</summary>
	private sealed class ExtensionParts(List<IOutsideRuntimeSource> sources, ExtensionOutputs? outputs, OpenConnections connections, RunningCompanions? companions, Exception? failed) : IDisposable
	{
		public void Dispose()
		{
			// The very last, whatever goes wrong before: what they do is undone by that.
			using var _ = companions;
			RuntimeBuilder.CloseAll(sources);
			using (connections)
			{
				outputs?.Dispose();
			}

			if (failed is not null)
			{
				ExceptionDispatchInfo.Throw(failed);
			}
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
