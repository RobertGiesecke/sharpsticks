namespace SharpSticks.Tests;

/// <summary>What the format of a profile has already, and the editor not yet. Whoever builds one of them takes it from this list.</summary>
internal static class NotBuiltKinds
{
	/// <summary>Settings that the comparison of versions shows with the word of the file, until their fields have words in SettingFields.</summary>
	public static readonly IReadOnlySet<string> WithoutWords = new HashSet<string>
	{
		"StepsRouteDto.settings",
	};
}
