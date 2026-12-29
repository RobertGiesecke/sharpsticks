using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// What only the editor remembers in <see cref="ProfileDocument.Ui"/>, such as that a summary has been read. It is no change
/// of the profile: no comparison shows or counts it, and no version is made because of it. What the user sees and could want
/// back is not of this kind, such as the order of the devices and their pictures.
/// </summary>
public static class EditorMemory
{
	private const string Ui = "ui";

	private static readonly ImmutableArray<string> _Keys = [EditorSession.ImportDoneKey];

	/// <summary>Takes it out of a profile that is about to be compared.</summary>
	internal static void Remove(JsonObject profile)
	{
		if (profile[Ui] is JsonObject ui)
		{
			foreach (var key in _Keys)
			{
				ui.Remove(key);
			}
		}
	}

	/// <summary>Whether an edit changes nothing but this. No version has to be kept before or after it.</summary>
	internal static bool IsAllThatChanged(ProfileDocument before, ProfileDocument after) =>
		_Keys.Any(key => !JsonNode.DeepEquals(before.Ui?[key], after.Ui?[key])) && ProfileDiff.Compare(before, after).IsEmpty;

	/// <summary>
	/// The document with what is remembered now, for an older or another state that takes the place of the current one.
	/// Comparisons leave it out, so nothing else brings it along.
	/// </summary>
	/// <param name="document">The state that comes. What it remembers itself stays.</param>
	/// <param name="now">The state that knows more.</param>
	public static ProfileDocument Keep(ProfileDocument document, ProfileDocument now)
	{
		JsonObject? ui = null;
		foreach (var key in _Keys)
		{
			if (now.Ui?[key] is { } value && document.Ui?.ContainsKey(key) != true)
			{
				ui ??= (JsonObject?)document.Ui?.DeepClone() ?? [];
				ui[key] = value.DeepClone();
			}
		}

		return ui is null ? document : document with { Ui = ui };
	}
}
