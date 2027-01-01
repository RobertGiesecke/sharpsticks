namespace SharpSticks.InputAbstractions;

public interface IJoystickDeviceFactory
{
	PooledList<JoystickDevice> EnumerateConnectedInputDevices();

	/// Non-claiming metadata snapshot of every input device the platform knows about.
	/// Used at design time (e.g. by the source generator) where opening + acquiring
	/// every device would be wasteful and may have side effects. Default impl returns
	/// empty for backends that don't support pre-acquire discovery.
	ImmutableArray<AvailableInputDevice> EnumerateAvailableInputs() => ImmutableArray<AvailableInputDevice>.Empty;

	/// The platform's system mouse, keyboard and process watcher, or null when the
	/// backend has none. Profiles that use mouse, keyboard or process sources fail
	/// at build without one.
	IHostInputFactory? HostInput => null;

	/// Starts to watch for devices that are plugged in or pulled out, or returns null when the
	/// backend can't tell. The caller disposes it.
	IDeviceWatcher? WatchDevices() => null;

	/// The paths of everything that belongs to the same device as <paramref name="path"/> and has this interface class, or
	/// nothing when the backend can't tell. It only reads what the system has stored, and asks no device.
	ImmutableArray<string> FindParts(string path, Guid interfaceClass) => [];
}

public interface IJoystickDeviceFactory<T> : IJoystickDeviceFactory
	where T : JoystickDevice
{
	new PooledList<T> EnumerateConnectedInputDevices();

	/// Opens only the connected devices that <paramref name="isWanted"/> accepts, for a device that came back
	/// while others are in use. A backend that can't open one device alone opens all and closes the others.
	PooledList<T> OpenInputDevices(Func<InputDeviceIdentity, bool> isWanted)
	{
		var devices = EnumerateConnectedInputDevices();
		for (var index = devices.Count - 1; index >= 0; index--)
		{
			var device = devices[index];
			if (!isWanted(new() { ProductName = device.Name, ProductGuid = device.ProductGuid, InstanceGuid = device.InstanceGuid }))
			{
				devices.RemoveAt(index);
				device.Dispose();
			}
		}

		return devices;
	}

	PooledList<JoystickDevice> IJoystickDeviceFactory.EnumerateConnectedInputDevices()
	{
		using var list = EnumerateConnectedInputDevices();
		var result = new PooledList<JoystickDevice>(list.Count);
		try
		{
			foreach (var device in list)
			{
				result.Add(device);
			}

			return result;
		}
		catch
		{
			result.Dispose();
			throw;
		}
	}
}