using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;
using Setting = SharpSticks.Profiles.BuiltInSources.Settings;

namespace SharpSticks.ProfileEditor;

/// <summary>How far something goes, for a setting that is 1 from the center to an end. Said in percent of the whole travel.</summary>
public sealed record PartField(string Label, double Usual) : SettingField(Label)
{
	public override string? Say(JsonNode? value) => value switch
	{
		null => AxisModifierFields.OfTravel(Usual),
		JsonValue known when known.TryGetValue<double>(out var number) => AxisModifierFields.OfTravel(number),
		_ => null,
	};
}

/// <summary>Axes that another axis or two buttons move, and that stay where they are then, see <see cref="BuiltInSources.MovedAxis"/>.</summary>
internal static class MovedAxes
{
	public const string Text = "Axis that stays where it is…";
	public const string About = "moved by another axis or by two buttons, such as a throttle from a small stick";

	/// <summary>What somebody may look for.</summary>
	public static readonly ImmutableArray<string> Words = ["relative", "throttle", "speed", "rate"];

	/// <summary>Less than this between the ends is no travel.</summary>
	public const double Least = 0.05;

	public static readonly NumberField Start = new("At the start", null) { Empty = "the center" };
	public static readonly NumberField Lowest = new("Lowest", -1.0);
	public static readonly NumberField Highest = new("Highest", 1.0);
	public static readonly PartField Speed = new("Each second", 1.0);

	/// <summary>The field of a setting. Null for the axis and the buttons.</summary>
	public static SettingField? FieldOf(string setting) => setting switch
	{
		Setting.Start => Start,
		Setting.Min => Lowest,
		Setting.Max => Highest,
		Setting.PerSecond => Speed,
		_ => null,
	};

	/// <summary>What it is called without a name of its own.</summary>
	public static string Name(ProfileDocument document, ComputedSourceDto axis) => $"Axis {By(document, axis)}";

	/// <summary>"moved by Ministick Y".</summary>
	public static string By(ProfileDocument document, ComputedSourceDto axis) =>
		BuiltInSources.MovedBy(axis) is { } by && ComputedInputs.IdIn(by) is var id && (id is null || !ReferenceEquals(ComputedInputs.Find(document, id), axis)) ? $"moved by {new RouteText(document).Source(by).Name}" : "moved by buttons";

	public static double LowestOf(ComputedSourceDto axis) => States.Number(axis, Setting.Min) ?? -1.0;
	public static double HighestOf(ComputedSourceDto axis) => States.Number(axis, Setting.Max) ?? 1.0;
	public static double SpeedOf(ComputedSourceDto axis) => States.Number(axis, Setting.PerSecond) ?? 1.0;

	/// <summary>With another number. Where it starts stays between its ends.</summary>
	/// <param name="value">Null for the usual one.</param>
	public static ComputedSourceDto With(ComputedSourceDto axis, string setting, double? value)
	{
		var usual = setting switch { Setting.Min => -1.0, Setting.Max or Setting.PerSecond => 1.0, _ => (double?)null };
		axis = States.With(axis, setting, value is { } number && number != usual ? JsonValue.Create(number) : null);
		return setting is Setting.Min or Setting.Max && States.Number(axis, Setting.Start) is { } start && Math.Clamp(start, LowestOf(axis), HighestOf(axis)) is var kept && kept != start
			? States.With(axis, Setting.Start, JsonValue.Create(kept))
			: axis;
	}

	/// <summary>Moved by this axis, and no longer by buttons.</summary>
	public static ComputedSourceDto MovedBy(ComputedSourceDto axis, AxisSourceDto by) =>
		States.With(States.With(States.With(axis, Setting.More, null), Setting.Less, null), Setting.Axis, States.Node(by));

	/// <summary>Moved by these buttons, and no longer by an axis.</summary>
	public static ComputedSourceDto MovedBy(ComputedSourceDto axis, ButtonSourceDto more, ButtonSourceDto less) =>
		States.With(States.With(States.With(axis, Setting.Axis, null), Setting.More, States.Node(more)), Setting.Less, States.Node(less));

	/// <summary>The line in a list of inputs that makes a new one.</summary>
	public static PickerItem Item(Workspace work, Func<Picked<object>, PickerPage?> done) => new()
	{
		Text = Text, Sub = About, Words = Words, IsNew = true, Choose = () => Ask(work, done),
	};

	/// <summary>Asks what moves the new axis.</summary>
	public static PickerPage Ask(Workspace work, Func<Picked<object>, PickerPage?> done) => new()
	{
		Title = "What moves the axis?",
		IsFixed = true,
		Items =
		[
			new() { Text = "Another axis…", Sub = "the farther you push it, the faster this one moves", Choose = () => AskAxis(work, by => done(New(work, by.Apply, axis => MovedBy(axis, (AxisSourceDto)by.Value)))) },
			new() { Text = "Two buttons…", Sub = "one for up and one for down", Choose = () => AskButtons(work, (more, less) => done(New(work, document => less.Apply(more.Apply(document)), axis => MovedBy(axis, (ButtonSourceDto)more.Value, (ButtonSourceDto)less.Value)))) },
			PickerItem.Cancel,
		],
	};

	public static PickerPage AskAxis(Workspace work, Func<Picked<object>, PickerPage?> done) => PickerControls.Input(work, "Which axis moves it?", PickerControls.IsPosition, done);

	public static PickerPage AskButtons(Workspace work, Func<Picked<object>, Picked<object>, PickerPage?> done) =>
		AskButton(work, "Which button moves it up?", more => AskButton(work, "Which button moves it down?", less => done(more, less)));

	public static PickerPage AskButton(Workspace work, string title, Func<Picked<object>, PickerPage?> done) => PickerControls.Input(work, title, static control => control is ButtonSourceDto, done);

	private static Picked<object> New(Workspace work, Func<ProfileDocument, ProfileDocument> prepare, Func<ComputedSourceDto, ComputedSourceDto> with)
	{
		// What moves it can be new too, and then it takes an id of its own.
		var id = ModeEdits.NewId(prepare(work.Document), "cs");
		return new(new ComputedAxisSourceDto { Source = id }, document =>
		{
			document = prepare(document);
			return document with
			{
				Computed = (document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty).SetItem(id, with(new() { Type = BuiltInSources.MovedAxis, Settings = [] })),
			};
		});
	}
}
