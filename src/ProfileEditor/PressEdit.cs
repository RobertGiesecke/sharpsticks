using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Another way for a button to count, or another time for it.</summary>
/// <param name="Source">The button with it.</param>
/// <param name="Key">Changes with the same one in a row are one step for undo. Null for a change that is one by itself.</param>
public sealed record PressEdit(ButtonSourceDto Source, string? Key)
{
	/// <summary>What the profile needs for it first, such as an input of an extension that it hasn't read yet.</summary>
	public Func<ProfileDocument, ProfileDocument>? Prepare { get; init; }

	/// <summary>The profile with that.</summary>
	public ProfileDocument Apply(ProfileDocument document) => Prepare?.Invoke(document) ?? document;
}
