namespace SharpSticks.InputAbstractions;

/// Design-time / pre-acquire snapshot of an input device. Factories surface these via
/// <see cref="IJoystickDeviceFactory.EnumerateAvailableInputs"/> without claiming the
/// device, so source generators and tooling can read capabilities cheaply.
public readonly record struct AvailableInputDevice(
	int DeviceId,
	string ProductName,
	Guid ProductGuid,
	ImmutableArray<Axis> Axes,
	uint ButtonCount)
{
	/// Per-instance identity (see <see cref="JoystickDevice.InstanceGuid"/>);
	/// <see cref="Guid.Empty"/> when the backend has none.
	public Guid InstanceGuid { get; init; }

	/// <inheritdoc cref="InputDeviceIdentity.FormerInstanceGuid"/>
	public Guid FormerInstanceGuid { get; init; }

	/// How many hat switches it has, at most <see cref="HatStates.MaxHats"/>.
	public uint HatCount { get; init; }

	/// What its axes are called, where the backend knows more than their places: "Left trigger". Null for none.
	public ImmutableDictionary<Axis, string>? AxisNames { get; init; }

	/// The system's name for this very device, if it has one beside the product's name.
	public string? InstanceName { get; init; }

	/// The device interface on Windows, such as <c>\\?\hid#vid_3344&amp;pid_80cb#…</c>. Null elsewhere.
	public string? Path { get; init; }

	/// The event file on Linux, such as <c>/dev/input/event7</c>. Null elsewhere.
	public string? EventPath { get; init; }
}
