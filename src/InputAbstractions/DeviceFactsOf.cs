namespace SharpSticks.InputAbstractions;

/// <summary>Makes <see cref="DeviceFacts"/>.</summary>
internal static class DeviceFactsOf
{
	/// <param name="device">A connected device.</param>
	/// <param name="name">What the user calls it.</param>
	public static DeviceFacts Connected(AvailableInputDevice device, string? name = null)
	{
		var isUsb = ProductGuidEncoder.TryDecode(device.ProductGuid, out var vendor, out var product);
		return new()
		{
			ProductName = device.ProductName,
			Name = name,
			Vendor = isUsb ? vendor : null,
			Product = isUsb ? product : null,
			ProductGuid = device.ProductGuid == Guid.Empty ? null : device.ProductGuid,
			InstanceGuid = device.InstanceGuid == Guid.Empty ? null : device.InstanceGuid,
			Axes = device.Axes.IsDefault ? [] : device.Axes,
			ButtonCount = (int)device.ButtonCount,
			HatCount = (int)device.HatCount,
			IsConnected = true,
			Path = device.Path ?? device.EventPath,
			InstancePath = InstancePathOf(device.Path),
		};
	}

	/// <param name="identity">What is known of a device that isn't connected.</param>
	/// <param name="name">What the user calls it.</param>
	public static DeviceFacts Missing(in InputDeviceIdentity identity, string? name = null)
	{
		var isUsb = ProductGuidEncoder.TryDecode(identity.ProductGuid, out var vendor, out var product);
		return new()
		{
			ProductName = identity.ProductName,
			Name = name,
			Vendor = isUsb ? vendor : null,
			Product = isUsb ? product : null,
			ProductGuid = identity.ProductGuid == Guid.Empty ? null : identity.ProductGuid,
			InstanceGuid = identity.InstanceGuid == Guid.Empty ? null : identity.InstanceGuid,
		};
	}

	/// <summary>
	/// The name of a device from the path of its interface, which is made of it: <c>\\?\hid#vid_3344&amp;pid_80cb#7&amp;1a2b#{…}</c> is
	/// <c>HID\VID_3344&amp;PID_80CB\7&amp;1A2B</c>.
	/// </summary>
	/// <returns>Null for anything else.</returns>
	public static string? InstancePathOf(string? path)
	{
		const string Prefix = @"\\?\";
		if (path is null || !path.StartsWith(Prefix, StringComparison.Ordinal) || path.LastIndexOf("#{", StringComparison.Ordinal) is not (> 4 and var end))
		{
			return null;
		}

		return path[Prefix.Length..end].Replace('#', '\\').ToUpperInvariant();
	}

	/// <summary>Whether two lists are about the same devices, whatever the user calls them.</summary>
	public static bool AreSame(ImmutableArray<DeviceFacts> some, ImmutableArray<DeviceFacts> others) =>
		some.Length == others.Length && some.AsSpan().SequenceEqual(others.AsSpan(), Comparer.Instance);

	private sealed class Comparer : IEqualityComparer<DeviceFacts>
	{
		public static Comparer Instance { get; } = new();

		public bool Equals(DeviceFacts? one, DeviceFacts? other) =>
			one is not null && other is not null && Plain(one) == Plain(other) && one.Axes.AsSpan().SequenceEqual(other.Axes.AsSpan());

		public int GetHashCode(DeviceFacts facts) => Plain(facts).GetHashCode();

		// A list is only equal to itself.
		private static DeviceFacts Plain(DeviceFacts facts) => facts with { Axes = [], Name = null };
	}
}
