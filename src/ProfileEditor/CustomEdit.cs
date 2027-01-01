using System.Collections.Immutable;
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

	/// <summary>
	/// Of a value made of parts, the ones that were changed. Where several values are changed together, each keeps the others. Not set: all of it.
	/// </summary>
	public ImmutableArray<string> Parts { get; init; }

	/// <summary>The path of the field that was changed.</summary>
	public string Path { get; init; } = string.Empty;

	/// <summary>What else has to change in the profile, such as the name of a new input.</summary>
	public Func<ProfileDocument, ProfileDocument>? Prepare { get; init; }

	/// <summary>The value after this edit, of one that had another one before.</summary>
	public JsonNode? Applied(JsonNode? before)
	{
		if (Parts.IsDefault || before is not JsonObject old || Value is not JsonObject changed)
		{
			return Value?.DeepClone();
		}

		var made = old.DeepClone().AsObject();
		foreach (var part in Parts)
		{
			made.Remove(part);
			if (changed[part] is { } value)
			{
				made[part] = value.DeepClone();
			}
		}

		return made;
	}

	/// <summary>For <see cref="Workspace.Edit"/>.</summary>
	public string? Key => IsTyped ? $"custom:{Path}" : null;
}
