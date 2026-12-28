using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the user chose, and what has to change in the profile so that it exists or has its name.</summary>
public sealed record Picked<T>(T Value, Func<ProfileDocument, ProfileDocument>? Prepare = null)
{
	public ProfileDocument Apply(ProfileDocument document) => Prepare?.Invoke(document) ?? document;
}
