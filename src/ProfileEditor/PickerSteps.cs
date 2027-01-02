using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where a step is, because not every list can have every step.</summary>
public enum StepsPlace
{
	/// <summary>A setting of something from an extension. Nobody looks there for programs to allow or for sounds to take along.</summary>
	InSettings,
	MacroPress,
	MacroRelease,
	Mode,
}

/// <summary>Asks for a step of a macro, or of entering or leaving a mode.</summary>
public static partial class PickerSteps
{
	private const string Others = "Other steps";
	private const double UsualWaitMs = 50;
	private const string OfOutputs = "outputs", OfSteps = "steps";

	// Without a text for none: the list itself says that.
	private static readonly ImmutableArray<PickerFilter> _Filters =
	[
		new("All", null, string.Empty, "List all outputs and steps."),
		new("Outputs", OfOutputs, string.Empty, "List only what can be pressed."),
		new(Others, OfSteps, string.Empty, "List only steps that do something else than press an output."),
	];

	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="current">The step to replace. A new output is pressed the way the old one was. Null for a new step.</param>
	/// <param name="done">Gets the step, and what has to change in the profile with it.</param>
	/// <param name="place">Where the step will be.</param>
	public static PickerPage Ask(Workspace work, string title, ModeStep? current, Action<Picked<ModeStep>> done, StepsPlace place = StepsPlace.InSettings)
	{
		ImmutableArray<PickerItem> steps =
		[
			Other("Wait", "a pause before the next step", () => Wait(UsualWaitMs, done)),
			..Waits(work, place, done),
			Other("Enter a mode", "until a step leaves it", () => Mode(work, true, done)),
			Other("Leave a mode", "that a step has entered", () => Mode(work, false, done)),
			Other("Go to the next of several modes", "each time the step runs", () => Cycle(work, [], done)),
			Other("Go back to the mode before", "the one that was active before this one", () => Finish(done, [new PreviousLayerActionDto()], null)!),
			Other("Move the mouse", "by a distance", () => MouseBy(null, done)),
			Other("Move the mouse to a place", "on the screen", () => MouseTo(null, done)),
			..More(work, place, done),
			..PickerCustom.Items(work, CustomCategories.MacroAction, offer => Finish(done, [PickerCustom.NewAction(work.Document, offer)], null)),
		];
		var page = PickerControls.Output(work, title, PickerControls.IsButton,
			picked => Finish(done, ModeSteps.Actions((ButtonTargetDto)picked.Value, current), picked.Prepare),
			[..steps.Select(static step => step with { Kinds = [OfSteps] })]);
		return page with { Filters = _Filters, Items = [..page.Items.Select(static item => item.Kinds.IsEmpty ? item with { Kinds = [OfOutputs] } : item)] };
	}

	/// <summary>Another value for a step: a duration for a wait, a mode for a switch, otherwise any step.</summary>
	public static PickerPage Change(Workspace work, ModeStep step, Action<Picked<ModeStep>> done, StepsPlace place = StepsPlace.InSettings) => step.Actions[0] switch
	{
		WaitDto wait => Wait(wait.DurationMs, done),
		ActivateLayerDto enter => Mode(work, true, done) with { InUse = PickerExpressions.InUse(enter.Layer) },
		DeactivateLayerDto leave => Mode(work, false, done) with { InUse = PickerExpressions.InUse(leave.Layer) },
		CycleLayersActionDto => Cycle(work, [], done),
		MoveMouseDto move => MouseBy(move, done),
		MoveMouseToDto move => MouseTo(move, done),
		MoveAxisDto move => AxisOf(work, move, done),
		PlaySoundDto sound => Sound(work, sound, done),
		SayDto say => Say(say, place, done),
		StartProgramDto start => Program(work, start, done),
		StartProfileDto start => Profile(work, start, done),
		WaitHeldDto or WaitForPressDto or WaitForReleaseDto or StopProfileDto => Ask(work, "Choose another step", null, done, place),
		_ => Ask(work, "Choose an output", step, done, place),
	};

	private static PickerPage Wait(double usual, Action<Picked<ModeStep>> done) =>
		PickerControls.Duration(usual, milliseconds => Finish(done, [new WaitDto { DurationMs = milliseconds }], null));

	private static PickerPage Mode(Workspace work, bool isEntering, Action<Picked<ModeStep>> done) =>
		PickerControls.Mode(work, isEntering ? "Enter which mode?" : "Leave which mode?", mode => Finish(done,
			[isEntering ? new ActivateLayerDto { Layer = mode.Value } : new DeactivateLayerDto { Layer = mode.Value }], mode.Prepare));

	/// <summary>
	/// Asks for the modes one after the other, because a list has one answer. The first line ends the question,
	/// so Enter alone does once a mode is chosen.
	/// </summary>
	private static PickerPage Cycle(Workspace work, ImmutableArray<Picked<string>> chosen, Action<Picked<ModeStep>> done)
	{
		// A mode that was made on the way is not in the profile yet.
		var layers = chosen.Aggregate(work.Document, static (current, mode) => mode.Prepare?.Invoke(current) ?? current).Layers.OrEmpty();
		var names = chosen.Select(mode => ModeTree.Name(layers, mode.Value)).ToList();
		var next = PickerControls.Mode(work, chosen.IsEmpty ? "Next of which modes? Choose the first" : $"After {string.Join(", ", names)}: which mode comes next?",
			mode => Cycle(work, chosen.Add(mode), done));
		if (chosen.IsEmpty)
		{
			return next;
		}

		PickerItem end = new()
		{
			Text = chosen.Length == 1 ? $"Done: switch {names[0]} on and off" : $"Done: {string.Join(", then ", names)}, then the first again",
			Sub = chosen.Length == 1 ? "or choose a second mode" : string.Empty,
			Choose = () => Finish(done, [new CycleLayersActionDto { Layers = [..chosen.Select(static mode => mode.Value)] }], document =>
				chosen.Aggregate(document, static (current, mode) => mode.Prepare?.Invoke(current) ?? current)),
		};
		return next with
		{
			Items = [end, ..next.Items.Where(item => item.Of is CardSubject.Mode { Id: var id } && !chosen.Any(mode => ProfileIds.Comparer.Equals(mode.Value, id)))],
			Create = chosen.Any(static mode => mode.Prepare is not null) ? null : next.Create,
		};
	}

	private static PickerPage MouseBy(MoveMouseDto? current, Action<Picked<ModeStep>> done) => new()
	{
		Title = "Move the mouse how far? Right and down, in mouse counts",
		IsText = true,
		Hint = "Type two whole numbers, such as 40 -10 for right and up.",
		Start = current is null ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"{current.Dx} {current.Dy}"),
		Create = typed => StepNumbers.Two(typed) is var (x, y) && StepNumbers.IsDistance(x) && StepNumbers.IsDistance(y)
			? [new() { Text = $"Move the mouse {StepNumbers.Distance((int)x, (int)y)}", IsNew = true, Choose = () => Finish(done, [new MoveMouseDto { Dx = (int)x, Dy = (int)y }], null) }]
			: [],
	};

	private static PickerPage MouseTo(MoveMouseToDto? current, Action<Picked<ModeStep>> done) => new()
	{
		Title = "Move the mouse where? Across and down the screen, in percent",
		IsText = true,
		Hint = "Type two numbers from 0 to 100, such as 50 50 for the middle of the screen.",
		Start = current is null ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"{current.X * 100.0:0.##} {current.Y * 100.0:0.##}"),
		Create = typed => StepNumbers.Two(typed) is var (x, y) && x is >= 0 and <= 100 && y is >= 0 and <= 100
			? [new() { Text = $"Move the mouse to {StepNumbers.Place(x / 100.0, y / 100.0)}", IsNew = true, Choose = () => Finish(done, [new MoveMouseToDto { X = x / 100.0, Y = y / 100.0 }], null) }]
			: [],
	};

	private static PickerPage? Finish(Action<Picked<ModeStep>> done, ImmutableArray<MacroActionDto> actions, Func<ProfileDocument, ProfileDocument>? prepare)
	{
		done(new(ModeSteps.Of(actions), prepare));
		return null;
	}

	private static PickerItem Other(string text, string sub, Func<PickerPage> next) =>
		new() { Text = text, Sub = sub, Group = Others, Choose = next };
}
