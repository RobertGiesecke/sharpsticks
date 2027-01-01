namespace SharpSticks.InputAbstractions;

/// <summary>What is known about the input devices that are connected now, for code that talks to one of them in its own way.</summary>
public static class ConnectedInputDevices
{
	/// <summary>The interface class of everything that talks HID, on Windows.</summary>
	public static readonly Guid HidInterface = new(0x4D1E55B2, 0xF16F, 0x11CF, 0x88, 0xCB, 0x00, 0x11, 0x11, 0x00, 0x00, 0x30);

	private static readonly Lock _Gate = new();
	private static KnownInputDevices? _Devices;
	private static Action? _Changed;

	/// <summary>Who lists them. Every program that runs a profile or a script sets it. Without one, nothing counts as connected.</summary>
	public static IJoystickDeviceFactory? Source
	{
		get => _Devices?.Source;
		set
		{
			KnownInputDevices? before;
			lock (_Gate)
			{
				before = _Devices;
				if (ReferenceEquals(before?.Source, value))
				{
					return;
				}

				_Devices = value is null ? null : new(value, static () => _Changed?.Invoke());
				if (_Changed is not null)
				{
					_Devices?.Watch();
				}
			}

			before?.Dispose();
		}
	}

	/// <summary>
	/// A device may have been plugged in or pulled out. Comes several times for one plug, and also for mice and keyboards, so look with
	/// <see cref="FindPath(InputDeviceIdentity)"/> afterwards. That can still find nothing for a moment: look again a little later. Comes on
	/// a thread that must not wait, and never where the system can't tell, so somebody who needs the device also has to look now and then.
	/// </summary>
	public static event Action? Changed
	{
		add
		{
			lock (_Gate)
			{
				_Changed += value;
				_Devices?.Watch();
			}
		}
		remove
		{
			lock (_Gate)
			{
				_Changed -= value;
			}
		}
	}

	/// <summary>
	/// The path by which the system opens this very device, also among several of its kind, or null while it isn't connected. It can be
	/// another one each time the device is plugged in. The first time after a change it asks the system about all devices, so don't call it
	/// while a frame waits for it.
	/// </summary>
	public static string? FindPath(InputDeviceIdentity device) =>
		_Devices?.Connected() is { IsDefaultOrEmpty: false } connected ? FindPath(device, DeclaredInputDevices.All, connected) : null;

	/// <summary>
	/// The paths of all parts of this very device that have an interface class. What takes messages is often not the joystick itself, and
	/// sometimes not even HID: then the driver of the maker has a class of its own. Empty while the device isn't connected, and on systems
	/// other than Windows. Nothing is asked of the device.
	/// </summary>
	/// <param name="device">The device.</param>
	/// <param name="interfaceClass">Such as <see cref="HidInterface"/>.</param>
	public static ImmutableArray<string> FindParts(InputDeviceIdentity device, Guid interfaceClass) =>
		FindPath(device) is { } path && Source is { } source ? source.FindParts(path, interfaceClass) : [];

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
