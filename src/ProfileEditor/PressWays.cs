using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One of the ways a button can count, as the lists of the page have it.</summary>
/// <param name="How">Null for the usual one: on as long as the button is held.</param>
/// <param name="Name">As the list has it: "switched by a tap, or while held".</param>
/// <param name="Tip">What it means.</param>
public sealed record PressWay(PressHow? How, string Name, string Tip)
{
	/// <summary>Behind the name of a button: "Trigger, switched by a tap, or held" would be read as three things, so that one is shorter.</summary>
	public string Short { get; init; } = Name;

	/// <summary>In an expression: "is tapped".</summary>
	public string Is => $"is {Short}";

	/// <summary>In the lists of the page.</summary>
	public string Key => How?.ToString() ?? PressWays.Held;
}

/// <summary>When a button counts: as long as it is held, when it is tapped, held longer, pressed twice and so on. The same words in every place that has one.</summary>
public static class PressWays
{
	/// <summary>The list beside the input.</summary>
	public const string Label = "When";

	public const string Held = "held";

	public static readonly ImmutableArray<PressWay> All =
	[
		new(null, "held down", "On as long as the button is held."),
		new(PressHow.Tapped, "tapped", "The button is let go again soon. It is only known then, so it is on for a short moment."),
		new(PressHow.HeldFor, "held longer", "On from when the button has been held for the time, until it is let go."),
		new(PressHow.PressedTwice, "pressed twice", "The second press comes soon after the first one. On while the second one is held."),
		new(PressHow.PressedOnce, "pressed once", "Tapped, and no second press follows. It waits for that, so it comes later by that time."),
		new(PressHow.Toggled, "switched by each press", "The first press turns it on, the next one off."),
		new(PressHow.ToggledOrHeld, "switched by a tap, or while held", "On while the button is held. A tap leaves it on until the next press.") { Short = "switched by a tap or held" },
		new(PressHow.PressedWhile, "pressed while …", "Something else has to be true when the button is pressed, such as Shift. Then it is on until the button is let go, whatever happens to the other one.") { Short = "pressed while" },
	];

	/// <summary>The usual way where nothing stays on, such as for what goes to the next mode: there each press counts once.</summary>
	private static readonly ImmutableArray<PressWay> _OfEachPress = All.SetItem(0, new(null, "pressed", "Each press counts, however long the button is held."));

	/// <summary>The ways as a list has them.</summary>
	/// <param name="isEachPress">Only the press counts there, and not how long the button is held.</param>
	public static ImmutableArray<PressWay> Ways(bool isEachPress) => isEachPress ? _OfEachPress : All;

	public static PressWay Of(PressHow? how, bool isEachPress = false) => Ways(isEachPress).FirstOrDefault(way => way.How == how) ?? Ways(isEachPress)[0];

	/// <summary>Behind the name of a button: "Trigger, pressed twice", or "Trigger, pressed while Shift".</summary>
	public static string Text(ProfileDocument document, PressSourceDto press, int depth = 0) =>
		press.How != PressHow.PressedWhile ? Of(press.How).Short : $"{Of(press.How).Short} {(press.While is { } condition ? ExpressionText.Describe(document, condition, depth) : "…")}";

	/// <summary>The times that a button has itself, for where nothing else says them: ", 200 ms, pulse 80 ms". Empty for none.</summary>
	public static string Times(ProfileDocument document, ButtonSourceDto? source) =>
		source is null ? string.Empty : string.Concat(Expressions.Leaves(source).OfType<PressSourceDto>().Select(press => TimesOf(document, press)));

	private static string TimesOf(ProfileDocument document, PressSourceDto press)
	{
		var own = string.Concat(
			press.Ms is { } ms ? $", {DetailsText.Number(ms)} ms" : null,
			press.PulseMs is { } pulse ? $", pulse {DetailsText.Number(pulse)} ms" : null,
			press.Settings is { } id ? $", times “{NameOf(document, id)}”" : null,
			// Only in a file that somebody wrote by hand, and then it is a problem too.
			press is { How: not PressHow.PressedWhile, While: { } condition } ? $", while {ExpressionText.Describe(document, condition)}" : null);
		return $"{own}{Times(document, press.Source)}{Times(document, press.While)}";
	}

	internal static string NameOf(ProfileDocument document, string settings) => document.NamedSettings?.GetValueOrDefault(settings)?.Name ?? settings;

	/// <param name="key">See <see cref="PressWay.Key"/>.</param>
	public static PressHow? Read(string? key) => All.FirstOrDefault(way => way.Key == key)?.How;

	public static PressHow? HowOf(ButtonSourceDto? source) => (source as PressSourceDto)?.How;

	/// <summary>The button without its way.</summary>
	[return: NotNullIfNotNull(nameof(source))]
	public static ButtonSourceDto? Button(ButtonSourceDto? source) => source is PressSourceDto press ? press.Source : source;

	/// <summary>The control itself, whatever has to be done with it. Also takes an axis, and everything else stays as it is.</summary>
	public static object? Control(object? source)
	{
		while (source is PressSourceDto press)
		{
			source = press.Source;
		}

		return source;
	}

	/// <summary>The same button with another way. The times stay as far as the new way has them.</summary>
	/// <param name="how">Null for the button alone.</param>
	/// <param name="condition">What has to be true at the press, if that is the way.</param>
	public static ButtonSourceDto With(ButtonSourceDto source, PressHow? how, ButtonSourceDto? condition = null)
	{
		if (HowOf(source) == how)
		{
			return condition is null ? source : (PressSourceDto)source with { While = condition };
		}

		var button = Button(source);
		return how is not { } way ? button : new PressSourceDto
		{
			How = way, Source = button, While = condition,
			Ms = PressSourceDto.HasTime(way) ? (source as PressSourceDto)?.Ms : null,
			PulseMs = PressSourceDto.HasPulse(way) ? (source as PressSourceDto)?.PulseMs : null,
			Settings = PressSourceDto.HasTime(way) ? (source as PressSourceDto)?.Settings : null,
		};
	}

	/// <summary>Another button in the same place, which counts in the same way.</summary>
	/// <param name="before">What the place has. Null for nothing.</param>
	public static ButtonSourceDto Replaced(ButtonSourceDto? before, ButtonSourceDto chosen) =>
		before is PressSourceDto press && chosen is not (PressSourceDto or ExpressionSourceDto or LayerSourceDto) ? press with { Source = chosen } : chosen;

	/// <summary>A program or a state is hardly ever pressed in a certain way, so where there is little room the list isn't there for them.</summary>
	public static bool IsUsual(ButtonSourceDto source) => source is PressSourceDto || source is not (ComputedButtonSourceDto or ProcessSourceDto or ExpressionSourceDto or LayerSourceDto or IUnsupportedDto);

	/// <summary>What is read between the list and the time: "held longer than 300 ms".</summary>
	public static string TimeWord(PressHow how) => how switch
	{
		PressHow.HeldFor => "than",
		PressHow.PressedOnce => "waits",
		PressHow.ToggledOrHeld => "tap within",
		_ => "within",
	};

	public static string TimeTip(PressHow how) => how switch
	{
		PressHow.Tapped => "How long a tap may last at most. Empty is the usual time.",
		PressHow.HeldFor => "How long it has to be held. Empty is the usual time.",
		PressHow.PressedTwice => "How soon the second press has to follow. Empty is the usual time.",
		PressHow.PressedOnce => "How long it waits for a second press. Empty is the usual time.",
		_ => "A press that is let go within this time is a tap, and leaves it on. Empty is the usual time.",
	};

	public const string PulseTip = "How long it is on then. A game can miss one that is too short. Empty is the usual time.";

	/// <summary>What a route with such an input does to its output.</summary>
	public static string OfOutput(PressHow? how) => how switch
	{
		PressHow.Tapped => "A tap of the input presses the output for a moment.",
		PressHow.HeldFor => "The output is pressed when the input has been held for the time, until it is let go.",
		PressHow.PressedTwice => "The second press of the input presses the output, for as long as it is held.",
		PressHow.PressedOnce => "A tap of the input presses the output for a moment, if no second press follows.",
		PressHow.PressedWhile => "The output is pressed as long as the input is, if the condition is met when it is pressed.",
		PressHow.Toggled => "One press of the input presses the output, the next one releases it.",
		PressHow.ToggledOrHeld => "The output is pressed as long as the input is. After a tap it stays pressed until the next press.",
		_ => "The output is pressed as long as the input is.",
	};

	/// <summary>The time that counts without an own one.</summary>
	//TODO: that of the mode, the profile or this PC, as soon as the page knows them.
	public static double? UsualMs(PressHow how) => how switch
	{
		PressHow.Tapped => PressState.TimeOf(PressKind.Tapped, _Usual),
		PressHow.HeldFor => PressState.TimeOf(PressKind.HeldFor, _Usual),
		PressHow.PressedTwice => PressState.TimeOf(PressKind.PressedTwice, _Usual),
		PressHow.PressedOnce => PressState.TimeOf(PressKind.PressedOnce, _Usual),
		PressHow.ToggledOrHeld => PressState.TimeOf(PressKind.ToggledOrHeld, _Usual),
		_ => null,
	};

	public static double UsualPulseMs => _Usual.PulseMs;

	private static readonly TapTimes _Usual = new();

	/// <summary>The id of the field for the time, by that of the list.</summary>
	public static string TimeId(string list) => $"{list}-ms";

	public static string PulseId(string list) => $"{list}-pulse";

	/// <summary>The button that shows what has to be true at the press.</summary>
	public static string WhileId(string list) => $"{list}-while";

	/// <summary>The field for a setting of a <see cref="PressSourceDto"/>, by the id of the list. Null for the button in it.</summary>
	/// <param name="list">The id of the list.</param>
	/// <param name="path">What the path of a problem has behind the button, or more of it.</param>
	public static string? FieldOf(string list, IEnumerable<string> path) => path.ToArray() is var names && names.Contains("while") ? WhileId(list) : names.LastOrDefault() switch
	{
		"how" or "settings" => list,
		"ms" => TimeId(list),
		"pulseMs" => PulseId(list),
		_ => null,
	};
}
