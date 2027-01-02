namespace SharpSticks.Profiles;

/// <summary>
/// Something that was imported and works differently here than in the other program, for the user to know. The profile has all of it, so it is
/// no <see cref="NotImported"/> and no problem. An importer names at most one place: the most exact one that the user would look at.
/// </summary>
/// <example>
/// <code>
/// new OriginDifferenceDto { Text = "Hat 1: a diagonal presses both directions beside it. In Joystick Gremlin it presses none.", Route = "hat1" }
/// </code>
/// </example>
public sealed record OriginDifferenceDto
{
	/// <summary>What it does here, and what it does there, as sentences for the user.</summary>
	public required string Text { get; init; }

	/// <summary>The id of the route that it is about.</summary>
	public string? Route { get; init; }

	/// <summary>The id of the mode that it is about.</summary>
	public string? Layer { get; init; }

	/// <summary>The id of the output device that it is about, which is its key under <c>outputs</c>.</summary>
	public string? Output { get; init; }

	/// <summary>The id of the input device that it is about, which is its key under <c>devices</c>.</summary>
	public string? Device { get; init; }
}

/// <summary>Keeps the places of <see cref="OriginDto.Differences"/> right when ids change.</summary>
public static class OriginDifferences
{
	/// <summary>Those that say something, in the order of the importer.</summary>
	public static ImmutableArray<OriginDifferenceDto> In(ProfileDocument document) =>
		document.Origin?.Differences.OrEmpty().RemoveAll(static difference => string.IsNullOrWhiteSpace(difference.Text)) ?? [];

	/// <summary>A note about a deleted mode is one about the whole profile from then on.</summary>
	public static ProfileDocument WithoutMode(ProfileDocument document, string id) =>
		Change(document, difference => ProfileIds.Comparer.Equals(difference.Layer, id) ? difference with { Layer = null } : difference);

	/// <param name="renamed">The ids of input devices, old to new.</param>
	internal static ProfileDocument WithDevices(ProfileDocument document, IReadOnlyDictionary<string, string> renamed) =>
		Change(document, difference => difference.Device is { } device && renamed.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, device)) is { Key: not null } entry
			? difference with { Device = entry.Value }
			: difference);

	private static ProfileDocument Change(ProfileDocument document, Func<OriginDifferenceDto, OriginDifferenceDto> change) =>
		document.Origin is { Differences: { IsDefaultOrEmpty: false } differences } origin
			? document with { Origin = origin with { Differences = [..differences.Select(change)] } }
			: document;
}
