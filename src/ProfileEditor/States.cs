using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using Setting = SharpSticks.Profiles.BuiltInSources.Settings;

namespace SharpSticks.ProfileEditor;

/// <summary>A state in the lists.</summary>
/// <param name="Label">Its kind and number, such as "Program 1". A zone has no number here: on its bar it is counted from the low end, and another axis has a "1" too.</param>
/// <param name="Number">In the order in which they were made.</param>
public sealed record StateEntry(string Id, ComputedSourceDto State, string Label, int Number);

/// <summary>A zone as a state has it: its edges are in the axis' own range, or in the unit of the value.</summary>
public sealed record StateZone(AxisSourceDto Axis, double Min, double Max, bool Inverted)
{
	public bool OfValue { get; init; }

	internal string Type => OfValue ? BuiltInSources.ValueZone : BuiltInSources.AxisZone;
}

/// <summary>
/// The states: true or false, and used like a button. An axis or a value inside a zone, a program that runs or is in front,
/// or a button. The profile has them among the computed inputs, with the types of <see cref="BuiltInSources"/>.
/// </summary>
public static class States
{
	/// <summary>Their group in the Inputs list, which the States tab shows. No device can have this id there.</summary>
	public const string Group = "states";

	public const string GroupName = "States";

	// States can read states, also in a circle until the user has fixed it.
	private const int MostNested = 8;

	// In the order of the list. The id of a new one starts with the second text and its number.
	private static readonly ImmutableArray<(ImmutableArray<string> Types, string Id, string Label)> Kinds =
	[
		([BuiltInSources.AxisZone, BuiltInSources.ValueZone], "zone", "Zone"),
		([BuiltInSources.Program], "program", "Program"),
		([BuiltInSources.ButtonState], "button", "Button"),
		([BuiltInSources.Expression], "expression", "Expression"),
	];

	public static bool Is(ComputedSourceDto source) => BuiltInSources.IsState(source);

	public static ComputedSourceDto? Find(ProfileDocument document, string? id) => ComputedInputs.Find(document, id) is { } source && Is(source) ? source : null;

	/// <summary>
	/// Whether the lists have it. A zone belongs to its axis or value, and is only listed if somebody asked for it. One from before there was a
	/// choice counts as listed.
	/// </summary>
	public static bool IsListed(ComputedSourceDto state) => state.IsListed != false;

	/// <summary>All of them, listed or not, the zones first and each kind by its numbers.</summary>
	public static ImmutableArray<StateEntry> All(ProfileDocument document)
	{
		if (document.Computed is not { IsEmpty: false } computed)
		{
			return [];
		}

		var all = ImmutableArray.CreateBuilder<StateEntry>();
		foreach (var kind in Kinds)
		{
			var entries = computed.Where(entry => entry.Value.Package is null && kind.Types.Contains(entry.Value.Type)).ToList();
			var numbers = new Dictionary<int, string>();
			foreach (var (id, _) in entries)
			{
				if (NumberIn(id, kind.Id) is { } own)
				{
					numbers.TryAdd(own, id);
				}
			}

			// Those that somebody has written by hand, or from a merge of two branches that both had a "Zone 2".
			foreach (var (id, _) in entries.Where(entry => !numbers.ContainsValue(entry.Key)))
			{
				numbers[Free(numbers.Keys)] = id;
			}

			all.AddRange(numbers.OrderBy(static entry => entry.Key)
				.Select(entry => new StateEntry(entry.Value, computed[entry.Value], BuiltInSources.IsZone(computed[entry.Value]) ? kind.Label : $"{kind.Label} {entry.Key.ToString(CultureInfo.InvariantCulture)}", entry.Key)));
		}

		return all.ToImmutable();
	}

	/// <summary>Such as "Program 1", or "Zone".</summary>
	public static string Label(ProfileDocument document, string id) => All(document).FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Id, id))?.Label ?? "State";

	/// <summary>"Expression 1" for an expression without a name. Inside of another one its formula would read like a part of that. Null for everything else.</summary>
	internal static string? ShortOf(ProfileDocument document, object? source) =>
		ComputedInputs.IdIn(source) is { } id && Find(document, id) is { Type: BuiltInSources.Expression, Name: null or "" } ? Label(document, id) : null;

	/// <summary>The whole formula of such an expression.</summary>
	internal static string? WholeOf(ProfileDocument document, object? source) =>
		ShortOf(document, source) is not null && ComputedInputs.IdIn(source) is { } id && Find(document, id) is { } state ? Describe(document, state) : null;

	/// <summary>The number in an id such as "zone2-0a1b2c3d4e".</summary>
	private static int? NumberIn(string id, string prefix) =>
		id.StartsWith(prefix, StringComparison.Ordinal) && id.IndexOf('-') is var end && end > prefix.Length
		&& int.TryParse(id.AsSpan(prefix.Length, end - prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
			? number
			: null;

	private static int Free(IEnumerable<int> used)
	{
		var taken = used.ToHashSet();
		var number = 1;
		while (taken.Contains(number))
		{
			number++;
		}

		return number;
	}

	/// <summary>The user's name, or else what the state is. That one follows every change of it.</summary>
	public static string Name(ProfileDocument document, ComputedSourceDto state) => Name(document, state, 0);

	internal static string Name(ProfileDocument document, ComputedSourceDto state, int depth) =>
		state.Name is { Length: > 0 } name ? name
		: depth > MostNested ? "itself"
		: state.Type == BuiltInSources.Expression ? ExpressionText.Cut(Describe(document, state, depth))
		: Describe(document, state, depth);

	/// <summary>What the state is, such as "Twist 0.8 to 1" or "Game.exe not in front".</summary>
	public static string Describe(ProfileDocument document, ComputedSourceDto state) => Describe(document, state, 0);

	private static string Describe(ProfileDocument document, ComputedSourceDto state, int depth)
	{
		var isInverted = state.Inverted == true;
		switch (state.Type)
		{
			case BuiltInSources.AxisZone:
				// In the range that the axis has now, as its bar shows them. With another deadzone it has no place there, and keeps its own numbers.
				var zone = ZoneLinks.AxisNow(document, state, null) is { } axis ? ZoneLinks.As(document, state, axis, null) ?? state : state;
				return $"{Source(BuiltInSources.AxisIn(state), "Missing axis")}{(isInverted ? " outside" : null)} {Edge(zone, Setting.Min)} to {Edge(zone, Setting.Max)}{BuiltInSources.EntryOf(zone) switch { ComesFrom.Below => " from below", ComesFrom.Above => " from above", _ => null }}";
			case BuiltInSources.ValueZone:
				var value = BuiltInSources.AxisIn(state);
				var edges = Number(state, Setting.Min) is { } min && Number(state, Setting.Max) is { } max ? ValueNumbers.Zone(min, max, value is null ? null : CustomNames.UnitOf(document, value)) : "?";
				return $"{Source(value, "Missing value")}{(isInverted ? " outside" : null)} {edges}";
			case BuiltInSources.Program:
				return $"{(BuiltInSources.TextIn(state, Setting.Program) is { Length: > 0 } program ? program : "No program")}{(isInverted ? " not" : null)} {(IsRunning(state) ? "running" : "in front")}";
			case BuiltInSources.Expression:
				return Tree(state) is { } tree ? ExpressionText.Describe(document, tree, depth) : "Missing expression";
			default:
				var read = BuiltInSources.ButtonIn(state);
				// "Trigger, tapped", and turned around "Trigger, tapped, inverted". A "not" before the way would read like a part of it.
				var button = Source(read, "Missing button");
				return isInverted ? $"{button}, {(IsHeld(state) ? null : $"{Switched}, ")}{Inverted}" : !IsHeld(state) ? $"{button} switched on" : read is PressSourceDto ? button : $"{button} held";
		}

		string Source(object? source, string missing)
		{
			if (source is PressSourceDto press)
			{
				return Source(press.Source, missing) is var button && button == missing ? missing : $"{button}, {PressWays.Text(document, press, depth + 1)}";
			}

			if (ComputedInputs.IdIn(source) is { } id)
			{
				return ComputedInputs.Find(document, id) is not { } inner ? missing
					: Is(inner) ? Name(document, inner, depth + 1)
					: ComputedInputs.Name(document, inner);
			}

			if (source is null)
			{
				return missing;
			}

			// "Button 3" alone could be one of any device.
			var end = new RouteText(document).SourceOf(source);
			return end.IsNamed || AliasOf(source) is null ? end.Name : $"{end.Group} · {end.Name}";
		}
	}

	/// <summary>How the button of a state counts, as <see cref="Describe(ProfileDocument, ComputedSourceDto)"/> says it at its end: "tapped", "tapped, inverted", or "inverted" alone. Null for everything else.</summary>
	public static string? WayOf(ProfileDocument document, ComputedSourceDto state)
	{
		if (state.Type != BuiltInSources.ButtonState || !IsHeld(state) && state.Inverted != true)
		{
			return null;
		}

		string?[] parts =
		[
			BuiltInSources.ButtonIn(state) is PressSourceDto press ? PressWays.Text(document, press, 1) : null, IsHeld(state) ? null : Switched, state.Inverted == true ? Inverted : null,
		];
		return string.Join(", ", parts.OfType<string>()) is { Length: > 0 } way ? way : null;
	}

	private const string Inverted = "inverted";

	// Not "switched off", which could be read as what it is now.
	private static string Switched => PressWays.Of(PressHow.Toggled).Short;

	/// <summary>A zone where its axis or value is named already: "Low", or "1 to 2".</summary>
	internal static string ShortZone(ProfileDocument document, ComputedSourceDto zone)
	{
		if (zone.Name is { Length: > 0 } name)
		{
			return name;
		}

		var all = Describe(document, zone);
		return BuiltInSources.AxisIn(zone) is { } axis && new RouteText(document).SourceOf(axis).Name is var of && all.StartsWith($"{of} ", StringComparison.Ordinal) ? all[(of.Length + 1)..] : all;
	}

	private static string Edge(ComputedSourceDto zone, string setting) =>
		Number(zone, setting) is { } value ? value.ToString("0.###", CultureInfo.InvariantCulture).Replace('-', '−') : "?";

	/// <summary>Another name. Without one, or with what the state is called anyway, it follows what the state is.</summary>
	public static ProfileDocument Rename(ProfileDocument document, string id, string? name)
	{
		return ComputedInputs.Change(document, id, state =>
		{
			var wanted = name?.Trim() is { Length: > 0 } typed && typed != Name(document, state with { Name = null }) ? typed : null;
			return state.Name == wanted ? state : state with { Name = wanted };
		});
	}

	public static bool IsRunning(ComputedSourceDto program) => BuiltInSources.TextIn(program, Setting.When) == Setting.Running;
	public static bool IsHeld(ComputedSourceDto button) => BuiltInSources.TextIn(button, Setting.How) == Setting.Held;

	/// <summary>The button of a state with the way it counts, as every other place has it. "Switched by each press" is a setting of the state itself.</summary>
	public static ButtonSourceDto? PressOf(ComputedSourceDto state) => BuiltInSources.ButtonIn(state) is not { } button ? null
		: IsHeld(state) ? button : new PressSourceDto { How = PressHow.Toggled, Source = button };

	/// <summary>The state with that button, and with that way.</summary>
	public static ComputedSourceDto WithPress(ComputedSourceDto state, ButtonSourceDto source) => source is PressSourceDto { How: PressHow.Toggled } toggled
		? With(With(state, Setting.Button, Node(toggled.Source)), Setting.How, JsonValue.Create(Setting.Toggle))
		: With(With(state, Setting.Button, Node(source)), Setting.How, JsonValue.Create(Setting.Held));

	/// <summary>A button that each press switches on or off.</summary>
	public static bool IsToggle(ComputedSourceDto state) => state.Type == BuiltInSources.ButtonState && !IsHeld(state);

	/// <summary>A setting that is a number. Null if it is none.</summary>
	public static double? Number(ComputedSourceDto state, string setting) =>
		// Not with TryGetValue: a value that was made of an int is none of a double.
		state.Settings[setting] is JsonValue value && value.GetValueKind() == JsonValueKind.Number
		&& double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

	/// <summary>The axis, the value or the button that it reads. Null for a program, and if it can't be read.</summary>
	public static object? Input(ComputedSourceDto state) => state.Type switch
	{
		BuiltInSources.AxisZone or BuiltInSources.ValueZone => BuiltInSources.AxisIn(state),
		BuiltInSources.ButtonState => BuiltInSources.ButtonIn(state),
		_ => null,
	};

	/// <summary>
	/// The device that it can't do without, also through other states. Null for a button that is switched on and off: it
	/// keeps its value without the device.
	/// </summary>
	public static string? DeviceOf(ProfileDocument document, string id) => AliasOf(ControlOf(document, id, withToggles: false));

	/// <summary>The axis, the button or the hat that a state reads in the end, also through other states. Null for a program.</summary>
	/// <param name="withToggles">Whether to look through a button that is switched on and off.</param>
	public static object? ControlOf(ProfileDocument document, string id, bool withToggles)
	{
		for (var depth = 0; depth < MostNested; depth++)
		{
			if (Find(document, id) is not { } state || !withToggles && IsToggle(state))
			{
				return null;
			}

			var input = Input(state);
			while (input is PressSourceDto press)
			{
				if (!withToggles && press.How is (PressHow.Toggled or PressHow.ToggledOrHeld))
				{
					return null;
				}

				input = press.Source;
			}

			if (input is not ComputedButtonSourceDto inner)
			{
				return input;
			}

			id = inner.Source;
		}

		return null;
	}

	/// <summary>The device of an axis, a button or a hat in the profile.</summary>
	internal static string? AliasOf(object? control) => control switch
	{
		DeviceAxisSourceDto axis => axis.Device,
		DeviceButtonSourceDto button => button.Device,
		HatSourceDto hat => hat.Device,
		PressSourceDto press => AliasOf(press.Source),
		_ => null,
	};

	/// <summary>The axis with the range in which the edges of its zones are.</summary>
	public static AxisSourceDto Reading(ProfileDocument document, AxisSourceDto axis, CustomKinds? kinds) =>
		RouteReading.InModifier(document, axis, kinds);

	/// <summary>The states that read this axis or button themselves.</summary>
	public static IEnumerable<StateEntry> Of(ProfileDocument document, object control) => All(document).Where(entry => PressWays.Control(Input(entry.State))?.Equals(PressWays.Control(control)) == true);

	/// <summary>What makes an expression true. One that is turned around as a whole is so in its parts here. Null if it can't be read.</summary>
	public static ButtonSourceDto? Tree(ComputedSourceDto state) => BuiltInSources.ConditionIn(state) is { } tree ? ExpressionTree.Tidy(state.Inverted == true ? Expressions.Not(tree) : tree) : null;

	// Everything below changes the profile.

	/// <param name="id">See <see cref="NewExpressionId"/>, if something has to know it before. Null makes one.</param>
	public static (ProfileDocument Document, string Id) AddExpression(ProfileDocument document, ButtonSourceDto tree, string? id = null) =>
		Add(document, BuiltInSources.Expression, isInverted: false, new() { [Setting.Condition] = Node(tree) }, id);

	public static string NewExpressionId(ProfileDocument document) => ModeEdits.NewId(document, "expression");

	public static ComputedSourceDto WithTree(ComputedSourceDto state, ButtonSourceDto tree) => With(state, Setting.Condition, Node(tree)) with { Inverted = null };

	/// <summary>Puts zones into the lists of states, or takes them out. Nothing else changes.</summary>
	public static ProfileDocument SetListed(ProfileDocument document, IEnumerable<string> ids, bool isListed) => ids.Aggregate(document, (next, id) =>
		ComputedInputs.Change(next, id, state => IsListed(state) == isListed ? state : state with { IsListed = isListed ? null : false }));

	/// <summary>A zone at the top of an axis or of a value, or the one that is there already.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="axis">The axis or the value.</param>
	/// <param name="number">What the value is like. Null for an axis.</param>
	/// <param name="isListed">Somebody asked for a state. Otherwise only the axis has it.</param>
	public static (ProfileDocument Document, string Id) AddZone(ProfileDocument document, AxisSourceDto axis, NumberFacts? number = null, bool isListed = true)
	{
		if (number is not null)
		{
			var (from, to) = ValueNumbers.Range(number);
			return CopyZone(document, new(axis, number.IsWhole ? Math.Ceiling((from + to) / 2.0) : ValueNumbers.Middle(number), to, Inverted: false) { OfValue = true }, isListed);
		}

		// One that rests at an end has all its travel above 0, so the same share of it is a smaller number.
		var restsAtEnd = axis is DeviceAxisSourceDto device && AxisReading.RestingEnd(document.Devices, device) is not null;
		return CopyZone(document, new(axis, restsAtEnd ? 0.9 : 0.8, 1.0, Inverted: false), isListed);
	}

	/// <summary>A state for this zone, or the one that is there already.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="zone">Where it is.</param>
	/// <param name="isListed">It gets into the lists if it isn't there. One that is stays there.</param>
	public static (ProfileDocument Document, string Id) CopyZone(ProfileDocument document, StateZone zone, bool isListed = true) => FindZone(document, zone) is { } known
		? (isListed ? SetListed(document, [known.Id], true) : document, known.Id)
		: Add(document, zone.Type, zone.Inverted, Zone(zone.Axis, zone.OfValue, zone.Min, zone.Max), isListed: isListed);

	private static JsonObject Zone(AxisSourceDto axis, bool isValue, double min, double max) => new() { [isValue ? Setting.Value : Setting.Axis] = Node(axis), [Setting.Min] = min, [Setting.Max] = max };

	public static StateEntry? FindZone(ProfileDocument document, StateZone zone) => All(document).FirstOrDefault(entry =>
		entry.State.Type == zone.Type && entry.State.Inverted == true == zone.Inverted
		&& Number(entry.State, Setting.Min) == zone.Min && Number(entry.State, Setting.Max) == zone.Max
		// One that only counts from one side is another one.
		&& BuiltInSources.EntryOf(entry.State) is null && BuiltInSources.AxisIn(entry.State) == zone.Axis);

	/// <summary>All zones on the axis of this one, with itself and as <see cref="OnAxis"/> has them. Only it alone if it has no axis.</summary>
	public static ImmutableArray<StateEntry> OnSameAxis(ProfileDocument document, string id, CustomKinds? kinds)
		=> Find(document, id) is not { } state ? []
			: (ZoneLinks.AxisNow(document, state, kinds) ?? BuiltInSources.AxisIn(state)) is { } axis ? OnAxis(document, axis, kinds)
			: [..All(document).Where(entry => ProfileIds.Comparer.Equals(entry.Id, id))];

	/// <summary>
	/// All zones of an axis or a value, listed or not. One that has its edges in another range of the axis has them here in the range of this
	/// one. Without those of <see cref="BesideAxis"/>.
	/// </summary>
	public static ImmutableArray<StateEntry> OnAxis(ProfileDocument document, AxisSourceDto axis, CustomKinds? kinds) =>
		[..ZonesOf(document, axis).Select(entry => ZoneLinks.As(document, entry.State, axis, kinds) is { } shown ? entry with { State = shown } : null).OfType<StateEntry>()];

	/// <summary>The zones of an axis that have no exact place in its range, as the profile has them: they read it with another deadzone.</summary>
	public static ImmutableArray<StateEntry> BesideAxis(ProfileDocument document, AxisSourceDto axis, CustomKinds? kinds) =>
		[..ZonesOf(document, axis).Where(entry => ZoneLinks.As(document, entry.State, axis, kinds) is null)];

	/// <summary>All zones of an axis or a value, whatever range they have their edges in.</summary>
	public static IEnumerable<StateEntry> ZonesOf(ProfileDocument document, AxisSourceDto axis) =>
		All(document).Where(entry => BuiltInSources.IsZone(entry.State) && BuiltInSources.AxisIn(entry.State) is { } other && ZoneLinks.IsSameAxis(axis, other));

	/// <summary>
	/// More zones on an axis or a value: they share its widest free part. If nothing is free, the widest zone is divided. Nobody asked for states, so
	/// the lists don't get them.
	/// </summary>
	public static ProfileDocument AddZones(ProfileDocument document, AxisSourceDto axis, int count, ZoneStrip strip, CustomKinds? kinds)
	{
		var there = OnAxis(document, axis, kinds);
		var (divided, added) = AxisZoneEdits.Share([..there.Select(entry => PlaceOn(strip, entry.State)).Zip(there, static (place, entry) => (place.Min, place.Max, entry.State.Inverted == true))], count, strip);
		document = divided.Aggregate(document, (next, part) => WithPlace(next, there[part.Zone].Id, axis, strip, PlaceOn(strip, there[part.Zone].State).Min, part.End, kinds));
		foreach (var place in added)
		{
			var (min, max) = strip.Stored(place.Min, place.Max);
			(document, _) = Add(document, strip.Number is null ? BuiltInSources.AxisZone : BuiltInSources.ValueZone, isInverted: false, Zone(axis, strip.Number is not null, min, max), isListed: false);
		}

		return document;
	}

	/// <summary>The strip for all zones of an axis or a value.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="axis">The axis or the value.</param>
	/// <param name="number">What the value is like. Null for an axis.</param>
	/// <param name="zones">See <see cref="OnAxis"/>.</param>
	/// <param name="kinds">The types of extensions.</param>
	public static ZoneStrip StripOf(ProfileDocument document, AxisSourceDto axis, NumberFacts? number, ImmutableArray<StateEntry> zones, CustomKinds? kinds) => number is null
		? ZoneStrip.Of(Reading(document, axis, kinds))
		: ZoneStrip.Of(number, zones.Select(static entry => (Number(entry.State, Setting.Min) ?? double.NaN, Number(entry.State, Setting.Max) ?? double.NaN)).Where(static zone => !double.IsNaN(zone.Item1 + zone.Item2)));

	/// <summary>Where a zone is on the strip of its axis.</summary>
	public static (double Min, double Max) PlaceOn(ZoneStrip strip, ComputedSourceDto zone) =>
		Number(zone, Setting.Min) is { } min && Number(zone, Setting.Max) is { } max ? strip.Place(min, max) : (strip.Lowest, strip.Highest);

	/// <summary>Moves a zone to another place on the strip of its axis.</summary>
	public static ProfileDocument WithPlace(ProfileDocument document, string id, AxisSourceDto axis, ZoneStrip strip, double from, double to, CustomKinds? kinds)
	{
		var (min, max) = strip.Stored(from, to);
		return ChangeOn(document, id, axis, kinds, zone => With(With(zone, Setting.Min, min), Setting.Max, max));
	}

	/// <summary>Changes a zone in the numbers that it has on this axis, see <see cref="OnAxis"/>. The profile keeps its edges in the range that they are in.</summary>
	public static ProfileDocument ChangeOn(ProfileDocument document, string id, AxisSourceDto axis, CustomKinds? kinds, Func<ComputedSourceDto, ComputedSourceDto> change) =>
		ComputedInputs.Change(document, id, state =>
		{
			if (ZoneLinks.As(document, state, axis, kinds) is not { } shown || ReferenceEquals(shown, state))
			{
				return change(state);
			}

			var changed = change(shown);
			return ReferenceEquals(changed, shown) ? state : ZoneLinks.Back(document, state, shown, changed, axis, kinds);
		});

	/// <summary>A state for the program that the profile is for.</summary>
	public static (ProfileDocument Document, string Id) AddProgram(ProfileDocument document) => AddProgram(document, document.Activation?.Programs.OrEmpty().FirstOrDefault() ?? string.Empty);

	public static (ProfileDocument Document, string Id) AddProgram(ProfileDocument document, string program) => Add(document, BuiltInSources.Program, isInverted: false, new()
	{
		[Setting.Program] = program, [Setting.When] = Setting.Focused,
	});

	/// <summary>A state that a button switches on and off, or the one that this button has already.</summary>
	public static (ProfileDocument Document, string Id) AddButton(ProfileDocument document, ButtonSourceDto button) => All(document).FirstOrDefault(entry => Input(entry.State)?.Equals(button) == true) is { } known
		? (document, known.Id)
		: Add(document, BuiltInSources.ButtonState, isInverted: false, new() { [Setting.Button] = Node(button), [Setting.How] = Setting.Toggle });

	private static (ProfileDocument Document, string Id) Add(ProfileDocument document, string type, bool isInverted, JsonObject settings, string? id = null, bool isListed = true)
	{
		var kind = Kinds.First(kind => kind.Types.Contains(type));
		var used = All(document).Where(entry => kind.Types.Contains(entry.State.Type)).Select(static entry => entry.Number);
		id ??= ModeEdits.NewId(document, string.Create(CultureInfo.InvariantCulture, $"{kind.Id}{Free(used)}"));
		var state = new ComputedSourceDto { Type = type, Inverted = isInverted ? true : null, IsListed = isListed ? null : false, Settings = settings };
		return (document with { Computed = (document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty).SetItem(id, state) }, id);
	}

	/// <summary>The state with another value of one setting.</summary>
	public static ComputedSourceDto With(ComputedSourceDto state, string setting, JsonNode? value)
	{
		if (JsonNode.DeepEquals(state.Settings[setting], value))
		{
			return state;
		}

		var settings = (JsonObject)state.Settings.DeepClone();
		if (value is null)
		{
			settings.Remove(setting);
		}
		else
		{
			settings[setting] = value;
		}

		return state with { Settings = settings };
	}

	/// <summary>Reads another axis, value or button. The edges of a zone stay, as far as the range of the other axis has them.</summary>
	public static ProfileDocument WithInput(ProfileDocument document, string id, object source, CustomKinds? kinds) => ComputedInputs.Change(document, id, state =>
	{
		if (source is not AxisSourceDto axis)
		{
			return With(state, Setting.Button, Node(PressWays.Replaced(BuiltInSources.ButtonIn(state), (ButtonSourceDto)source))!);
		}

		if (state.Type == BuiltInSources.ValueZone)
		{
			return With(state, Setting.Value, Node(axis)!);
		}

		var lowest = Reading(document, axis, kinds) is DeviceAxisSourceDto { Mode: AxisMode.Unsigned } ? 0.0 : -1.0;
		var changed = With(state, Setting.Axis, Node(axis)!);
		return Number(state, Setting.Min) < lowest ? WithEdge(WithEdge(changed, isEnd: true, Math.Max(Number(state, Setting.Max) ?? lowest, lowest)), isEnd: false, lowest) : changed;
	});

	/// <summary>
	/// Whether the profile waits while its only program isn't in front, which is what this state looks at. Then
	/// nobody sees the state change.
	/// </summary>
	public static bool IsUnseen(ProfileDocument document, ComputedSourceDto state) =>
		state.Type == BuiltInSources.Program && !IsRunning(state)
		&& document.Activation is { Programs: { IsDefault: false, Length: 1 } programs, WhenUnfocused: not UnfocusedBehavior.KeepRunning }
		&& BuiltInSources.TextIn(state, Setting.Program) is { Length: > 0 } program && FileName(program).Equals(FileName(programs[0]), StringComparison.OrdinalIgnoreCase);

	private static string FileName(string program) => program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? program[..^4] : program;

	/// <summary>
	/// Whether the state is true with its axis at this position. Without the margin of the running one, which only
	/// says when it stops being true.
	/// </summary>
	public static bool IsInZone(ComputedSourceDto zone, double value) =>
		(value >= Number(zone, Setting.Min) && value <= Number(zone, Setting.Max)) != (zone.Inverted == true);

	/// <summary>Whether both work in the same way. The name makes no difference.</summary>
	public static bool IsSame(ComputedSourceDto? state, ComputedSourceDto? other) =>
		state is not null && other is not null && state.Type == other.Type && state.Package == other.Package
		&& state.Inverted == true == (other.Inverted == true) && JsonNode.DeepEquals(state.Settings, other.Settings);

	/// <summary>Another edge. It stops at the other one.</summary>
	public static ComputedSourceDto WithEdge(ComputedSourceDto zone, bool isEnd, double value)
	{
		var other = Number(zone, isEnd ? Setting.Min : Setting.Max) ?? value;

		// Adding zero turns -0 into 0.
		return With(zone, isEnd ? Setting.Max : Setting.Min, JsonValue.Create((isEnd ? Math.Max(other, value) : Math.Min(other, value)) + 0.0));
	}

	/// <summary>
	/// A zone of a route, for a state of the same axis. The route can read the axis in a range of its own, so the
	/// edges move to where they are in the axis' own. That the route presses outside of it is up to the route. Null if it has
	/// no axis that can be read.
	/// </summary>
	public static StateZone? OfRoute(ProfileDocument document, ZonesRouteDto route, ZoneDto zone, CustomKinds? kinds)
	{
		if (route.Source is not DeviceAxisSourceDto axis)
		{
			return route.Source is null or IUnsupportedDto ? null : new(route.Source, zone.Min, zone.Max, Inverted: false);
		}

		// With a deadzone, no range of the axis alone has the same positions.
		if (axis.Deadzone is not (null or 0.0) || RouteReading.Source(document, route, kinds) is not { } used)
		{
			return new(axis, zone.Min, zone.Max, Inverted: false);
		}

		var plain = new DeviceAxisSourceDto { Device = axis.Device, Axis = axis.Axis };
		var own = RouteReading.InModifier(document, plain, kinds);
		var (from, to) = (Move(zone.Min), Move(zone.Max));
		return new(plain, Math.Min(from, to), Math.Max(from, to), Inverted: false);

		double Move(double position) => Math.Round(AxisMath.Normalize(DetailsInput.Raw(position, used), own), 4) + 0.0;
	}

	internal static JsonNode? Node(AxisSourceDto source) => JsonSerializer.SerializeToNode(source, ProfileJsonContext.Default.AxisSourceDto);
	internal static JsonNode? Node(ButtonSourceDto source) => JsonSerializer.SerializeToNode(source, ProfileJsonContext.Default.ButtonSourceDto);
}
