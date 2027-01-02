namespace SharpSticks.Profiles;

// Ways to press a button, see PressSourceDto.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		//TODO: the library's ways to press. They must not become a computed state.
		/// <returns>Null for everything else.</returns>
		private ButtonSourceDto? ToPress(IButtonSource source) => null;
	}
}
