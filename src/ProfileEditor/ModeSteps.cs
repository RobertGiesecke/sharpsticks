using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

public enum ModeStepKind
{
	Tap,
	Press,
	Release,

	/// <summary>Everything else, such as a pause. Shown with its own words.</summary>
	Other,

	/// <summary>Could not be imported from the script.</summary>
	Unsupported,

	/// <summary>From the user's own code or a package, with settings of its own.</summary>
	Custom,
}

/// <summary>One line of "On entering" or "On leaving".</summary>
/// <param name="Actions">What the profile has for it. A tap is three: press, wait, release.</param>
/// <param name="Text">The word for the action.</param>
/// <param name="What">What it acts on, by the user's name.</param>
public sealed record ModeStep(ImmutableArray<MacroActionDto> Actions, ModeStepKind Kind, string Text, string What, string? Hint)
{
	/// <summary>How long the usual time of a wait is there, such as "50 ms". Only from <see cref="MacroStepNames.WithTimes"/>.</summary>
	public string? Time { get; init; }
}

/// <summary>The steps of entering or leaving a mode as the user sees them.</summary>
public static class ModeSteps
{
	// A longer wait is something the user should see and not a brief tap.
	private const double LongestTapMs = 200;

	public static ImmutableArray<ModeStep> Read(ProfileDocument document, ImmutableArray<MacroActionDto>? actions)
	{
		var text = new RouteText(document);
		var list = actions.OrEmpty();
		var steps = ImmutableArray.CreateBuilder<ModeStep>();
		for (var index = 0; index < list.Length; index++)
		{
			var action = list[index];
			if (IsTap(list, index))
			{
				steps.Add(new([action, list[index + 1], list[index + 2]], ModeStepKind.Tap, "Tap", text.Step(action).What, list[index + 1] is WaitDto wait ? $"Pressed for {wait.DurationMs:0.##} ms." : "Pressed for as long as a key is usually held."));
				index += 2;
				continue;
			}

			var (word, what) = Words(document, text, action);
			var kind = action is IUnsupportedDto ? ModeStepKind.Unsupported
				: action is CustomActionDto ? ModeStepKind.Custom
				: Pair(action) is not var (pressed, _) ? ModeStepKind.Other
				: Equals(action, pressed) ? ModeStepKind.Press
				: ModeStepKind.Release;
			steps.Add(new([action], kind, word, what, null));
		}

		return steps.ToImmutable();
	}

	/// <summary>How many steps <see cref="Read"/> gives, which is what a list says of a macro or mode.</summary>
	public static int Count(ImmutableArray<MacroActionDto>? actions)
	{
		var list = actions.OrEmpty();
		var count = 0;
		for (var index = 0; index < list.Length; index += IsTap(list, index) ? 3 : 1)
		{
			count++;
		}

		return count;
	}

	/// <summary>Press, a short wait, and release of the same output are one step. A wait with settings of its own stays visible.</summary>
	internal static bool IsTap(ImmutableArray<MacroActionDto> list, int index) => index + 2 < list.Length
		&& list[index + 1] is WaitHeldDto { Settings: null } or WaitDto { DurationMs: <= LongestTapMs }
		&& Pair(list[index]) is var (press, release)
		&& Equals(list[index], press)
		&& Equals(list[index + 2], release);

	/// <summary>
	/// Where a step that is moved to <paramref name="toIndex"/> of a list ends up, counted after it was taken out
	/// of its own list. Null: it stays where it is.
	/// </summary>
	/// <param name="toIndex">The place in the target list before the step is taken out of its own.</param>
	public static int? Landing(int list, int index, int to, int toIndex, bool copy) =>
		!copy && list == to && (toIndex == index || toIndex == index + 1) ? null
		: !copy && list == to && toIndex > index ? toIndex - 1
		: toIndex;

	/// <summary>Where the first action of a step is in the profile.</summary>
	public static int ActionOf(ImmutableArray<ModeStep> steps, int index) => steps.Take(index).Sum(static step => step.Actions.Length);

	public static ImmutableArray<MacroActionDto>? Write(IEnumerable<ModeStep> steps)
	{
		ImmutableArray<MacroActionDto> actions = [..steps.SelectMany(static step => step.Actions)];
		return actions.IsEmpty ? null : actions;
	}

	/// <summary>The same output with another action. Only for steps that press or release something.</summary>
	public static ModeStep WithKind(ModeStep step, ModeStepKind kind) =>
		step.Kind == kind || Pair(step.Actions[0]) is not var (press, release)
			? step
			: step with
			{
				Kind = kind,
				Actions = kind switch
				{
					ModeStepKind.Tap => [press, new WaitHeldDto(), release],
					ModeStepKind.Press => [press],
					ModeStepKind.Release => [release],
					_ => step.Actions,
				},
			};

	/// <summary>A step from its actions alone. Its words come with the next <see cref="Read"/>.</summary>
	public static ModeStep Of(ImmutableArray<MacroActionDto> actions) => new(actions, ModeStepKind.Other, string.Empty, string.Empty, null);

	/// <summary>The actions that send an output the way another step sends its own. A new step taps it.</summary>
	public static ImmutableArray<MacroActionDto> Actions(ButtonTargetDto target, ModeStep? like) => like is { Kind: ModeStepKind.Tap, Actions: [_, (WaitDto or WaitHeldDto) and var wait, _] }
		? [..Actions(target, ModeStepKind.Tap).Select(action => action is WaitHeldDto ? wait : action)]
		: Actions(target, like?.Kind ?? ModeStepKind.Tap);

	/// <summary>Scrolling has no press and release, so it is the same for every kind.</summary>
	public static ImmutableArray<MacroActionDto> Actions(ButtonTargetDto target, ModeStepKind kind)
	{
		MacroActionDto press = target switch
		{
			OutputButtonTargetDto button => new PressDto { Output = button.Output, Button = button.Button },
			KeyTargetDto key => new PressKeyDto { Key = key.Key },
			MouseButtonTargetDto mouse => new PressMouseButtonDto { Button = mouse.Button },
			ScrollTargetDto scroll => new ScrollDto { Direction = scroll.Direction, Amount = scroll.Amount, Unit = scroll.Unit },
			CustomButtonTargetDto custom => new PressCustomDto { Type = custom.Type, Package = custom.Package, Values = custom.Values },
			OutputHatTargetDto hat => new PressHatDto { Output = hat.Output, Hat = hat.Hat, Direction = hat.Direction },
			// A step moves the mouse once, so this is how far the steady movement gets in a tenth of a second.
			MouseMoveTargetDto move when move.Direction * Math.PI / 180.0 is var angle => new MoveMouseDto
			{
				Dx = (int)Math.Round(Math.Sin(angle) * move.Speed * 0.1), Dy = (int)Math.Round(-Math.Cos(angle) * move.Speed * 0.1),
			},
			UnsupportedButtonTargetDto unsupported => new UnsupportedActionDto { Description = unsupported.Description, Reason = unsupported.Reason },
			_ => throw new ArgumentException("Not an output.", nameof(target)),
		};
		var step = new ModeStep([press], ModeStepKind.Press, string.Empty, string.Empty, null);
		return WithKind(step, kind is ModeStepKind.Press or ModeStepKind.Release ? kind : ModeStepKind.Tap).Actions;
	}

	/// <summary>A step in a sentence: "release Fire", "tap Landing gear".</summary>
	/// <param name="detail">
	/// 0: like its line in the list. 1: also what that line leaves out and another step can differ in, which is the device of an
	/// output and how far it scrolls. 2: also how long a tap is.
	/// </param>
	public static string Say(ProfileDocument document, ModeStep step, int detail = 0)
	{
		var what = step.What;
		if (detail > 0)
		{
			what = step.Actions[0] switch
			{
				PressDto or ReleaseDto or PressHatDto or ReleaseHatDto when new RouteText(document).Target(step.Actions[0]) is { Group.Length: > 0 } output => $"{output.Group} · {output.Name}",
				MoveAxisDto move when new RouteText(document).Target(move) is { Group.Length: > 0 } axis => string.Create(CultureInfo.InvariantCulture, $"{axis.Group} · {axis.Name} to {move.To:0.###}"),
				ScrollDto scroll when SettingFields.Notches(scroll.Amount, scroll.Unit) is var notches => $"{what}, {notches} {(notches == "1" ? "notch" : "notches")}",
				_ => what,
			};
		}

		if (detail > 1 && step is { Kind: ModeStepKind.Tap, Actions: [_, WaitDto wait, _] })
		{
			what += string.Create(CultureInfo.InvariantCulture, $" for {wait.DurationMs:0.##} ms");
		}

		if (detail > 1)
		{
			// Two that differ only in their own fields would say the same otherwise.
			what += MacroStepFields.More(step.Actions[0]);
		}

		if (step.Time is { } time)
		{
			what += $" ({time})";
		}

		return step.Text.Length == 0 ? what : $"{char.ToLowerInvariant(step.Text[0])}{step.Text[1..]} {what}".TrimEnd();
	}

	/// <summary>Whether two steps do the same, also where their lines say the same of both.</summary>
	public static bool IsSame(ModeStep one, ModeStep other) => one.Actions.Length == other.Actions.Length
		&& one.Actions.Zip(other.Actions).All(static pair => pair.First.Equals(pair.Second) || Json(pair.First) == Json(pair.Second));

	// Settings of custom steps and lists of modes are only equal as text.
	private static string Json(MacroActionDto action) => JsonSerializer.Serialize(action, ProfileJsonContext.Default.MacroActionDto);

	/// <summary>Which step it is, for the search, such as "On press, step 2: Tap Gear".</summary>
	public static string About(string list, int index, ModeStep step) => $"{list}, step {index + 1}: {$"{step.Text} {step.What}".Trim()}";

	/// <summary>What the button of a step says.</summary>
	public static string Label(ModeStep step) => step.Kind == ModeStepKind.Unsupported ? $"{step.What}, not imported"
		// Where it goes is in the field below it.
		: step.Actions is [MoveAxisDto, ..] && step.What.LastIndexOf(" to ", StringComparison.Ordinal) is > 0 and var at ? step.What[..at] : step.What;

	/// <summary>What a click on that button is for.</summary>
	public static string ChangeHint(ModeStep step) => step.Kind switch
	{
		ModeStepKind.Unsupported => "This step comes from the script and was not imported. Choose an output to replace it, or remove it.",
		ModeStepKind.Other when step.Actions[0] is WaitDto => "Type another duration.",
		ModeStepKind.Other when step.Actions[0] is WaitForPressDto => "The steps after this one run with the next press. After the last ones it starts over. Choose another step.",
		ModeStepKind.Other when step.Actions[0] is WaitForReleaseDto => "The steps after this one run when the input is let go. Choose another step.",
		ModeStepKind.Other when step.Actions[0] is PlaySoundDto => "Choose another sound.",
		ModeStepKind.Other when step.Actions[0] is SayDto => "Type another text.",
		ModeStepKind.Other when step.Actions[0] is StartProgramDto start => $"Starts {MacroStepNames.Command(start)}. Type another program.",
		ModeStepKind.Other when step.Actions[0] is StartProfileDto => "Choose another profile.",
		ModeStepKind.Other when step.Actions[0] is MoveAxisDto => "Choose another axis.",
		ModeStepKind.Other when step.Actions[0] is MoveMouseDto => "Type another distance.",
		ModeStepKind.Other when step.Actions[0] is MoveMouseToDto => "Type another place on the screen.",
		ModeStepKind.Other when step.Actions[0] is CycleLayersActionDto { Layers: [_] } => "On if the mode is off, off if it is on. Choose the modes again.",
		ModeStepKind.Other when step.Actions[0] is CycleLayersActionDto => "Each time the step runs, the next of these modes is on. Choose the modes again.",
		ModeStepKind.Other => "Choose something else for this step.",
		_ => $"{step.Hint} Choose a different output for this step.".TrimStart(),
	};

	private static (MacroActionDto Press, MacroActionDto Release)? Pair(MacroActionDto action) => action switch
	{
		PressDto press => (press, new ReleaseDto { Output = press.Output, Button = press.Button }),
		ReleaseDto release => (new PressDto { Output = release.Output, Button = release.Button }, release),
		PressKeyDto press => (press, new ReleaseKeyDto { Key = press.Key }),
		ReleaseKeyDto release => (new PressKeyDto { Key = release.Key }, release),
		PressMouseButtonDto press => (press, new ReleaseMouseButtonDto { Button = press.Button }),
		ReleaseMouseButtonDto release => (new PressMouseButtonDto { Button = release.Button }, release),
		PressHatDto press => (press, new ReleaseHatDto { Output = press.Output, Hat = press.Hat, Direction = press.Direction }),
		ReleaseHatDto release => (new PressHatDto { Output = release.Output, Hat = release.Hat, Direction = release.Direction }, release),
		PressCustomDto press => (press, new ReleaseCustomDto { Type = press.Type, Package = press.Package, Values = press.Values }),
		ReleaseCustomDto release => (new PressCustomDto { Type = release.Type, Package = release.Package, Values = release.Values }, release),
		_ => null,
	};

	// RouteText.Step says the id of a mode, which the user never gave it.
	private static (string Word, string What) Words(ProfileDocument document, RouteText text, MacroActionDto action)
	{
		var layers = document.Layers.OrEmpty();
		return action switch
		{
			ActivateLayerDto activate => ("Enter mode", ModeTree.Name(layers, activate.Layer)),
			DeactivateLayerDto deactivate => ("Leave mode", ModeTree.Name(layers, deactivate.Layer)),
			CycleLayersActionDto { Layers: [var only] } => ("Switch mode", ModeTree.Name(layers, only)),
			CycleLayersActionDto cycle => ("Next mode of", string.Join(", ", cycle.Layers.OrEmpty().Select(id => ModeTree.Name(layers, id)))),
			MoveMouseDto move => ("Move mouse", StepNumbers.Distance(move.Dx, move.Dy)),
			MoveMouseToDto move => ("Move mouse to", StepNumbers.Place(move.X, move.Y)),
			_ => text.Step(action),
		};
	}
}
