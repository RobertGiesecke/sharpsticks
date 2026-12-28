using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Asks for a step of a macro, or of entering or leaving a mode.</summary>
public static class PickerSteps
{
	private const string Others = "Other steps";
	private const double UsualWaitMs = 50;

	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="current">The step to replace. A new output is pressed the way the old one was. Null for a new step.</param>
	/// <param name="done">Gets the step, and what has to change in the profile with it.</param>
	public static PickerPage Ask(Workspace work, string title, ModeStep? current, Action<Picked<ModeStep>> done)
	{
		//TODO: steps that move the mouse, or go to the next of several modes. They need more than one choice.
		return PickerControls.Output(work, title, PickerControls.IsButton,
			picked => Finish(done, ModeSteps.Actions((ButtonTargetDto)picked.Value, current), picked.Prepare),
			[
				Other("Wait", "a pause before the next step", () => Wait(UsualWaitMs, done)),
				Other("Enter a mode", "until a step leaves it", () => Mode(work, true, done)),
				Other("Leave a mode", "that a step has entered", () => Mode(work, false, done)),
				..PickerCustom.Items(work, CustomCategories.MacroAction, schema => Finish(done, [PickerCustom.NewAction(schema)], null)),
			]);
	}

	/// <summary>Another value for a step: a duration for a wait, a mode for a switch, otherwise any step.</summary>
	public static PickerPage Change(Workspace work, ModeStep step, Action<Picked<ModeStep>> done) => step.Actions[0] switch
	{
		WaitDto wait => Wait(wait.DurationMs, done),
		ActivateLayerDto => Mode(work, true, done),
		DeactivateLayerDto => Mode(work, false, done),
		_ => Ask(work, "Choose an output", step, done),
	};

	private static PickerPage Wait(double usual, Action<Picked<ModeStep>> done) =>
		PickerControls.Duration(usual, milliseconds => Finish(done, [new WaitDto { DurationMs = milliseconds }], null));

	private static PickerPage Mode(Workspace work, bool isEntering, Action<Picked<ModeStep>> done) =>
		PickerControls.Mode(work, isEntering ? "Enter which mode?" : "Leave which mode?", mode => Finish(done,
			[isEntering ? new ActivateLayerDto { Layer = mode.Value } : new DeactivateLayerDto { Layer = mode.Value }], mode.Prepare));

	private static PickerPage? Finish(Action<Picked<ModeStep>> done, ImmutableArray<MacroActionDto> actions, Func<ProfileDocument, ProfileDocument>? prepare)
	{
		done(new(ModeSteps.Of(actions), prepare));
		return null;
	}

	private static PickerItem Other(string text, string sub, Func<PickerPage> next) =>
		new() { Text = text, Sub = sub, Group = Others, Choose = next };
}
