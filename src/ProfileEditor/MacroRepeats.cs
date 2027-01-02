using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>How often a macro runs with one press.</summary>
internal static class MacroRepeats
{
	private const int UsualTimes = 2;

	public static readonly ImmutableArray<(Profiles.MacroRepeatKind? Value, string Text, string Tip)> Choices =
	[
		(null, "Once", "The steps run once with each press."),
		(Profiles.MacroRepeatKind.Times, "A number of times", "The steps run as often as you say, also if the input is let go before."),
		(Profiles.MacroRepeatKind.WhileHeld, "While held", "The steps run again and again until the input is let go. The last time is finished."),
		(Profiles.MacroRepeatKind.UntilPressedAgain, "Until pressed again", "One press starts it, and the next one ends it."),
	];

	public static string Text(Profiles.MacroRepeatKind? value) => Choices.First(choice => choice.Value == value).Text;

	/// <summary>Another way to repeat keeps the pause.</summary>
	public static MacroRouteDto With(MacroRouteDto route, Profiles.MacroRepeatKind? how) => route with
	{
		Repeat = how is not { } kind ? null : (route.Repeat ?? new() { How = kind }) with { How = kind, Times = kind == Profiles.MacroRepeatKind.Times ? route.Repeat?.Times ?? UsualTimes : null },
	};
}
