using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What a macro does when its input is pressed again while its steps still run.</summary>
public static class MacroRepeat
{
	public static readonly ImmutableArray<(MacroReentry Value, string Text, string Tip)> Choices =
	[
		(MacroReentry.QueueUntilDone, "Run again afterwards", $"Each further press runs the steps once more when they are through. Up to {ButtonMacroRoute.MaxWaitingPresses} presses wait."),
		(MacroReentry.DropIfBusy, "Ignore the press", "Nothing happens until the steps are through."),
		(MacroReentry.CancelAndRestart, "Start over", "The steps stop, what they hold is released, and they start again at once."),
	];

	/// <summary>
	/// Steps without a wait are through at once, so there is nothing to choose. A step from the user's code can
	/// take time. A choice the profile already has stays visible.
	/// </summary>
	public static bool CanMatter(MacroRouteDto route) =>
		route.Reentry is not (null or MacroReentry.QueueUntilDone)
		|| route.OnPress.OrEmpty().Concat(route.OnRelease.OrEmpty()).Any(static action => action is WaitDto or CustomActionDto);

	public static string Text(MacroReentry? value) => Choices.First(choice => choice.Value == (value ?? MacroReentry.QueueUntilDone)).Text;

	/// <summary>The usual value stays out of the file.</summary>
	public static MacroRouteDto With(MacroRouteDto route, MacroReentry value) =>
		route with { Reentry = value == MacroReentry.QueueUntilDone ? null : value };
}
