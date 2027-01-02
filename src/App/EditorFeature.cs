namespace SharpSticks.App;

/// <summary>Whether this is the app with the editor. <c>-p:WithoutEditor=true</c> makes the smaller one without it.</summary>
internal static class EditorFeature
{
	/// <summary>The same everywhere, so that the compiler sees what nobody needs. Only used right in an "if".</summary>
	[FeatureSwitchDefinition("SharpSticks.Editor")]
	public static bool IsIncluded => !AppContext.TryGetSwitch("SharpSticks.Editor", out var isIncluded) || isIncluded;

	public const string IsNotHere = "This version of SharpSticks has no editor. The one with it is at https://github.com/SharpSticks/sharpsticks/releases";
}
