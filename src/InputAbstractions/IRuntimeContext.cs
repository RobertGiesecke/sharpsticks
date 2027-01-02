using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.InputAbstractions;

public interface IRuntimeContext
{
	public FrozenDictionary<int, int> DeviceIndexesById { get; }

	public OutputButtonStateIndex? TryGetOutputStateIndex(OutputButtonBinding binding);

	/// <summary>
	/// The same for a target of any kind. Null for one that no route uses and that no macro action has reported in
	/// <see cref="IMacroAction.FillTargets"/>.
	/// </summary>
	public OutputButtonStateIndex? TryGetTargetStateIndex(ButtonTarget target) =>
		target is OutputButtonBinding binding ? TryGetOutputStateIndex(binding) : null;

	/// <summary>
	/// Registers an axis input that a route or modifier reads each frame and returns its
	/// slot in <see cref="InputFrame"/>. Equal sources share one slot, so each is evaluated
	/// once per frame however many consumers read it. Only valid while the runtime is being
	/// built (i.e. from <c>CreateModifierRuntimeContext</c>).
	/// </summary>
	public AxisSourceSlot RegisterAxisSource(IAxisSource source);

	/// <inheritdoc cref="RegisterAxisSource"/>
	public ValueSourceSlot RegisterValueSource(IComputedValueSource source);

	/// <inheritdoc cref="RegisterAxisSource"/>
	public ButtonSourceSlot RegisterButtonSource(IButtonSource source);

	/// <summary>
	/// The runtime's clock — modifiers that integrate over wall-clock time
	/// (rather than per frame) read it to compute elapsed seconds between
	/// frames. Tests inject a fake to advance virtual time deterministically.
	/// </summary>
	public ITimeSource TimeSource { get; }

	/// <summary>
	/// OS keyboard/mouse event sink that key/mouse macro actions drive, or
	/// <c>null</c> when the profile doesn't synthesize input. Resolved once at
	/// build time by the action; building a key/mouse macro against a runtime
	/// with no synthesizer is a configuration error.
	/// </summary>
	public IInputSynthesizer? InputSynthesizer { get; }

	/// <summary>
	/// Where a curve with an id registers a modifier whose numbers can change while the runtime runs. Null
	/// unless the runtime was built for live tuning: a curve then builds the fastest modifier for its numbers.
	/// </summary>
	public CurveTuning? LiveTuning => null;

	/// <summary>
	/// Where a modifier asks for the next frame while it is still on its way to a steady output. Only read while the
	/// runtime is being built, and only by a modifier that will use it. Null if nothing here makes frames by itself.
	/// </summary>
	public FrameRequest? FrameRequest => null;

	/// <summary>
	/// For a computed source whose data comes from outside: wakes the frame loop when something has changed. Null if it must
	/// not open anything, as in a preview, and then it has no data. Only read in <c>CreateRuntimeSource</c>, and only by a
	/// source whose runtime object is an <see cref="IOutsideRuntimeSource"/>, because nothing else is closed at the end.
	/// </summary>
	public OutsideSignal? OutsideSignal => null;

	/// <summary>
	/// The client of a connection, which everything with equal settings shares. Null where <see cref="OutsideSignal"/> is null. Only called in
	/// <c>CreateRuntimeSource</c>. The runtime gives it back after it has disposed the sources, so don't dispose it.
	/// </summary>
	public TClient? Open<TClient>(Connection<TClient> connection) where TClient : class, IDisposable => null;

	/// <summary>
	/// The shared settings that count here, such as <see cref="TapTimes"/>: those of the active mode, the profile or this PC. Only while the runtime is
	/// built. In a frame, read <see cref="FollowedSettings{T}.Current"/> of what it gives.
	/// </summary>
	/// <param name="chosen">Named ones that were chosen here, and count before all others. Null: none.</param>
	public FollowedSettings<T> Follow<T>(T? chosen = null) where T : SharedSettings<T>, new() => new(chosen ?? new());

	/// <summary>
	/// Moves an output axis for a step of a macro. Only while the runtime is built. Null for one that no step has reported in
	/// <see cref="IMacroAction.FillAxes"/>, and where no axes are moved.
	/// </summary>
	public IOutputAxisMover? TryGetAxisMover(OutputAxisBinding axis) => null;

	/// <summary>
	/// Makes a call ready that the host does on another thread. Only while the runtime is built, which disposes it at its end. Null where
	/// nothing may happen, as in a preview.
	/// </summary>
	public IPreparedCall? Prepare(MacroCall call) => null;

	/// <summary>Resolve a layer reference once while a macro is prepared.</summary>
	public int ResolveLayer(LayerReference layer);

	/// <summary>Set the persistent selected layer.</summary>
	public void ActivateLayer(int layerId);

	/// <summary>Return to the main layer if the specified layer is persistently selected.</summary>
	public void DeactivateLayer(int layerId);

	/// <summary>Advance the persistent selection through prepared layer IDs.</summary>
	public void CycleLayers(ReadOnlySpan<int> layerIds);

	/// <summary>Select the layer that was selected before the current one. Nothing happens if there was none.</summary>
	public void BackToPreviousLayer()
	{
	}
}

public interface IRuntimeContext<TInputDevice> : IRuntimeContext
	where TInputDevice : JoystickDevice
{
	public FrozenDictionary<int, TInputDevice> DevicesById { get; }
	public ImmutableArray<TInputDevice> Devices { get; }
}