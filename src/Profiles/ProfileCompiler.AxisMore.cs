namespace SharpSticks.Profiles;

// What is in AxisMore.cs without the curves. An axis that stays where it is has its place in BuiltInSources.MovedAxis.cs.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		private IAxisModifier ToRoundDeadzone(RoundDeadzoneDto deadzone, string? tuneId) => throw NotBuiltYet.Of("A round deadzone");
		private IAxisModifier ToTrim(TrimDto trim, string? tuneId) => throw NotBuiltYet.Of("A trim");

		/// <summary>Only called with at least one output.</summary>
		private IConfigurableRoute ToSteps(StepsRouteDto steps) => throw NotBuiltYet.Of("A route for the steps of an axis");

		private AxisZoneRoute WithEntry(AxisZoneRoute route, ComesFrom from) => throw NotBuiltYet.Of($"A zone that only counts from {(from == ComesFrom.Below ? "below" : "above")}");

		/// <summary>The measured ends of an axis of a device. Every binding of a device's axis comes along here if it has some.</summary>
		private AxisBinding WithEnds(AxisBinding binding, AxisEndsDto ends) => throw NotBuiltYet.Of("An axis with measured ends");

		/// <summary>Where output axes are until a route moves them.</summary>
		//TODO: a list in CompiledProfile, as for WhilePaused.
		private void CheckAtStart()
		{
			if (_Document.Outputs?.Values.Any(static output => output.AtStart is { IsEmpty: false }) == true)
			{
				throw NotBuiltYet.Of("A position of an output axis at the start");
			}
		}
	}
}
