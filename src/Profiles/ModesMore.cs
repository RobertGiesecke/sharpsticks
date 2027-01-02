using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace SharpSticks.Profiles;

// More about modes and the start of a profile. A profile with one of these has ProfileDocument.GapsFormatVersion.

/// <summary>Goes back to the mode that was active before this one, as a step.</summary>
public sealed record PreviousLayerActionDto : MacroActionDto
{
	internal const string Kind = "previousLayer";
}

/// <summary>Goes back to the mode that was active before this one, with a button.</summary>
public sealed record PreviousLayerDto : LayerControlDto
{
	internal const string Kind = "previous";
}

/// <summary>The mode that a profile starts in: either <see cref="Layer"/> or <see cref="LastUsed"/>. Without this it is the main one.</summary>
public sealed record StartsInDto
{
	public string? Layer { get; init; }

	/// <summary>The one that was active when the profile ended. That is kept on the PC and not in the profile.</summary>
	public bool? LastUsed { get; init; }
}

/// <summary>
/// An extension that runs for as long as the profile runs, such as one that hides devices from other programs. It is switched on by being here.
/// </summary>
public sealed record CompanionDto : ICustomDto
{
	/// <summary>The name from <see cref="DeriveConfigAttribute"/>.</summary>
	public required string Type { get; init; }

	/// <inheritdoc cref="CustomModifierDto.Package"/>
	public string? Package { get; init; }

	public required JsonObject Settings { get; init; }

	/// <summary>It is switched off, and only its settings are kept. Then its extension doesn't have to be here.</summary>
	public bool? Off { get; init; }

	/// <summary>Which one it is: a profile has each only once. What is wrong with it has this name too, see <see cref="SetupPartKind.Companion"/>.</summary>
	[JsonIgnore]
	public string Key => KeyOf(Type, Package);

	internal static string KeyOf(string type, string? package) => package is null ? type : $"{package.ToLowerInvariant()}/{type}";

	JsonObject ICustomDto.Values => Settings;
	string ICustomDto.ValuesName => "settings";

	// JSON objects would only be equal to themselves.
	public bool Equals(CompanionDto? other) => ReferenceEquals(this, other) || other is not null && Type == other.Type && Package == other.Package && Off == other.Off && JsonNode.DeepEquals(Settings, other.Settings);

	public override int GetHashCode() => HashCode.Combine(Type, Settings.Count);
}
