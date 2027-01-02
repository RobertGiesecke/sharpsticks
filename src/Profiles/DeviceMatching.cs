namespace SharpSticks.Profiles;

/// <summary>Turns the aliases of a profile into declarations that the platform matches with connected devices.</summary>
public static class DeviceMatching
{
	public const string Windows = "windows";
	public const string Linux = "linux";

	/// <summary>Null where no device can be opened, such as in the browser.</summary>
	public static string? CurrentPlatform { get; } =
		OperatingSystem.IsWindows() ? Windows : OperatingSystem.IsLinux() ? Linux : null;

	/// <summary>
	/// A device id for each device that is assigned to hardware. The others get none: a free id
	/// would be given to any connected device, and the route would react to the wrong one.
	/// </summary>
	public static ImmutableSortedDictionary<string, int> AssignIds(
		IReadOnlyDictionary<string, DeviceDto> devices,
		string? platform) =>
		devices
			.Where(device => FindIdentity(device.Value, platform) is not null)
			.Select(static (device, index) => KeyValuePair.Create(device.Key, index))
			.ToImmutableSortedDictionary();

	/// <summary>
	/// What the enumeration needs to give each device its id. Without an entry for
	/// <paramref name="platform"/>, the product of another system is used: both encode vendor and
	/// product the same way. The instance is left out then, because it means something else there. An entry with only a name
	/// finds the connected device that is called so, if there is exactly one.
	/// </summary>
	public static ImmutableArray<DeclaredInputDevice> Declare(
		IReadOnlyDictionary<string, DeviceDto> devices,
		IReadOnlyDictionary<string, int> deviceIds,
		string? platform) =>
	[
		..from entry in deviceIds
		let identity = FindIdentity(devices[entry.Key], platform)
		where identity is not null
		select new DeclaredInputDevice { DeviceId = entry.Value, Identity = identity.Value },
	];

	internal static InputDeviceIdentity? FindIdentity(DeviceDto device, string? platform)
	{
		if (device.Identities is not { } identities)
		{
			return null;
		}

		if (platform is not null && identities.TryGetValue(platform, out var own))
		{
			return new()
			{
				ProductName = own.ProductName,
				ProductGuid = own.ProductGuid ?? Guid.Empty,
				InstanceGuid = own.InstanceGuid ?? Guid.Empty,
			};
		}

		return identities.Values.FirstOrDefault(static other => other.ProductGuid is not null) is { } other
			? new() { ProductName = other.ProductName, ProductGuid = other.ProductGuid!.Value }
			: null;
	}
}
