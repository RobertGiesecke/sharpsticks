namespace SharpSticks.LinuxInput;

/// Metadata for a detected evdev device that we recognized as a joystick / gamepad.
public readonly record struct LinuxInputDeviceInfo(
	int DeviceId,
	string EventPath,
	string ProductName,
	string InstanceName,
	Guid InstanceGuid,
	Guid ProductGuid,
	ImmutableArray<Axis> Axes,
	ImmutableArray<ushort> ButtonCodes)
{
	/// <summary>How many hat switches it has, counted from the first one without a gap.</summary>
	public int Hats { get; init; }

	/// <summary>See <see cref="LinuxDeviceIds.Former"/>.</summary>
	public Guid FormerInstanceGuid { get; init; }

	/// <summary>What its ids are made from.</summary>
	internal LinuxDeviceFacts Facts { get; init; }
}
