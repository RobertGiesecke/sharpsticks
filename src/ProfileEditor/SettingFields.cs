using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Config;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;
using StateSetting = SharpSticks.Profiles.BuiltInSources.Settings;

namespace SharpSticks.ProfileEditor;

/// <summary>Which numbers of a value are which places on the axis that is made from it.</summary>
public sealed record PointsField(string Label) : SettingField(Label)
{
	public override string? Say(JsonNode? value) => value is not JsonArray points ? null
		: string.Join(", ", points.Select(static point => point is JsonObject known && Of(known, StateSetting.At) is { } at && Of(known, StateSetting.Number) is { } number ? $"{DetailsText.Short(at)} at {DetailsText.Short(number)}" : "?"));

	private static double? Of(JsonObject point, string name) => point[name] is JsonValue value && value.TryGetValue<double>(out var number) ? number : null;
}

/// <summary>A setting with a text for its value.</summary>
/// <param name="Empty">What it is while the profile says nothing.</param>
public sealed record TextField(string Label, string Empty) : SettingField(Label)
{
	public override string? Say(JsonNode? value) => value switch
	{
		null => Empty,
		JsonValue known when known.TryGetValue<string>(out var text) => text,
		_ => null,
	};
}

/// <summary>A select for a setting that is on or off in the file.</summary>
public sealed record SwitchField(string Label, bool Usual, string On, string Off) : SettingField(Label)
{
	public string Text(bool? value) => value ?? Usual ? On : Off;

	public override string? Say(JsonNode? value) => value switch
	{
		null => Text(null),
		JsonValue known when known.TryGetValue<bool>(out var isOn) => Text(isOn),
		_ => null,
	};
}

/// <summary>A select for a setting whose choices are texts in the file.</summary>
/// <param name="Choices">In the order of the select.</param>
public sealed record OptionField(string Label, ImmutableArray<(string Value, string Text)> Choices) : SettingField(Label)
{
	public override string? Say(JsonNode? value) =>
		value is JsonValue known && known.TryGetValue<string>(out var name) ? Choices.FirstOrDefault(choice => choice.Value == name).Text : null;
}

/// <summary>A setting that only the item it is in can say, such as an input by the name that the user gave it.</summary>
public abstract record ItemField(string Label) : SettingField(Label)
{
	public override string? Say(JsonNode? value) => null;

	/// <param name="document">For the names in it.</param>
	/// <param name="item">What has the setting, in the same state of the profile.</param>
	public abstract string? Say(ProfileDocument document, object item);
}

public sealed record ItemField<T>(string Label, Func<ProfileDocument, T, string?> Words) : ItemField(Label)
	where T : class
{
	public override string? Say(ProfileDocument document, object item) => item is T known ? Words(document, known) : null;
}

/// <summary>A setting in a profile with its field, and what has it.</summary>
/// <param name="Path">Where the thing is that the field is about. Shorter than that of the setting if this is only a part of it.</param>
public readonly record struct FoundField(SettingField Field, object Item, ImmutableArray<string> Path)
{
	public string? Say(ProfileDocument document, JsonNode? value) => Field is ItemField field ? field.Say(document, Item) : Field.Say(value);
}

/// <summary>What the fields of the page are called, their choices, and what they are while the profile says nothing.</summary>
public static class SettingFields
{
	private static readonly BlendedAxisCurve _UsualBlend = new() { NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve(), ModifierAxes = [] };

	// ---- Curves and what else a value goes through ------------------------------------------------

	public static readonly NumberField Max = new("Max", 1.0);
	public static readonly NumberField Exponent = new("Exponent", 1.0);
	public static readonly NumberField LinearShare = new("Linear share", 0.0);
	public static readonly NumberField Saturation = new("Saturation", 1.0);
	public static readonly NumberField Scale = new("Scale", 1.0);
	public static readonly NumberField Offset = new("Offset", 0.0);
	public const string WhileHeld = "While held";
	public const string WhileNotHeld = "While not held";
	public static readonly NumberField ShareAtRest = new("Share at rest", _UsualBlend.FactorLow);
	public static readonly NumberField ShareWhenPulled = new("Share when pulled", _UsualBlend.FactorHigh);
	public static readonly NumberField AtRestUpTo = new("At rest up to", _UsualBlend.RestThreshold);
	public static readonly NumberField FadeTime = new("Fade time, ms", null) { Empty = "never" };
	public const string LeverCurve = "Lever curve";

	// ---- Inputs ----------------------------------------------------------------------------------

	public static readonly NumberField Deadzone = new("Deadzone", 0.0);
	public static readonly FlagField Invert = new("Invert", false);
	public static readonly ChoiceField<AxisMode> Range = new("Range", AxisMode.Signed, [(AxisMode.Signed, "−1 to 1"), (AxisMode.Unsigned, "0 to 1")]);

	/// <summary>The range of an axis that is read from the end where it rests.</summary>
	public const string RangeOfAxis = "0 to 1, from the axis";

	public static readonly NumberField CountsForFull = new("Counts for full", MouseAxisBinding.DefaultCountsPerUnit);
	public static readonly ChoiceField<MouseAxisMode> MouseGives = new("Mouse gives", MouseAxisMode.VirtualStick, [(MouseAxisMode.VirtualStick, "A stick position"), (MouseAxisMode.Delta, "Its movement")]);
	public const string CenterWith = "Center with";

	// ---- Routes ----------------------------------------------------------------------------------

	/// <summary>The speed at full output, in pixels per second.</summary>
	public const double MousePixels = 1000.0;

	/// <summary>The speed at full output, in notches per second.</summary>
	public const double ScrollNotches = 10.0;

	public static readonly NumberField MouseSpeed = new("Sensitivity", MousePixels);
	public static readonly NumberField ScrollSpeed = new("Sensitivity", ScrollNotches);
	public const string FineSteps = "Fine steps";
	public const string NotchesPerPress = "Notches per press";

	/// <summary>The same in a step, which no press belongs to.</summary>
	public const string NotchesOfStep = "Notches";

	public static readonly ChoiceField<MergeMode> Combine = new("Combine", MergeMode.Sum, [..Enum.GetValues<MergeMode>().Select(static mode => (mode, mode switch
	{
		MergeMode.FartherFromCenter => "Farther from center",
		MergeMode.CloserToCenter => "Closer to center",
		_ => mode.ToString(),
	}))]);

	public static readonly NumberField FineShare = new("Fine share", RouteKinds.FineScale);
	public static readonly NumberField FineDeadzone = new("Fine deadzone", 0.0);
	public static readonly NumberField Hysteresis = new("Hysteresis", RouteKinds.Hysteresis);
	public static readonly NumberField LeverFrom = new("Lever from", RouteKinds.SwitchThreshold);
	public static readonly ChoiceField<FineAxisOverflow> Overflow = new(RouteKinds.OverflowLabel, FineAxisOptions.DefaultOverflow,
		[..Enum.GetValues<FineAxisOverflow>().OrderBy(static known => known != FineAxisOptions.DefaultOverflow).Select(static choice => (choice, RouteKinds.Name(choice)))]);

	public static readonly NumberField SplitAt = new("Split at", null) { Empty = "the center" };
	public static readonly NumberField SplitGap = new("Gap around the split", 0.0);
	public static readonly ChoiceField<SplitTravel> HalfMoves = new("Each output moves", SplitTravel.Whole, [(SplitTravel.Whole, "Over its whole travel"), (SplitTravel.FromCenter, "From its center")]);

	public static readonly FlagField BackToLowest = new("Back to lowest while the input is at its lowest", false);
	public static readonly FlagField NeverAgainst = new("Never push against the way the input moved", false);

	public static readonly TextField Repeat = new("Run the steps", "Once");
	public static readonly NumberField Times = new("Times", null) { Empty = "not set" };
	public static readonly NumberField RepeatPause = new("Pause between, ms", null) { Empty = Follows };
	public static readonly FlagField OthersWait = new("Other macros wait until this one is done", false);
	public static readonly NumberField StartOverAfter = new("Start over after, ms", null) { Empty = "never" };
	public static readonly NumberField MoveTo = new("To", null);
	public static readonly NumberField MoveOver = new("Over, ms", null) { Empty = "at once" };
	public static readonly NumberField Volume = new("Volume, %", 100.0);
	public static readonly FlagField WaitForEnd = new("Wait for the end", false);
	public static readonly TextField Voice = new("Voice", "The usual one");
	public static readonly NumberField SpeechSpeed = new("Speed", 1.0);
	public static readonly TextField Arguments = new("Arguments", "none");
	public static readonly TextField WorkingFolder = new("Start in", "the folder of the program");
	public static readonly NumberField MouseWay = new("Direction, °", null);
	public static readonly NumberField MousePace = new("Pixels per second", null);

	public static readonly ChoiceField<MacroReentry> PressedAgain = new("Pressed again while it runs", MacroReentry.QueueUntilDone, [..MacroAgain.Choices.Select(static choice => (choice.Value, choice.Text))]);

	// ---- Zones and states ------------------------------------------------------------------------

	public static readonly NumberField From = new("From", null);
	public static readonly NumberField To = new("To", null);
	public static readonly NumberField Margin = new("Margin", null) { Empty = Follows };
	public static readonly ItemField<ZoneDto> ButtonIs = new("Button is", static (_, zone) => ZoneHow.Text(zone));
	public static readonly NumberField Tap = new("Tap, ms", null) { Empty = Follows };
	public static readonly FlagField ListAsState = new("List as a state", true);
	public static readonly FlagField UpperEdge = new("Includes upper edge", true);
	public const string ZoneName = "Name";
	public static readonly TextField StateProgram = new("Program", "none");
	public static readonly OptionField ProgramWhen = new("True", [(StateSetting.Focused, "while it is in front"), (StateSetting.Running, "while it runs")]);
	public static readonly PointsField AxisPoints = new("Points");
	public static readonly SmoothingField AxisSmoothing = new(SmoothingFields.Name);
	public static readonly OptionField ButtonHow = new(PressWays.Label, [(StateSetting.Toggle, PressWays.Of(PressHow.Toggled).Name), (StateSetting.Held, PressWays.Of(null).Name)]);
	public static readonly NumberField PressTime = new("Time, ms", null) { Empty = Follows };
	public static readonly NumberField PressPulse = new("Pulse, ms", null) { Empty = Follows };

	/// <summary>Which named settings a place uses.</summary>
	public const string NamedSettings = "Settings";

	/// <summary>In place of a value that a place doesn't have itself, because it follows those that are set once.</summary>
	internal const string Follows = "the default";

	/// <summary>What the page calls the named settings of a place.</summary>
	/// <param name="id">As the place has it.</param>
	internal static string NamedOf(ProfileDocument document, string? id) => id is null ? "the defaults" : SharedSettingLevels.NameOf(document, id);

	// ---- Modes -----------------------------------------------------------------------------------

	public static readonly FlagField HideSameInput = new("Hide inherited routes that use the same input", true);
	public static readonly FlagField HideSameOutput = new("Hide inherited routes that use the same output", false);
	public static readonly FlagField TakesOverNothing = new("Use no routes of the parent", false);
	public static readonly SwitchField Active = new("Active", false, "unless", "while");

	// ---- Devices, outputs and extensions ---------------------------------------------------------

	public static readonly TextField InstanceId = new("Instance ID", Unknown);
	public static readonly TextField ProductId = new("Product ID", Unknown);
	public static readonly TextField EventFile = new("Event file", Unknown);
	public static readonly TextField Instance = new("Instance", Unknown);

	/// <summary>What Linux has in the place of <see cref="Instance"/>.</summary>
	public const string UniqueId = "Unique ID";

	public static readonly NumberField Buttons = new("Buttons", null) { Empty = Unknown };
	public static readonly NumberField Hats = new("Hats", null) { Empty = Unknown };
	public const string Axes = "Axes";
	public static readonly ChoiceField<GroupShownAs> ShowAs = new("Show as", GroupShownAs.Part, [(GroupShownAs.Part, "Its part"), (GroupShownAs.Input, "What the device says")]);
	public static readonly SwitchField ExtensionFor = new("For", false, "All profiles", "This profile");
	public const string Version = "Version";

	private const string Unknown = "not set";
	private const string NotNamed = "not named";

	private static readonly TextField _Name = new(ZoneName, NotNamed);
	private static readonly TextField _Package = new("From", "your own code");

	private static readonly Dictionary<(Type Item, string Setting), SettingField> _All = Table();

	/// <summary>
	/// What together is one thing for the user, with one field: the device and the axis of an input. The setting is called what
	/// that thing is called where it stands.
	/// </summary>
	private static readonly HashSet<(Type Item, string Setting)> _Parts =
	[
		Key<GroupSourceDto>(nameof(GroupSourceDto.Of)), Key<GroupSourceDto>(nameof(GroupSourceDto.Parts)), Key<NotSourceDto>(nameof(NotSourceDto.Source)), Key<LayerSourceDto>(nameof(LayerSourceDto.Layer)),
		Key<CompareSourceDto>(nameof(CompareSourceDto.Value)), Key<CompareSourceDto>(nameof(CompareSourceDto.Sign)), Key<CompareSourceDto>(nameof(CompareSourceDto.Number)), Key<CompareSourceDto>(nameof(CompareSourceDto.Other)),
		Key<RangeSourceDto>(nameof(RangeSourceDto.Value)), Key<RangeSourceDto>(nameof(RangeSourceDto.Lower)), Key<RangeSourceDto>(nameof(RangeSourceDto.Upper)),
		Key<RangeLimitDto>(nameof(RangeLimitDto.Number)), Key<RangeLimitDto>(nameof(RangeLimitDto.Other)), Key<RangeLimitDto>(nameof(RangeLimitDto.IsIncluded)),
		Key<DeviceAxisSourceDto>(nameof(DeviceAxisSourceDto.Device)), Key<DeviceAxisSourceDto>(nameof(DeviceAxisSourceDto.Axis)),
		Key<MouseAxisSourceDto>(nameof(MouseAxisSourceDto.Axis)), Key<ComputedAxisSourceDto>(nameof(ComputedAxisSourceDto.Source)),
		Key<UnsupportedAxisSourceDto>(nameof(UnsupportedAxisSourceDto.Description)),
		Key<DeviceButtonSourceDto>(nameof(DeviceButtonSourceDto.Device)), Key<DeviceButtonSourceDto>(nameof(DeviceButtonSourceDto.Button)),
		Key<HatSourceDto>(nameof(HatSourceDto.Device)), Key<HatSourceDto>(nameof(HatSourceDto.Hat)), Key<HatSourceDto>(nameof(HatSourceDto.Direction)),
		Key<KeySourceDto>(nameof(KeySourceDto.Key)), Key<MouseButtonSourceDto>(nameof(MouseButtonSourceDto.Button)),
		Key<ProcessSourceDto>(nameof(ProcessSourceDto.Program)), Key<ProcessSourceDto>(nameof(ProcessSourceDto.Condition)),
		Key<ComputedButtonSourceDto>(nameof(ComputedButtonSourceDto.Source)), Key<UnsupportedButtonSourceDto>(nameof(UnsupportedButtonSourceDto.Description)),
		Key<AxisTargetDto>(nameof(AxisTargetDto.Output)), Key<AxisTargetDto>(nameof(AxisTargetDto.Axis)),
		Key<OutputButtonTargetDto>(nameof(OutputButtonTargetDto.Output)), Key<OutputButtonTargetDto>(nameof(OutputButtonTargetDto.Button)),
		Key<OutputHatTargetDto>(nameof(OutputHatTargetDto.Output)), Key<OutputHatTargetDto>(nameof(OutputHatTargetDto.Hat)), Key<OutputHatTargetDto>(nameof(OutputHatTargetDto.Direction)),
		Key<KeyTargetDto>(nameof(KeyTargetDto.Key)), Key<MouseButtonTargetDto>(nameof(MouseButtonTargetDto.Button)),
		Key<ScrollTargetDto>(nameof(ScrollTargetDto.Direction)), Key<CustomButtonTargetDto>(nameof(CustomButtonTargetDto.Type)), Key<CustomButtonTargetDto>(nameof(CustomButtonTargetDto.Package)), Key<UnsupportedButtonTargetDto>(nameof(UnsupportedButtonTargetDto.Description)),
		Key<CurveReferenceDto>(nameof(CurveReferenceDto.Curve)),
		Key<PressSourceDto>(nameof(PressSourceDto.How)), Key<PressSourceDto>(nameof(PressSourceDto.Source)), Key<PressSourceDto>(nameof(PressSourceDto.While)),
		Key<OutputHatTargetDto>(nameof(OutputHatTargetDto.Output)), Key<OutputHatTargetDto>(nameof(OutputHatTargetDto.Hat)), Key<OutputHatTargetDto>(nameof(OutputHatTargetDto.Direction)),
		Key<MouseMoveTargetDto>(nameof(MouseMoveTargetDto.Direction)),
	];

	private static Dictionary<(Type, string), SettingField> Table()
	{
		var all = new Dictionary<(Type, string), SettingField>();
		Add<RouteDto>(nameof(RouteDto.Layer), new ItemField<RouteDto>("Mode", static (document, route) => new RouteText(document).Mode(route.Layer)));
		Add<RouteDto>(nameof(RouteDto.Replaces), new ItemField<RouteDto>("Overrides", static (document, route) => RoutesOf(document, route.Replaces)));

		Add<ButtonRouteDto>(nameof(ButtonRouteDto.Source), new ItemField<ButtonRouteDto>("Input", static (document, route) => Name(document, route.Source)));
		Add<ButtonRouteDto>(nameof(ButtonRouteDto.Target), new ItemField<ButtonRouteDto>("Output", static (document, route) => Name(document, route.Target)));
		Add<MacroRouteDto>(nameof(MacroRouteDto.Name), _Name);
		Add<MacroRouteDto>(nameof(MacroRouteDto.Source), new ItemField<MacroRouteDto>("Input", static (document, route) => Name(document, route.Source)));
		Add<MacroRouteDto>(nameof(MacroRouteDto.Reentry), PressedAgain);
		Add<MacroRouteDto>(nameof(MacroRouteDto.Repeat), new ItemField<MacroRouteDto>(Repeat.Label, static (_, route) => MacroRepeats.Text(route.Repeat?.How)));
		Add<MacroRouteDto>(nameof(MacroRouteDto.OthersWait), OthersWait);
		Add<MacroRepeatDto>(nameof(MacroRepeatDto.How), new ItemField<MacroRepeatDto>(Repeat.Label, static (_, repeat) => MacroRepeats.Text(repeat.How)));
		Add<MacroRepeatDto>(nameof(MacroRepeatDto.Times), Times);
		Add<MacroRepeatDto>(nameof(MacroRepeatDto.PauseMs), RepeatPause);
		Add<MacroRepeatDto>(nameof(MacroRepeatDto.Settings), new ItemField<MacroRepeatDto>(NamedSettings, static (document, repeat) => NamedOf(document, repeat.Settings)));
		Add<WaitHeldDto>(nameof(WaitHeldDto.Settings), new ItemField<WaitHeldDto>(NamedSettings, static (document, held) => NamedOf(document, held.Settings)));
		Add<WaitForPressDto>(nameof(WaitForPressDto.StartOverAfterMs), StartOverAfter);
		Add<MoveAxisDto>(nameof(MoveAxisDto.Output), new ItemField<MoveAxisDto>("Axis", static (document, move) => Name(document, new AxisTargetDto { Output = move.Output, Axis = move.Axis })));
		Add<MoveAxisDto>(nameof(MoveAxisDto.Axis), new ItemField<MoveAxisDto>("Axis", static (document, move) => Name(document, new AxisTargetDto { Output = move.Output, Axis = move.Axis })));
		Add<MoveAxisDto>(nameof(MoveAxisDto.To), MoveTo);
		Add<MoveAxisDto>(nameof(MoveAxisDto.OverMs), MoveOver);
		Add<PlaySoundDto>(nameof(PlaySoundDto.File), new TextField("Sound", NotNamed));
		Add<PlaySoundDto>(nameof(PlaySoundDto.Volume), new ItemField<PlaySoundDto>("Volume", static (_, sound) => string.Create(CultureInfo.InvariantCulture, $"{(sound.Volume ?? 1.0) * 100.0:0.##} %")));
		Add<PlaySoundDto>(nameof(PlaySoundDto.WaitForEnd), WaitForEnd);
		Add<SayDto>(nameof(SayDto.Text), new TextField("Text", "the name of the mode"));
		Add<SayDto>(nameof(SayDto.Voice), Voice);
		Add<SayDto>(nameof(SayDto.Speed), SpeechSpeed);
		Add<SayDto>(nameof(SayDto.WaitForEnd), WaitForEnd);
		Add<StartProgramDto>(nameof(StartProgramDto.Program), new TextField("Program", NotNamed));
		Add<StartProgramDto>(nameof(StartProgramDto.Arguments), Arguments);
		Add<StartProgramDto>(nameof(StartProgramDto.WorkingFolder), WorkingFolder);
		Add<StartProfileDto>(nameof(StartProfileDto.Profile), new ItemField<StartProfileDto>("Profile", static (_, start) => ProfileNames.Current.Of(start.Profile)));
		Add<MouseMoveTargetDto>(nameof(MouseMoveTargetDto.Speed), MousePace);

		Add<PressSourceDto>(nameof(PressSourceDto.Ms), PressTime);
		Add<PressSourceDto>(nameof(PressSourceDto.PulseMs), PressPulse);
		Add<PressSourceDto>(nameof(PressSourceDto.Settings), new ItemField<PressSourceDto>(NamedSettings, static (document, press) => NamedOf(document, press.Settings)));

		Add<AxisRouteDto>(nameof(AxisRouteDto.Source), new ItemField<AxisRouteDto>("Input", static (document, route) => Name(document, route.Source)));
		Add<AxisRouteDto>(nameof(AxisRouteDto.Target), new ItemField<AxisRouteDto>("Output", static (document, route) => Name(document, route.Target)));
		Add<AxisRouteDto>(nameof(AxisRouteDto.Scale), Scale);
		Add<AxisRouteDto>(nameof(AxisRouteDto.Offset), Offset);
		Add<AxisRouteDto>(nameof(AxisRouteDto.Modifier), new ItemField<AxisRouteDto>("Modifier", static (document, route) => Name(document, route.Modifier)));

		Add<AxisToMouseRouteDto>(nameof(AxisToMouseRouteDto.Source), new ItemField<AxisToMouseRouteDto>("Input", static (document, route) => Name(document, route.Source)));
		Add<AxisToMouseRouteDto>(nameof(AxisToMouseRouteDto.Direction), new ItemField<AxisToMouseRouteDto>("Output", static (document, route) => new RouteText(document).Line(route).Output.Full));
		Add<AxisToMouseRouteDto>(nameof(AxisToMouseRouteDto.Sensitivity), MouseSpeed);
		Add<AxisToMouseRouteDto>(nameof(AxisToMouseRouteDto.Modifier), new ItemField<AxisToMouseRouteDto>("Modifier", static (document, route) => Name(document, route.Modifier)));

		Add<AxisToScrollRouteDto>(nameof(AxisToScrollRouteDto.Source), new ItemField<AxisToScrollRouteDto>("Input", static (document, route) => Name(document, route.Source)));
		Add<AxisToScrollRouteDto>(nameof(AxisToScrollRouteDto.Axis), new ItemField<AxisToScrollRouteDto>("Output", static (document, route) => new RouteText(document).Line(route).Output.Full));
		Add<AxisToScrollRouteDto>(nameof(AxisToScrollRouteDto.Sensitivity), ScrollSpeed);
		Add<AxisToScrollRouteDto>(nameof(AxisToScrollRouteDto.Unit), new ItemField<AxisToScrollRouteDto>(FineSteps, static (_, route) => route.Unit == MouseScrollUnit.HighResolution ? "on" : "off"));
		Add<AxisToScrollRouteDto>(nameof(AxisToScrollRouteDto.Modifier), new ItemField<AxisToScrollRouteDto>("Modifier", static (document, route) => Name(document, route.Modifier)));

		Add<MergedAxisRouteDto>(nameof(MergedAxisRouteDto.Mode), Combine);
		Add<MergedAxisRouteDto>(nameof(MergedAxisRouteDto.Target), new ItemField<MergedAxisRouteDto>("Output", static (document, route) => Name(document, route.Target)));
		Add<MergedAxisRouteDto>(nameof(MergedAxisRouteDto.Modifier), new ItemField<MergedAxisRouteDto>("Comes out, curve", static (document, route) => Name(document, route.Modifier)));
		Add<MergedInputDto>(nameof(MergedInputDto.Source), new ItemField<MergedInputDto>("Input", static (document, input) => Name(document, input.Source)));
		Add<MergedInputDto>(nameof(MergedInputDto.Scale), Scale);
		Add<MergedInputDto>(nameof(MergedInputDto.Offset), Offset);
		Add<MergedInputDto>(nameof(MergedInputDto.Modifier), new ItemField<MergedInputDto>("Curve", static (document, input) => Name(document, input.Modifier)));

		Add<FineAxisRouteDto>(nameof(FineAxisRouteDto.Source), new ItemField<FineAxisRouteDto>("Input", static (document, route) => Name(document, route.Source)));
		Add<FineAxisRouteDto>(nameof(FineAxisRouteDto.Coarse), new ItemField<FineAxisRouteDto>("Coarse", static (document, route) => Name(document, route.Coarse)));
		Add<FineAxisRouteDto>(nameof(FineAxisRouteDto.Fine), new ItemField<FineAxisRouteDto>("Fine", static (document, route) => Name(document, route.Fine)));
		Add<FineAxisRouteDto>(nameof(FineAxisRouteDto.FineScale), FineShare);
		Add<FineAxisRouteDto>(nameof(FineAxisRouteDto.FineDeadzone), FineDeadzone);
		Add<FineAxisRouteDto>(nameof(FineAxisRouteDto.Hysteresis), Hysteresis);
		Add<FineAxisRouteDto>(nameof(FineAxisRouteDto.SwitchThreshold), LeverFrom);
		Add<FineAxisRouteDto>(nameof(FineAxisRouteDto.Overflow), Overflow);
		Add<FineAxisRouteDto>(nameof(FineAxisRouteDto.SwitchAxes), new ItemField<FineAxisRouteDto>(Lever, static (document, route) => Levers(document, route.SwitchAxes)));
		Add<FineAxisRouteDto>(nameof(FineAxisRouteDto.Scale), Scale);
		Add<FineAxisRouteDto>(nameof(FineAxisRouteDto.Offset), Offset);
		Add<FineAxisRouteDto>(nameof(FineAxisRouteDto.Modifier), new ItemField<FineAxisRouteDto>("Curve", static (document, route) => Name(document, route.Modifier)));

		Add<AbsoluteRelativeRouteDto>(nameof(AbsoluteRelativeRouteDto.Source), new ItemField<AbsoluteRelativeRouteDto>("Input", static (document, route) => Name(document, route.Source)));
		Add<AbsoluteRelativeRouteDto>(nameof(AbsoluteRelativeRouteDto.Increase), new ItemField<AbsoluteRelativeRouteDto>("Increase", static (document, route) => Name(document, route.Increase)));
		Add<AbsoluteRelativeRouteDto>(nameof(AbsoluteRelativeRouteDto.Decrease), new ItemField<AbsoluteRelativeRouteDto>("Decrease", static (document, route) => Name(document, route.Decrease)));
		Add<AbsoluteRelativeRouteDto>(nameof(AbsoluteRelativeRouteDto.ResetWhileInputAtMinimum), BackToLowest);
		Add<AbsoluteRelativeRouteDto>(nameof(AbsoluteRelativeRouteDto.SuppressOpposingPulseUntilSourceReverses), NeverAgainst);
		foreach (var field in RelativeFields.All)
		{
			all.Add((typeof(AbsoluteRelativeRouteDto), field.Name), new NumberField(field.Label, field.Usual));
		}

		Add<SplitAxisRouteDto>(nameof(SplitAxisRouteDto.Source), new ItemField<SplitAxisRouteDto>("Input", static (document, route) => Name(document, route.Source)));
		Add<SplitAxisRouteDto>(nameof(SplitAxisRouteDto.SplitAt), SplitAt);
		Add<SplitAxisRouteDto>(nameof(SplitAxisRouteDto.Gap), SplitGap);
		Add<SplitAxisRouteDto>(nameof(SplitAxisRouteDto.Travel), HalfMoves);
		Add<SplitHalfDto>(nameof(SplitHalfDto.Target), new ItemField<SplitHalfDto>("Output", static (document, half) => half.Target is { } target ? Name(document, target) : RouteText.NoOutput));
		Add<SplitHalfDto>(nameof(SplitHalfDto.Invert), Invert);
		Add<SplitHalfDto>(nameof(SplitHalfDto.Modifier), new ItemField<SplitHalfDto>("Modifier", static (document, half) => Name(document, half.Modifier)));

		Add<ZonesRouteDto>(nameof(ZonesRouteDto.Source), new ItemField<ZonesRouteDto>("Input", static (document, route) => Name(document, route.Source)));
		Add<ZoneDto>(nameof(ZoneDto.Name), _Name);
		Add<ZoneDto>(nameof(ZoneDto.PulseMs), Tap);
		Add<ZoneDto>(nameof(ZoneDto.IncludeMax), UpperEdge);
		Add<ZoneDto>(nameof(ZoneDto.Settings), new ItemField<ZoneDto>(NamedSettings, static (document, zone) => NamedOf(document, zone.Settings)));
		Add<ZoneDto>(nameof(ZoneDto.Min), From);
		Add<ZoneDto>(nameof(ZoneDto.Max), To);
		Add<ZoneDto>(nameof(ZoneDto.Mode), ButtonIs);
		Add<ZoneDto>(nameof(ZoneDto.Inverted), ButtonIs);
		Add<ZoneDto>(nameof(ZoneDto.From), ZoneFrom.Field);
		Add<ZoneDto>(nameof(ZoneDto.Target), new ItemField<ZoneDto>("Output", static (document, zone) => zone.Target is { } target ? Name(document, target) : RouteText.NoOutput));
		Add<ZoneDto>(nameof(ZoneDto.State), new ItemField<ZoneDto>("State", static (document, zone) => zone.State is null ? "none" : States.Find(document, zone.State) is { } state ? States.Name(document, state) : "missing"));

		Add<DeviceAxisSourceDto>(nameof(DeviceAxisSourceDto.Mode), Range);
		Add<DeviceAxisSourceDto>(nameof(DeviceAxisSourceDto.Deadzone), Deadzone);
		Add<DeviceAxisSourceDto>(nameof(DeviceAxisSourceDto.Invert), Invert);
		Add<ComputedAxisSourceDto>(nameof(ComputedAxisSourceDto.Deadzone), Deadzone);
		Add<ComputedAxisSourceDto>(nameof(ComputedAxisSourceDto.Invert), Invert);
		Add<MouseAxisSourceDto>(nameof(MouseAxisSourceDto.Invert), Invert);
		Add<MouseAxisSourceDto>(nameof(MouseAxisSourceDto.Mode), MouseGives);
		Add<MouseAxisSourceDto>(nameof(MouseAxisSourceDto.CountsPerUnit), CountsForFull);
		Add<MouseAxisSourceDto>(nameof(MouseAxisSourceDto.Recenter), new ItemField<MouseAxisSourceDto>(CenterWith, static (document, mouse) => mouse.Recenter is { } button ? Name(document, button) : "none"));
		Add<ScrollTargetDto>(nameof(ScrollTargetDto.Amount), new ItemField<ScrollTargetDto>(NotchesPerPress, static (_, scroll) => Notches(scroll)));
		Add<ScrollTargetDto>(nameof(ScrollTargetDto.Unit), new ItemField<ScrollTargetDto>(NotchesPerPress, static (_, scroll) => Notches(scroll)));

		Add<ModifierDto>(nameof(ModifierDto.Name), _Name);
		Add<CurveDto>(nameof(CurveDto.Max), Max);
		Add<CurveDto>(nameof(CurveDto.Exponent), Exponent);
		Add<CurveDto>(nameof(CurveDto.LinearShare), LinearShare);
		Add<CurveDto>(nameof(CurveDto.Saturation), Saturation);
		// Where it isn't a part of something else: a shared one that only leads to another.
		Add<CurveReferenceDto>(nameof(CurveReferenceDto.Curve), new ItemField<CurveReferenceDto>("Curve", static (document, shared) => Name(document, shared)));
		Add<BlendedCurveDto>(nameof(BlendedCurveDto.Normal), new ItemField<BlendedCurveDto>("Normal", static (document, blend) => Name(document, blend.Normal)));
		Add<BlendedCurveDto>(nameof(BlendedCurveDto.Precision), new ItemField<BlendedCurveDto>("Precision", static (document, blend) => Name(document, blend.Precision)));
		Add<BlendedCurveDto>(nameof(BlendedCurveDto.Factors), new ItemField<BlendedCurveDto>(Lever, static (document, blend) => Levers(document, blend.Factors)));
		Add<BlendedCurveDto>(nameof(BlendedCurveDto.Stateful), BlendFields.Holds);
		Add<BlendedCurveDto>(nameof(BlendedCurveDto.OffsetFadeStart), BlendFields.FadesFrom);
		Add<BlendedCurveDto>(nameof(BlendedCurveDto.OffsetFadeEnd), BlendFields.FadesTo);
		Add<BlendedCurveDto>(nameof(BlendedCurveDto.LeverSmoothingMs), BlendFields.Smoothing);
		Add<BlendedCurveDto>(nameof(BlendedCurveDto.FactorLow), ShareAtRest);
		Add<BlendedCurveDto>(nameof(BlendedCurveDto.FactorHigh), ShareWhenPulled);
		Add<BlendedCurveDto>(nameof(BlendedCurveDto.RestThreshold), AtRestUpTo);
		Add<BlendedCurveDto>(nameof(BlendedCurveDto.OffsetDecayMs), FadeTime);
		Add<BlendedCurveDto>(nameof(BlendedCurveDto.FactorCurve), new ItemField<BlendedCurveDto>(LeverCurve, static (document, blend) => blend.FactorCurve is { } curve ? Name(document, curve) : "none"));
		Add<SmoothingDto>(nameof(SmoothingDto.IgnoreSpikesMs), SmoothingFields.Spikes);
		Add<SmoothingDto>(nameof(SmoothingDto.OverMs), SmoothingFields.Over);
		Add<SmoothingDto>(nameof(SmoothingDto.FollowFastMoves), SmoothingFields.Follow);
		Add<SmoothingDto>(nameof(SmoothingDto.FallingMs), SmoothingFields.Falling);
		Add<SmoothingDto>(nameof(SmoothingDto.FullTravelMs), SmoothingFields.FullTravel);
		Add<PointCurveDto>(nameof(PointCurveDto.Points), AxisModifierFields.Points);
		Add<CurvePointDto>(nameof(CurvePointDto.In), new NumberField("Input of a point", null));
		Add<CurvePointDto>(nameof(CurvePointDto.Out), new NumberField("Output of a point", null));
		Add<PointCurveDto>(nameof(PointCurveDto.Rounded), AxisModifierFields.Rounded);
		Add<PointCurveDto>(nameof(PointCurveDto.SameOnBothSides), AxisModifierFields.SameOnBothSides);
		Add<RoundDeadzoneDto>(nameof(RoundDeadzoneDto.Other), AxisModifierFields.Other);
		Add<RoundDeadzoneDto>(nameof(RoundDeadzoneDto.Inner), AxisModifierFields.Inner);
		Add<RoundDeadzoneDto>(nameof(RoundDeadzoneDto.Outer), AxisModifierFields.Outer);
		Add<TrimDto>(nameof(TrimDto.Hold), AxisModifierFields.Hold);
		Add<TrimDto>(nameof(TrimDto.More), AxisModifierFields.More);
		Add<TrimDto>(nameof(TrimDto.Less), AxisModifierFields.Less);
		Add<TrimDto>(nameof(TrimDto.Reset), AxisModifierFields.Reset);
		Add<TrimDto>(nameof(TrimDto.PerPress), AxisModifierFields.PerPress);
		Add<TrimDto>(nameof(TrimDto.PerSecond), AxisModifierFields.PerSecond);
		Add<TrimDto>(nameof(TrimDto.ChangeMs), AxisModifierFields.Change);
		Add<WhenPressedDto>(nameof(WhenPressedDto.Stateful), BlendFields.HoldsOnButton);
		Add<WhenPressedDto>(nameof(WhenPressedDto.Buttons), new ItemField<WhenPressedDto>("Only while", static (document, pressed) => pressed.Buttons.OrEmpty() is { IsEmpty: false } buttons ? string.Join(" or ", buttons.Select(button => Name(document, button))) : "a button"));
		Add<WhenPressedDto>(nameof(WhenPressedDto.Pressed), new ItemField<WhenPressedDto>(WhileHeld, static (document, pressed) => Name(document, ModifierStages.WhenHeld(pressed))));
		Add<WhenPressedDto>(nameof(WhenPressedDto.NotPressed), new ItemField<WhenPressedDto>(WhileNotHeld, static (document, pressed) => Name(document, pressed.NotPressed)));
		Add<AxisValueDto>(nameof(AxisValueDto.Source), new ItemField<AxisValueDto>("Value of", static (document, other) => Name(document, other.Source)));
		Add<AxisValueDto>(nameof(AxisValueDto.Modifier), new ItemField<AxisValueDto>("Then", static (document, other) => Name(document, other.Modifier)));
		Add<ModifierChainDto>(nameof(ModifierChainDto.Steps), new ItemField<ModifierChainDto>("Steps", static (document, chain) => string.Join(", then ", chain.Steps.OrEmpty().Select(step => Name(document, step)))));
		Add<CustomModifierDto>(nameof(CustomModifierDto.Type), new ItemField<CustomModifierDto>("Type", static (_, custom) => CustomText.Name(custom.Type)));
		Add<CustomModifierDto>(nameof(CustomModifierDto.Package), _Package);

		Add<ValueOutputDto>(nameof(ValueOutputDto.Name), _Name);
		Add<ValueOutputDto>(nameof(ValueOutputDto.Type), new ItemField<ValueOutputDto>("Type", static (_, output) => CustomText.Name(output.Type)));
		Add<ValueOutputDto>(nameof(ValueOutputDto.Package), _Package);

		Add<ComputedSourceDto>(nameof(ComputedSourceDto.Name), _Name);
		Add<ComputedSourceDto>(nameof(ComputedSourceDto.Type), new ItemField<ComputedSourceDto>("Type", static (_, source) => CustomText.Name(source.Type)));
		Add<ComputedSourceDto>(nameof(ComputedSourceDto.Package), _Package);
		Add<ComputedSourceDto>(nameof(ComputedSourceDto.Inverted), Invert);
		Add<ComputedSourceDto>(nameof(ComputedSourceDto.IsListed), ListAsState);

		Add<LayerDto>(nameof(LayerDto.Name), _Name);
		Add<NamedSettingsDto>(nameof(NamedSettingsDto.Name), _Name);
		Add<NamedSettingsDto>(nameof(NamedSettingsDto.Type), new ItemField<NamedSettingsDto>("Kind", static (_, named) => CustomText.Name(named.Type)));
		Add<NamedSettingsDto>(nameof(NamedSettingsDto.Package), new ItemField<NamedSettingsDto>("Extension", static (_, named) => named.Package ?? "none"));
		Add<LayerDto>(nameof(LayerDto.HideSameSource), HideSameInput);
		Add<LayerDto>(nameof(LayerDto.HideSameTarget), HideSameOutput);
		Add<LayerDto>(nameof(LayerDto.TakesOverNothing), TakesOverNothing);
		Add<LayerControlDto>(nameof(LayerControlDto.Source), new ItemField<LayerControlDto>("Button", static (document, control) => Name(document, control.Source)));
		Add<HoldLayerDto>(nameof(HoldLayerDto.Layer), new ItemField<HoldLayerDto>("Mode", static (document, hold) => new RouteText(document).Mode(hold.Layer)));
		Add<HoldLayerDto>(nameof(HoldLayerDto.Inverted), Active);
		Add<CycleLayersDto>(nameof(CycleLayersDto.Layers), new ItemField<CycleLayersDto>("Modes", static (document, cycle) => string.Join(", ", cycle.Layers.Select(new RouteText(document).Mode))));

		Add<DeviceDto>(nameof(DeviceDto.Name), _Name);
		Add<DeviceAxisDto>(nameof(DeviceAxisDto.Name), new ItemField<DeviceAxisDto>(_Name.Label, static (_, axis) => axis.Name ?? NotNamed));
		Add<DeviceAxisDto>(nameof(DeviceAxisDto.Ends), new ItemField<DeviceAxisDto>(AxisMeasuring.Label, static (_, axis) => AxisMeasuring.Of(axis.Ends)));
		Add<AxisEndsDto>(nameof(AxisEndsDto.Min), AxisMeasuring.Lowest);
		Add<AxisEndsDto>(nameof(AxisEndsDto.Max), AxisMeasuring.Highest);
		Add<AxisEndsDto>(nameof(AxisEndsDto.Rest), AxisMeasuring.Rest);
		Add<NamedControlDto>(nameof(NamedControlDto.Name), new ItemField<NamedControlDto>(_Name.Label, static (_, control) => control.Name ?? NotNamed));
		Add<HatDto>(nameof(HatDto.Name), new ItemField<HatDto>(_Name.Label, static (_, hat) => hat.Name ?? NotNamed));
		Add<DeviceGroupDto>(nameof(DeviceGroupDto.Name), _Name);
		Add<DeviceIdentityDto>(nameof(DeviceIdentityDto.InstanceName), Instance);
		Add<DeviceIdentityDto>(nameof(DeviceIdentityDto.EventPath), EventFile);
		Add<DeviceIdentityDto>(nameof(DeviceIdentityDto.ProductGuid), new ItemField<DeviceIdentityDto>(ProductId.Label, static (_, identity) => Text(identity.ProductGuid) ?? ProductId.Empty));
		Add<DeviceIdentityDto>(nameof(DeviceIdentityDto.InstanceGuid), new ItemField<DeviceIdentityDto>(InstanceId.Label, static (_, identity) => Text(identity.InstanceGuid) ?? InstanceId.Empty));
		Add<DeviceIdentityDto>(nameof(DeviceIdentityDto.Axes), new ItemField<DeviceIdentityDto>(Axes, static (_, identity) => Names(identity.Axes)));
		Add<DeviceIdentityDto>(nameof(DeviceIdentityDto.ButtonCount), Buttons);
		Add<DeviceIdentityDto>(nameof(DeviceIdentityDto.HatCount), Hats);

		Add<OutputDto>(nameof(OutputDto.Name), _Name);
		Add<OutputDto>(nameof(OutputDto.DeviceId), new NumberField("Virtual device", null));
		Add<OutputDto>(nameof(OutputDto.Axes), new ItemField<OutputDto>(Axes, static (_, output) => Names(output.Axes)));
		Add<OutputDto>(nameof(OutputDto.ButtonCount), Buttons);
		Add<OutputDto>(nameof(OutputDto.HatCount), Hats);
		Add<OutputDto>(nameof(OutputDto.AtStart), new ItemField<OutputDto>(AtStart.Label, static (_, output) => output.AtStart is { IsEmpty: false } all ? string.Join(", ", all.Select(static axis => $"{axis.Key}: {AtStart.Of(axis.Value)}")) : AtStart.Of(null)));

		Add<PackageDto>(nameof(PackageDto.Version), new ItemField<PackageDto>(Version, static (_, package) => VersionOf(package)));
		Add<PackageDto>(nameof(PackageDto.Follow), new ItemField<PackageDto>(Version, static (_, package) => VersionOf(package)));
		Add<PackageDto>(nameof(PackageDto.Global), ExtensionFor);

		Add<StepsRouteDto>(nameof(StepsRouteDto.Source), new ItemField<StepsRouteDto>("Input", static (document, steps) => Name(document, steps.Source)));
		Add<StepsRouteDto>(nameof(StepsRouteDto.Every), StepsFields.Every);
		Add<StepsRouteDto>(nameof(StepsRouteDto.Margin), StepsFields.MarginOfTravel);
		Add<StepsRouteDto>(nameof(StepsRouteDto.PulseMs), StepsFields.Pulse);
		Add<StepsRouteDto>(nameof(StepsRouteDto.Settings), new ItemField<StepsRouteDto>(NamedSettings, static (document, steps) => NamedOf(document, steps.Settings)));
		Add<StepsRouteDto>(nameof(StepsRouteDto.More), StepsFields.More);
		Add<StepsRouteDto>(nameof(StepsRouteDto.Less), StepsFields.Less);

		Add<UnsupportedRouteDto>(nameof(UnsupportedRouteDto.Why), new ItemField<UnsupportedRouteDto>("Why it was not imported", static (_, route) => route.Why ?? "not said"));

		// What has an input or an output in it, and no place on the page.
		Add<UnsupportedRouteDto>(nameof(UnsupportedRouteDto.Axis), new ItemField<UnsupportedRouteDto>("Input", static (document, route) => route.Axis is { } axis ? Name(document, axis) : "none"));
		Add<UnsupportedRouteDto>(nameof(UnsupportedRouteDto.Button), new ItemField<UnsupportedRouteDto>("Input", static (document, route) => NameOrNone(document, route.Button)));
		return all;

		void Add<T>(string setting, SettingField field) => all.Add(Key<T>(setting), field);
	}

	internal const string Lever = "Lever";


	private static (Type, string) Key<T>(string setting) => (typeof(T), JsonNamingPolicy.CamelCase.ConvertName(setting));

	/// <summary>The field of a setting.</summary>
	/// <param name="item">What has it.</param>
	/// <param name="setting">Its name in a profile.</param>
	/// <returns>Null if it has no words.</returns>
	public static SettingField? Find(Type item, string setting)
	{
		for (var type = item; type is not null; type = type.BaseType)
		{
			if (_All.TryGetValue((type, setting), out var field))
			{
				return field;
			}
		}

		return null;
	}

	/// <summary>Whether a setting has a field, or is a part of what has one.</summary>
	public static bool HasWords(Type item, string setting) => _Parts.Contains((item, setting)) || Find(item, setting) is not null;

	/// <summary>The field of the setting at a path.</summary>
	/// <param name="document">A state of the profile that has the item with the setting. The setting itself can be missing.</param>
	/// <param name="path">As in <see cref="ProfileChange.Path"/>.</param>
	/// <returns>Null if it has no words, or if the profile has no such item.</returns>
	public static FoundField? Find(ProfileDocument document, ImmutableArray<string> path)
	{
		if (path.Length < 3 || At(document, path[..^1]) is not { } item)
		{
			return null;
		}

		if (_Parts.Contains((item.GetType(), path[^1])) && Find(document, path[..^1]) is { } whole)
		{
			return whole;
		}

		return Find(item.GetType(), path[^1]) is { } field ? new(field, item, path) : null;
	}

	/// <summary>The field of a setting of a state. Null for the axis or the button that it reads.</summary>
	/// <param name="type">Such as <see cref="BuiltInSources.AxisZone"/>.</param>
	public static SettingField? OfState(string type, string setting) => (type, setting) switch
	{
		(BuiltInSources.AxisZone or BuiltInSources.ValueZone, StateSetting.Min) => From,
		(BuiltInSources.AxisZone or BuiltInSources.ValueZone, StateSetting.Max) => To,
		(BuiltInSources.AxisZone, StateSetting.Margin) => Margin,
		(BuiltInSources.AxisZone, StateSetting.From) => ZoneFrom.StateField,
		(BuiltInSources.Program, StateSetting.Program) => StateProgram,
		(BuiltInSources.Program, StateSetting.When) => ProgramWhen,
		(BuiltInSources.ButtonState, StateSetting.How) => ButtonHow,
		(BuiltInSources.MovedAxis, _) => MovedAxes.FieldOf(setting),
		(BuiltInSources.ValueAxis or BuiltInSources.CenteredValueAxis, StateSetting.Points) => AxisPoints,
		(BuiltInSources.ValueAxis or BuiltInSources.CenteredValueAxis, StateSetting.Smoothing) => AxisSmoothing,
		_ => null,
	};

	/// <summary>What a profile has at a path. Null if there is nothing.</summary>
	internal static object? At(ProfileDocument document, ImmutableArray<string> path)
	{
		object? at = document;
		foreach (var part in path)
		{
			at = at switch
			{
				ImmutableArray<RouteDto> routes => Of(routes, static route => route.Id),
				ImmutableArray<ZoneDto> zones => Of(zones, static zone => zone.Id),
				ImmutableArray<LayerDto> layers => Of(layers, static layer => layer.Id),
				ImmutableArray<LayerControlDto> controls => Of(controls, static control => control.Id),
				ImmutableArray<ValueOutputDto> outputs => Of(outputs, static output => output.Id),
				ImmutableArray<OutputRuleDto> rules => Of(rules, static rule => rule.Id),
				ImmutableArray<PackageDto> packages => Of(packages, static package => package.Id),
				// These have no ids, only places.
				ImmutableArray<ModifierDto> modifiers => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? modifiers.OrEmpty().ElementAtOrDefault(index) : null,
				IDictionary map => map.Contains(part) ? map[part] : null,
				null or string or JsonNode or IEnumerable => null,
				_ => ProfileJsonContext.Default.Options.GetTypeInfo(at.GetType()).Properties.FirstOrDefault(property => property.Name == part)?.Get?.Invoke(at),
			};

			T? Of<T>(ImmutableArray<T> list, Func<T, string> id) where T : class => list.OrEmpty().FirstOrDefault(item => ProfileIds.Comparer.Equals(id(item), part));
		}

		return at;
	}

	// ---- Words for what is more than a number ----------------------------------------------------

	private static string Name(ProfileDocument document, AxisSourceDto source) => new RouteText(document).Source(source).Full;
	private static string Name(ProfileDocument document, ButtonSourceDto source) => $"{new RouteText(document).Source(source).Full}{PressWays.Times(document, source)}";
	internal static string NameOrNone(ProfileDocument document, ButtonSourceDto? source) => source is null ? "none" : Name(document, source);
	private static string Name(ProfileDocument document, AxisTargetDto target) => new RouteText(document).Target(target).Full;
	private static string Name(ProfileDocument document, ButtonTargetDto target) => new RouteText(document).Target(target).Full;
	private static string Name(ProfileDocument document, ModifierDto? modifier) => modifier is null || modifier.Equals(_Straight) ? "Linear" : ChangeWords.Modifier(document, modifier);

	private static readonly CurveDto _Straight = new();

	private static string Notches(ScrollTargetDto scroll) => Notches(scroll.Amount, scroll.Unit);

	/// <summary>How far something scrolls. A fine step is a part of a notch.</summary>
	internal static string Notches(int? amount, MouseScrollUnit? unit) => DetailsText.Number(ScrollSteps.Read(amount, unit) ?? 1.0);

	/// <summary>As <see cref="ModifierStages.LeverNames"/>, but with the device of an axis without a name.</summary>
	private static string Levers(ProfileDocument document, ImmutableArray<ModifierDto>? levers) =>
		levers.OrEmpty() is { IsEmpty: false } some ? string.Join(" / ", some.Select(lever => lever is AxisValueDto axis ? Name(document, axis.Source) : Lever)) : "none";

	private static string RoutesOf(ProfileDocument document, ImmutableArray<string>? ids) => ids.OrEmpty() is { IsEmpty: false } some
		? string.Join(", ", some.Select(id => document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route ? new RouteText(document).Title(route) : "a route that is gone"))
		: "nothing";

	private static string VersionOf(PackageDto package) => package.Follow ? ExtensionChoice.NewestText(package.Version == PackageDto.NothingBuilt ? null : package.Version) : package.Version;

	internal static string? Text(Guid? id) => id?.ToString().ToUpperInvariant();

	/// <summary>Null if nobody knows them.</summary>
	private static string Names(ImmutableArray<Axis>? axes) => axes is { } known ? DevicesModel.AxisNames(known) : Unknown;
}

/// <summary>How the button of a zone follows the axis: one choice for two settings.</summary>
public static class ZoneHow
{
	public const string Hold = "hold";
	public const string Pulse = "pulse";
	public const string Outside = "outside";

	/// <summary>Only a profile from elsewhere has it, so it is no choice for a new one.</summary>
	public const string Leaving = "leaving";

	public static readonly ImmutableArray<(string Value, string Text)> Choices = [(Hold, "held inside"), (Pulse, "tapped on entry"), (Outside, "held outside"), (Leaving, "tapped on leaving")];

	public static string Of(ZoneDto zone) => (zone.Mode, zone.Inverted) switch
	{
		(AxisZoneTriggerMode.Pulse, true) => Leaving,
		(AxisZoneTriggerMode.Pulse, _) => Pulse,
		(_, true) => Outside,
		_ => Hold,
	};

	/// <summary>Whether it presses its output for a moment and not for as long as the axis is there.</summary>
	public static bool IsTap(ZoneDto zone) => zone.Mode == AxisZoneTriggerMode.Pulse;

	public static string Text(ZoneDto zone) => Choices.First(choice => choice.Value == Of(zone)).Text;
}

/// <summary>Where an axis rests, in the words of the Devices tab.</summary>
public static class RestText
{
	public const string Label = "Rests at";
	public const string LowEnd = "Low end";
	public const string HighEnd = "High end";
	public const string Center = "Center";

	public static string Of(NeutralDto? neutral) => neutral switch
	{
		null => "not set",
		{ Kind: NeutralKind.Min } => LowEnd,
		{ Kind: NeutralKind.Max } => HighEnd,
		{ Kind: NeutralKind.Value } => DetailsText.Short(neutral.Value ?? 0.0),
		_ => Center,
	};
}

/// <summary>Where an output axis stays while the profile is paused.</summary>
public static class PausedText
{
	public const string Label = "While paused";
	public const string AtRest = "rest";

	/// <summary>Without an entry in the profile, the axis is at rest.</summary>
	public static readonly ImmutableArray<(string Value, BlockedAxisBehavior? Output, string Text)> Choices =
	[
		(AtRest, null, "At rest"), ("keep", BlockedAxisBehavior.Keep, "Keep its value"), ("center", BlockedAxisBehavior.Center, "Center"),
		("min", BlockedAxisBehavior.Min, "Lowest"), ("max", BlockedAxisBehavior.Max, "Highest"), ("value", BlockedAxisBehavior.Value, "A value"),
	];

	public static string Of(PausedAxisDto? paused) =>
		paused is { Output: BlockedAxisBehavior.Value } ? DetailsText.Short(paused.Value ?? 0.0) : Choices.First(choice => choice.Output == paused?.Output).Text;
}
