namespace SharpSticks.Tests;

/// <summary>
/// What the format of a profile has already, and the runtime or the editor not yet. Whoever builds one of them takes it from these lists.
/// </summary>
internal static class NotBuiltKinds
{
	/// <summary>Kinds and settings that no made up profile has that is built and run.</summary>
	public static readonly IReadOnlySet<string> NotRunning = new HashSet<string>
	{
	};

	/// <summary>Settings that the comparison of versions shows with the word of the file, until their fields have words in SettingFields.</summary>
	public static readonly IReadOnlySet<string> WithoutWords = new HashSet<string>
	{
		// Settings that are set once.
		"StepsRouteDto.settings", "ZoneDto.settings",
		// What was not imported.
		"UnsupportedRouteDto.why", "UnsupportedActionDto.why",
		// Settings that are set once.
		"ProfileDocument.defaults", "LayerDto.defaults", "DefaultSettingsDto.type", "DefaultSettingsDto.package", "DefaultSettingsDto.values", "DefaultSettingsDto.named",
		"NamedSettingsDto.name", "NamedSettingsDto.type", "NamedSettingsDto.package", "NamedSettingsDto.values",
	};
}
