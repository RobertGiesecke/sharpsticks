using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the page says of a file in the profile folder that can't be opened.</summary>
public static class UnreadableText
{
	/// <summary>In a list, where the state of a profile is.</summary>
	public static string Word(UnreadableProfile file) => file.Kind switch
	{
		UnreadableKind.Newer => "needs a newer SharpSticks",
		UnreadableKind.NoAccess => "can’t be read right now",
		_ => "can’t be read",
	};

	/// <summary>The name of the profile where that says enough, otherwise the file that has to be repaired or closed.</summary>
	public static string Title(UnreadableProfile file) => $"“{(file.Kind == UnreadableKind.Newer ? file.Name : file.File)}” {Word(file)}.";

	public static string About(UnreadableProfile file) => file.Kind switch
	{
		UnreadableKind.Newer => "It uses something that this version doesn’t know. The file is unchanged. Update SharpSticks to open it.",
		UnreadableKind.NoAccess => "Another program is using it, or you have no access to it. It opens here by itself as soon as it can be read.",
		_ => "The file is unchanged. Once it is repaired, it opens here by itself.",
	};

	/// <summary>What is wrong and on which line. Null where <see cref="About"/> says all.</summary>
	public static string? Reason(UnreadableProfile file) => file.Kind == UnreadableKind.Damaged ? file.Reason : null;

	/// <summary>A version has taken the place of the damaged file.</summary>
	/// <param name="name">What the profile is called now.</param>
	/// <param name="saved">When the version was made.</param>
	/// <param name="now">The time.</param>
	public static string Back(string name, DateTime saved, DateTime now) => $"“{name}” is back as of {TimeText.WithinText(saved, now)}. The damaged file is kept.";
}