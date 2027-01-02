namespace SharpSticks.OutputAbstractions;

/// Design-time / pre-acquire snapshot of an output slot. Factories surface these via
/// <see cref="IOutputDeviceFactory.EnumerateAvailableOutputs"/> without claiming the
/// slot. <paramref name="InputProductGuid"/> identifies the product GUID of the
/// input-side shadow each output device surfaces as (vJoy PIDVID on Windows; the
/// per-uinput VID/PID encoding on Linux), or <see cref="Guid.Empty"/> when none.
/// <paramref name="ProductName"/> is the device's real name (matching the input-side
/// shadow's name), or empty when the backend can't name it ahead of materialization.
public readonly record struct AvailableOutputDevice(
	uint DeviceId,
	ImmutableArray<Axis> Axes,
	uint ButtonCount,
	Guid InputProductGuid,
	string ProductName)
{
	/// How many hats it has that can be pushed in all eight directions.
	public uint HatCount { get; init; }

	/// How many hats it has with four directions only. They can't be used.
	public uint FourWayHatCount { get; init; }
}
