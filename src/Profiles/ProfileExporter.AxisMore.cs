namespace SharpSticks.Profiles;

// What is in AxisMore.cs without the curves. An axis that stays where it is has its place in BuiltInSources.MovedAxis.cs.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		//TODO: the library's round deadzone and trim.
		/// <returns>Null for everything else.</returns>
		private ModifierDto? ToAxisModifier(IAxisModifier modifier) => null;

		//TODO: the library's route for the steps of an axis. Key(Unit) needs a line for it too.
		/// <inheritdoc cref="ToAxisModifier"/>
		private RouteDto? ToSteps(IRoute route, string id, string layer) => null;

		//TODO: whether a zone only counts from one side.
		private ZoneDto WithEntry(ZoneDto zone, AxisZoneRoute route) => zone;

		//TODO: where its axes are at the start.
		private OutputDto WithAtStart(OutputDto output) => output;
	}
}
