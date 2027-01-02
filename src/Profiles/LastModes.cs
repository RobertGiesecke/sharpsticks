using System.Security.Cryptography;
using System.Text;

namespace SharpSticks.Profiles;

/// <summary>
/// Keeps the mode of a profile that starts in the one it was in when it ended, see <see cref="StartsInDto.LastUsed"/>. Each profile has a small
/// file of its own in the user's data for programs on this PC: it is nothing that somebody else who gets the profile should have.
/// </summary>
internal static class LastModes
{
	/// <summary>Null for a profile that doesn't ask for it. Nothing is read or written then.</summary>
	public static ILastLayer? For(ProfileDocument document) => document.StartsIn?.LastUsed != true ? null : new LastLayerFile(PathOf(document.Id,
		Environment.GetEnvironmentVariable("SHARPSTICKS_SETTINGS"), Environment.GetEnvironmentVariable("SHARPSTICKS_PROFILES"), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));

	/// <summary>Beside the settings or the profiles that a run for trying things names, so that it leaves nothing in the user's own data.</summary>
	internal static string PathOf(string profile, string? settings, string? profiles, string userData) => Path.Combine(
		settings is { Length: > 0 } ? Path.ChangeExtension(Path.GetFullPath(settings), null) + ".modes"
		: profiles is { Length: > 0 } ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(profiles)) + ".modes"
		: Path.Combine(userData, "SharpSticks", "modes"), FileName(profile));

	/// <summary>An id can have any letter, and the file of a profile can come from anywhere.</summary>
	private static string FileName(string profile) =>
		(profile.Length is > 0 and <= 64 && profile.All(static letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_')
			? profile.ToLowerInvariant()
			: "x." + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profile)))[..32]) + ".mode";
}