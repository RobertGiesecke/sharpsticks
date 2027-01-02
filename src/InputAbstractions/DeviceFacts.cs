namespace SharpSticks.InputAbstractions;

/// <summary>What is known about one input device, for an <see cref="IProfileImporter"/> and an <see cref="IProfileCompanion"/>.</summary>
/// <remarks>Only data, and nothing of it opens the device.</remarks>
public sealed record DeviceFacts
{
	/// <summary>What the device calls itself.</summary>
	public required string ProductName { get; init; }

	/// <summary>What the user calls it, such as "Left stick". Null if the user has given it no name.</summary>
	public string? Name { get; init; }

	/// <summary>The USB number of the maker. Null if nobody knows.</summary>
	public int? Vendor { get; init; }

	/// <summary>The USB number of the product. Null if nobody knows.</summary>
	public int? Product { get; init; }

	/// <inheritdoc cref="JoystickDevice.ProductGuid"/>
	public Guid? ProductGuid { get; init; }

	/// <summary>
	/// This very device, also among several of its kind. On Windows it is the <c>guidInstance</c> of DirectInput, which other programs store
	/// too. Null if the system has none.
	/// </summary>
	public Guid? InstanceGuid { get; init; }

	public ImmutableArray<Axis> Axes { get; init; } = [];
	public int? ButtonCount { get; init; }
	public int? HatCount { get; init; }

	/// <summary>Whether it is connected now. If not, it has no <see cref="Path"/> and no <see cref="InstancePath"/>.</summary>
	public bool IsConnected { get; init; }

	/// <summary>
	/// The path by which the system opens it: the device interface on Windows, such as <c>\\?\hid#vid_3344&amp;pid_80cb#…</c>, or the event
	/// file on Linux. It can be another one each time the device is plugged in.
	/// </summary>
	public string? Path { get; init; }

	/// <summary>
	/// What the device manager of Windows calls this device, such as <c>HID\VID_3344&amp;PID_80CB\7&amp;1A2B3C4D&amp;0&amp;0000</c>. Null
	/// elsewhere.
	/// </summary>
	public string? InstancePath { get; init; }
}
