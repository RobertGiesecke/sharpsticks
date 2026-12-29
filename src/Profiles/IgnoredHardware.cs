using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>
/// Tells which connected devices a profile ignores, for whoever opens devices without knowing the profile: a process that
/// listens gets it as an argument. It pairs them as <see cref="DeviceMatch"/> does.
/// </summary>
public sealed record IgnoredHardware
{
	/// <summary>The devices that the profile uses. One of the same product as an ignored one may be meant by them.</summary>
	public ImmutableArray<InputDeviceIdentity> Used { get; init; } = [];

	public ImmutableArray<InputDeviceIdentity> Ignored { get; init; } = [];

	/// <returns>Null if the profile ignores nothing that can be recognized.</returns>
	public static IgnoredHardware? Of(LoadedProfile profile, string? platform)
	{
		var ignored = Identities(profile.Ignored);
		return ignored.IsEmpty ? null : new() { Used = Identities(profile.Devices), Ignored = ignored };

		ImmutableArray<InputDeviceIdentity> Identities(ImmutableSortedDictionary<string, DeviceDto> devices) =>
			[..devices.Values.Select(device => DeviceMatching.FindIdentity(device, platform)).OfType<InputDeviceIdentity>()];
	}

	/// <summary>The devices that aren't ignored.</summary>
	public ImmutableArray<T> Without<T>(ImmutableArray<T> connected, Func<T, InputDeviceIdentity> identityOf)
	{
		DeclaredInputDevice[] declared = [..Used.Concat(Ignored).Select(static (identity, index) => new DeclaredInputDevice { DeviceId = index, Identity = identity })];
		InputDeviceIdentity[] found = [..connected.Select(identityOf)];

		// The used ones first, so that an ignored device of the same product never takes what a start would give to one of them.
		var ids = new int[found.Length];
		DeclaredInputDevices.AssignDeviceIds(declared.AsSpan(0, Used.Length), found, ids);
		int[] free = [..Enumerable.Range(0, found.Length).Where(index => ids[index] >= Used.Length)];
		var freeIds = new int[free.Length];
		DeclaredInputDevices.AssignDeviceIds(declared.AsSpan(Used.Length), [..free.Select(index => found[index])], freeIds);
		var left = free.Where((_, index) => freeIds[index] >= Used.Length && freeIds[index] < declared.Length).ToHashSet();
		return [..connected.Where((_, index) => !left.Contains(index))];
	}

	public string ToJson() => JsonSerializer.Serialize(this, DeviceListJsonContext.Default.IgnoredHardware);

	/// <exception cref="JsonException">The text is something else.</exception>
	public static IgnoredHardware? Parse(string json) => JsonSerializer.Deserialize(json, DeviceListJsonContext.Default.IgnoredHardware);
}
