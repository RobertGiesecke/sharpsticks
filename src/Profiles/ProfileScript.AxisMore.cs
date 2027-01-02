namespace SharpSticks.Profiles;

// What is in AxisMore.cs without the curves, and an axis that stays where it is.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		private string RoundDeadzone(RoundDeadzoneDto deadzone) => throw NotBuilt("a round deadzone");
		private string Trim(TrimDto trim) => throw NotBuilt("a trim");
		private string Steps(StepsRouteDto steps) => throw NotBuilt("a route for the steps of an axis");
		private string MovedAxis(ComputedSourceDto source) => throw NotBuilt("an axis that stays where it is");

		/// <summary>A setting of a zone.</summary>
		private static string? Entry(ZoneDto zone) => zone.From is null ? null : throw NotBuilt("a zone that only counts from one side");

		/// <summary>What comes behind the axis of a device that has measured ends.</summary>
		private static string? Ends(DeviceAxisDto? axis) => axis?.Ends is null ? null : throw NotBuilt("the measured ends of an axis");

		/// <summary>An entry of the list of axes that start somewhere.</summary>
		private string AtStart(string output, string axis, double position) => throw NotBuilt("where an axis is at the start");
	}
}
