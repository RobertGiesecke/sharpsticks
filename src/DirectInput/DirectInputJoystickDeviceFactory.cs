namespace SharpSticks.DirectInput;

public sealed class DirectInputJoystickDeviceFactory : IJoystickDeviceFactory<DirectInputJoystickDevice>
{
	public static readonly DirectInputJoystickDeviceFactory Instance = new();

	public IHostInputFactory HostInput => DirectInputHostInput.Instance;

	public PooledList<DirectInputJoystickDevice> EnumerateConnectedInputDevices() => OpenInputDevices(static _ => true);

	public PooledList<DirectInputJoystickDevice> OpenInputDevices(Func<InputDeviceIdentity, bool> isWanted)
	{
		var directInput = DirectInputDeviceEnumerator.GetOrCreateContext();
		var deviceInfos = DirectInputDeviceEnumerator.EnumerateConnectedDeviceInfos(directInput);

		var devices = new PooledList<DirectInputJoystickDevice>(deviceInfos.Length);
		try
		{
			foreach (var deviceInfo in deviceInfos)
			{
				if (!isWanted(new() { ProductName = deviceInfo.ProductName, ProductGuid = deviceInfo.ProductGuid, InstanceGuid = deviceInfo.InstanceGuid }))
				{
					continue;
				}

				var device = DirectInputJoystickDevice.OpenDevice(directInput, deviceInfo);
				if (device is not null)
				{
					devices.Add(device);
				}
			}

			return devices;
		}
		catch
		{
			DirectInputJoystickDevice.DisposeAll(devices);
			devices.Dispose();
			throw;
		}
	}

	public IDeviceWatcher? WatchDevices() => WindowsDeviceWatcher.TryStart();

	public ImmutableArray<string> FindParts(string path, Guid interfaceClass) => WindowsDeviceParts.Find(path, interfaceClass);

	public ImmutableArray<AvailableInputDevice> EnumerateAvailableInputs()
	{
		try
		{
			var directInput = DirectInputDeviceEnumerator.GetOrCreateContext();
			var deviceInfos = DirectInputDeviceEnumerator.EnumerateConnectedDeviceInfos(directInput);
			var builder = ImmutableArray.CreateBuilder<AvailableInputDevice>(deviceInfos.Length);
			foreach (var info in deviceInfos)
			{
				DirectInputCapabilityReader.TryGetCapabilities(
					directInput, info.InstanceGuid, out var axes, out var buttonCount, out var hatCount, out var path);
				var hasTriggers = XboxTriggers.IsXbox(path) && DirectInputJoystickDevice.HasPlaceForTriggers(axes);
				if (hasTriggers)
				{
					axes = [..axes, XboxTriggers.Left, XboxTriggers.Right];
				}

				builder.Add(new(info.DeviceId, info.ProductName, info.ProductGuid, axes, buttonCount)
				{
					InstanceGuid = info.InstanceGuid,
					HatCount = hatCount,
					InstanceName = info.InstanceName,
					Path = path,
					AxisNames = hasTriggers ? XboxTriggers.Names : null,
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