using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// Settings that are set once and count at many places, such as how long a tap may be. Each value counts on its own: first what is set at
/// the place itself, then the named settings that are chosen there, then those of the mode and of what it is based on, then those of the
/// profile, and then what the PC has for all profiles. A profile with one has <see cref="ProfileDocument.GapsFormatVersion"/>.
/// </summary>
public abstract record SharedSettingsDto
{
	/// <summary>One of <see cref="SharedSettingTypes"/>, or the name from <see cref="DeriveConfigAttribute"/>.</summary>
	public required string Type { get; init; }

	/// <inheritdoc cref="CustomModifierDto.Package"/>
	public string? Package { get; init; }

	/// <summary>Only what is set. All others follow.</summary>
	public JsonObject? Values { get; init; }

	/// <summary>Whether they are for the same thing.</summary>
	public bool IsFor(string type, string? package) => Type == type && ProfileIds.Comparer.Equals(Package ?? string.Empty, package ?? string.Empty);

	// JSON objects would only be equal to themselves.
	public virtual bool Equals(SharedSettingsDto? other) => ReferenceEquals(this, other)
		|| other is not null && EqualityContract == other.EqualityContract && Type == other.Type && Package == other.Package && JsonNode.DeepEquals(Values, other.Values);

	public override int GetHashCode() => HashCode.Combine(Type, Values?.Count ?? 0);
}

/// <summary>What the profile (<see cref="ProfileDocument.Defaults"/>) or a mode (<see cref="LayerDto.Defaults"/>) says for one type.</summary>
public sealed record DefaultSettingsDto : SharedSettingsDto
{
	/// <summary>The id of named settings of the same type. They count where <see cref="SharedSettingsDto.Values"/> says nothing.</summary>
	public string? Named { get; init; }
}

/// <summary>Settings with a name, in <see cref="ProfileDocument.NamedSettings"/>. Whoever uses them has their id.</summary>
public sealed record NamedSettingsDto : SharedSettingsDto
{
	public string? Name { get; init; }
}

/// <summary>The types that the library has itself.</summary>
public static class SharedSettingTypes
{
	/// <summary>For all ways to press a button, see <see cref="PressSourceDto"/>.</summary>
	public const string Taps = "tapTimes";

	/// <summary>For zones and the steps of an axis.</summary>
	public const string Zones = "zoneSettings";

	/// <summary>For macros.</summary>
	public const string Macros = "macroSettings";
}
