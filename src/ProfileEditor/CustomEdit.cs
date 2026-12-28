using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A change of one setting of a custom type.</summary>
/// <param name="Value">Null is a value too, for a setting that can be without one.</param>
public sealed record CustomEdit(JsonNode? Value)
{
	/// <summary>Nothing is stored anymore, so the type's own default counts.</summary>
	public bool IsRemoved { get; init; }

	/// <summary>Changes of the same field in a row are one step for undo, until the field is left.</summary>
	public bool IsTyped { get; init; }

	/// <summary>The path of the field that was changed.</summary>
	public string Path { get; init; } = string.Empty;

	/// <summary>What else has to change in the profile, such as the name of a new input.</summary>
	public Func<ProfileDocument, ProfileDocument>? Prepare { get; init; }

	/// <summary>For <see cref="Workspace.Edit"/>.</summary>
	public string? Key => IsTyped ? $"custom:{Path}" : null;
}
