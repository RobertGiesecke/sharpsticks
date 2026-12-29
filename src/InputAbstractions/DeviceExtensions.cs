namespace SharpSticks.InputAbstractions;

public static class DeviceExtensions
{
	public static AxisBinding BindAxis<T>(this T device, Axis axis)
		where T : IJoystickDevice
	{
		return new(device.DeviceId, axis, AxisMode.Signed, false, 0.0);
	}

	public static ButtonBinding BindButton<T>(this T device, int sourceButton)
		where T : IJoystickDevice
	{
		return new(device.DeviceId, sourceButton);
	}

	/// <summary>One direction of a hat switch as a button.</summary>
	/// <param name="device">The joystick.</param>
	/// <param name="hatNumber">From 1.</param>
	/// <param name="direction">Up, right, down and left are also pressed on the diagonals beside them.</param>
	//TODO: typed hats on the generated device classes (Hats.Hat1.Up), like Buttons.
	public static HatBinding BindHat<T>(this T device, int hatNumber, HatDirection direction)
		where T : IJoystickDevice
	{
		return new(device.DeviceId, hatNumber, direction);
	}

	public static T ResolveDevice<T>(this IReadOnlyList<T> devices, string productName)
		where T : JoystickDevice
	{
		if (string.IsNullOrWhiteSpace(productName))
		{
			throw new InvalidOperationException("DeviceName is required.");
		}

		var exactMatches = devices
			.Where(device => string.Equals(device.Name, productName, StringComparison.OrdinalIgnoreCase))
			.ToArray();

		if (exactMatches.Length == 1)
		{
			return exactMatches[0];
		}

		if (exactMatches.Length > 1)
		{
			throw new InvalidOperationException(
				$"Multiple joystick devices match '{productName}'. Use a more specific device name.");
		}

		var partialMatches = devices
			.Where(device => device.Name.Contains(productName, StringComparison.OrdinalIgnoreCase))
			.ToArray();

		if (partialMatches.Length == 1)
		{
			return partialMatches[0];
		}

		if (partialMatches.Length > 1)
		{
			throw new InvalidOperationException(
				$"Multiple joystick devices partially match '{productName}'. Use the full product name from the 'list' command.");
		}

		throw new InvalidOperationException($"No joystick device matched '{productName}'.");
	}

	public static void CollectDevices<T>(
		this IReadOnlyList<T> devices,
		IEnumerable<int> deviceIds,
		IDictionary<int, T> selected)
		where T : IJoystickDevice
	{
		using var byId = devices.ToPooledDictionary(device => device.DeviceId);

		foreach (var deviceId in deviceIds.Distinct())
		{
			if (!byId.TryGetValue(deviceId, out var device))
			{
				throw new InvalidOperationException(
					$"Configured joystick {DeclaredInputDevices.Describe(deviceId)} is not connected.");
			}

			selected[deviceId] = device;
		}
	}
}