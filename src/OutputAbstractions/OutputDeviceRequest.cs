namespace SharpSticks.OutputAbstractions;

/// One device the runtime wants the output factory to create or acquire. Bundled into a
/// batch passed to <see cref="IOutputDeviceFactory.EnumerateConnectedOutputDevices"/> so the factory can match each
/// created output to its input counterpart in a single pass without rebuilding state per
/// device.
public readonly record struct OutputDeviceRequest(
	uint DeviceId,
	IReadOnlyCollection<OutputButtonBinding> OutputButtons,
	IReadOnlyCollection<AxisRoute> AxisRoutes,
	IReadOnlyCollection<int> MacroButtonNumbers)
{
	/// Number of buttons to materialize: the max of the declared [OutputDevice] count and the
	/// highest routed button. 0 (the default) means nothing was declared — the factory then
	/// falls back to creating exactly the routed buttons.
	public uint ButtonCount { get; init; }

	/// Number of hats to materialize: the max of the declared count and the highest routed hat.
	public uint HatCount { get; init; }

	/// The highest hat that a route or a macro pushes, or 0. The device must have it, while a hat that is only declared may be missing.
	public uint HighestUsedHat { get; init; }

	/// The device is taken over from somebody who has just given it up: open it as it is, and reset nothing on
	/// it. Backends whose devices start empty anyway ignore this.
	public bool KeepValues { get; init; }

	/// Axes that steps of macros move, whether a route drives them too or not. They are created like those of the routes.
	public ImmutableArray<Axis> MacroAxes { get => field.IsDefault ? [] : field; init; }

	/// Declared axis set from [OutputDevice], so axes the device advertises but no route drives
	/// are still created. Default (empty) when nothing is declared.
	public ImmutableArray<Axis> DeclaredAxes { get; init; }
}
