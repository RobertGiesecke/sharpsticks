namespace SharpSticks.InputAbstractions;

/// <summary>What is known about the input devices that are connected now, for code that talks to one of them in its own way.</summary>
public static class ConnectedInputDevices
{
	/// <summary>Who lists them. Every program that runs a profile or a script sets it. Without one, nothing counts as connected.</summary>
	public static IJoystickDeviceFactory? Source { get; set; }

	/// <summary>
	/// The path by which the system opens this very device, also among several of its kind, or null while it isn't connected. It can be
	/// another one each time the device is plugged in. Asks the system about all devices, so don't call it while a frame waits for it.
	/// </summary>
	public static string? FindPath(InputDeviceIdentity device) =>
		Source?.EnumerateAvailableInputs() is { IsDefaultOrEmpty: false } connected ? FindPath(device, DeclaredInputDevices.All, connected) : null;

	/// <summary>Like <see cref="FindPath(InputDeviceIdentity)"/>, among the given devices.</summary>
	/// <param name="device">The device.</param>
	/// <param name="declared">All devices of the profile. A connected one that belongs to another of them is never the answer.</param>
	/// <param name="connected">The devices that are connected.</param>
	public static string? FindPath(InputDeviceIdentity device, ImmutableArray<DeclaredInputDevice> declared, ImmutableArray<AvailableInputDevice> connected)
	{
		var own = declared.FirstOrDefault(other => other.Identity == device, new() { DeviceId = declared.Select(static other => other.DeviceId).DefaultIfEmpty(-1).Max() + 1, Identity = device });
		var deviceIds = new int[connected.Length];
		DeclaredInputDevices.AssignDeviceIds(
			declared.Contains(own) ? declared.AsSpan() : [..declared, own],
			[
				..connected.Select(static other => new InputDeviceIdentity
				{
					ProductName = other.ProductName, ProductGuid = other.ProductGuid, InstanceGuid = other.InstanceGuid, FormerInstanceGuid = other.FormerInstanceGuid,
				}),
			],
			deviceIds);
		return deviceIds.IndexOf(own.DeviceId) is >= 0 and var index ? connected[index].Path ?? connected[index].EventPath : null;
	}
}
