namespace SharpSticks.LinuxInput;

public sealed class LinuxInputJoystickDeviceFactory : IJoystickDeviceFactory<LinuxInputJoystickDevice>
{
	public static readonly LinuxInputJoystickDeviceFactory Instance = new();

	public IHostInputFactory HostInput => LinuxHostInput.Instance;

	public PooledList<LinuxInputJoystickDevice> EnumerateConnectedInputDevices() => OpenInputDevices(static _ => true);

	public PooledList<LinuxInputJoystickDevice> OpenInputDevices(Func<InputDeviceIdentity, bool> isWanted)
	{
		var infos = LinuxInputDeviceEnumerator.EnumerateConnectedDeviceInfos();
		var devices = new PooledList<LinuxInputJoystickDevice>(infos.Length);
		try
		{
			foreach (var info in infos)
			{
				if (!isWanted(new() { ProductName = info.ProductName, ProductGuid = info.ProductGuid, InstanceGuid = info.InstanceGuid, FormerInstanceGuid = info.FormerInstanceGuid }))
				{
					continue;
				}

				var device = LinuxInputJoystickDevice.OpenDevice(info);
				if (device is not null)
				{
					devices.Add(device);
				}
			}

			return devices;
		}
		catch
		{
			LinuxInputJoystickDevice.DisposeAll(devices);
			devices.Dispose();
			throw;
		}
	}

	public IDeviceWatcher? WatchDevices() => LinuxDeviceWatcher.TryStart();

	public ImmutableArray<AvailableInputDevice> EnumerateAvailableInputs()
	{
		try
		{
			var infos = LinuxInputDeviceEnumerator.EnumerateConnectedDeviceInfos();
			var builder = ImmutableArray.CreateBuilder<AvailableInputDevice>(infos.Length);
			foreach (var info in infos)
			{
				builder.Add(new(
					info.DeviceId,
					info.ProductName,
					info.ProductGuid,
					info.Axes,
					(uint)info.ButtonCodes.Length)
				{
					InstanceGuid = info.InstanceGuid,
					FormerInstanceGuid = info.FormerInstanceGuid,
					HatCount = (uint)info.Hats,
					InstanceName = info.InstanceName,
					EventPath = info.EventPath,
				});
			}

			return builder.ToImmutable();
		}
		catch (Exception ex) when (IsExpectedEnumerationFailure(ex))
		{
			return ImmutableArray<AvailableInputDevice>.Empty;
		}
	}

	private static bool IsExpectedEnumerationFailure(Exception exception) =>
		exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
			or FileNotFoundException or FileLoadException or InvalidOperationException;
}