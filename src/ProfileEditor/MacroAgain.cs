using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What a macro does when its input is pressed again while its steps still run.</summary>
public static class MacroAgain
{
	public static readonly ImmutableArray<(MacroReentry Value, string Text, string Tip)> Choices =
	[
		(MacroReentry.QueueUntilDone, "Run again afterwards", $"Each further press runs the steps once more when they are through. Up to {ButtonMacroRoute.MaxWaitingPresses} presses wait."),
		(MacroReentry.DropIfBusy, "Ignore the press", "Nothing happens until the steps are through."),
		(MacroReentry.CancelAndRestart, "Start over", "The steps stop, what they hold is released, and they start again at once."),
	];

	/// <summary>In a chain, a press runs one part of the steps and not all of them.</summary>
	public static ImmutableArray<(MacroReentry Value, string Text, string Tip)> ChoicesOf(MacroRouteDto route) =>
		route.OnPress.OrEmpty().Any(static step => step is WaitForPressDto)
			? Choices.SetItem(0, (MacroReentry.QueueUntilDone, "Run the next part afterwards", $"Each further press runs one more part when this one is through. Up to {ButtonMacroRoute.MaxWaitingPresses} presses wait."))
			: Choices;

	/// <summary>
	/// Steps without a wait are through at once, so there is nothing to choose. A step from the user's code can
	/// take time. A choice the profile already has stays visible. Where the next press ends the repeating, there is none.
	/// </summary>
	public static bool CanMatter(MacroRouteDto route) =>
		route.Repeat?.How != Profiles.MacroRepeatKind.UntilPressedAgain && (route.Reentry is not (null or MacroReentry.QueueUntilDone) || route.Repeat is not null
			|| route.OnPress.OrEmpty().Concat(route.OnRelease.OrEmpty()).Any(TakesTime));

	private static bool TakesTime(MacroActionDto action) =>
		action is WaitDto or WaitHeldDto or WaitForReleaseDto or PlaySoundDto { WaitForEnd: true } or SayDto { WaitForEnd: true } or CustomActionDto;

	public static string Text(MacroReentry? value) => Choices.First(choice => choice.Value == (value ?? MacroReentry.QueueUntilDone)).Text;

	/// <summary>The usual value stays out of the file.</summary>
	public static MacroRouteDto With(MacroRouteDto route, MacroReentry value) =>
		route with { Reentry = value == MacroReentry.QueueUntilDone ? null : value };
}
