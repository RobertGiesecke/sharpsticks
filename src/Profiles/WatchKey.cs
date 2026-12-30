namespace SharpSticks.Profiles;

/// <summary>
/// What editors want live values of, as one text: the id of a profile, which stands for the branch that runs, or that
/// with one of its other branches. Such a branch is only ever watched, also while the profile runs.
/// </summary>
public static class WatchKey
{
	// No id of a branch has one, and one of a profile only if somebody writes it into the file on purpose.
	private const char Separator = '\n';

	public static string Of(string profileId, string? branch) => branch is null ? profileId : $"{profileId}{Separator}{branch}";

	/// <returns>The branch is null for the one that runs.</returns>
	public static (string ProfileId, string? Branch) Split(string key) =>
		key.LastIndexOf(Separator) is var at and >= 0 ? (key[..at], key[(at + 1)..]) : (key, null);
}