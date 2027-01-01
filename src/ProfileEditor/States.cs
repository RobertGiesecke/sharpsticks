using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using Setting = SharpSticks.Profiles.BuiltInSources.Settings;

namespace SharpSticks.ProfileEditor;

/// <summary>A state in the lists.</summary>
/// <param name="Label">Its kind and number, such as "Zone 1".</param>
public sealed record StateEntry(string Id, ComputedSourceDto State, string Label);

/// <summary>A zone as a state has it: its edges are in the axis' own range.</summary>
public sealed record StateZone(AxisSourceDto Axis, double Min, double Max, bool Inverted);

/// <summary>
/// The states: true or false, and used like a button. An axis inside a zone, a program that runs or is in front,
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
	private static readonly ImmutableArray<(string Type, string Id, string Label)> Kinds =
	[
		(BuiltInSources.AxisZone, "zone", "Zone"),
		(BuiltInSources.Program, "program", "Program"),
		(BuiltInSources.ButtonState, "button", "Button"),
		(BuiltInSources.Expression, "expression", "Expression"),
	];

	public static bool Is(ComputedSourceDto source) => BuiltInSources.Find(source.Type, source.Package) is not null;

	public static ComputedSourceDto? Find(ProfileDocument document, string? id) => ComputedInputs.Find(document, id) is { } source && Is(source) ? source : null;

	/// <summary>All of them, the zones first and each kind by its numbers.</summary>
	public static ImmutableArray<StateEntry> All(ProfileDocument document)
	{
		if (document.Computed is not { IsEmpty: false } computed)
		{
			return [];
		}

		var all = ImmutableArray.CreateBuilder<StateEntry>();
		foreach (var kind in Kinds)
		{
			var entries = computed.Where(entry => entry.Value.Package is null && entry.Value.Type == kind.Type).ToList();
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
				.Select(entry => new StateEntry(entry.Value, computed[entry.Value], $"{kind.Label} {entry.Key.ToString(CultureInfo.InvariantCulture)}")));
		}

		return all.ToImmutable();
	}

	/// <summary>Such as "Zone 1".</summary>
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
				return $"{Source(BuiltInSources.AxisIn(state), "Missing axis")}{(isInverted ? " outside" : null)} {Edge(state, Setting.Min)} to {Edge(state, Setting.Max)}";
			case BuiltInSources.Program:
				return $"{(BuiltInSources.TextIn(state, Setting.Program) is { Length: > 0 } program ? program : "No program")}{(isInverted ? " not" : null)} {(IsRunning(state) ? "running" : "in front")}";
			case BuiltInSources.Expression:
				return Tree(state) is { } tree ? ExpressionText.Describe(document, tree, depth) : "Missing expression";
			default:
				var button = Source(BuiltInSources.ButtonIn(state), "Missing button");
				return IsHeld(state) ? $"{button}{(isInverted ? " not" : null)} held" : $"{button} switched {(isInverted ? "off" : "on")}";
		}

		string Source(object? source, string missing)
		{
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

	/// <summary>A button that each press switches on or off.</summary>
	public static bool IsToggle(ComputedSourceDto state) => state.Type == BuiltInSources.ButtonState && !IsHeld(state);

	/// <summary>A setting that is a number. Null if it is none.</summary>
	public static double? Number(ComputedSourceDto state, string setting) =>
		// Not with TryGetValue: a value that was made of an int is none of a double.
		state.Settings[setting] is JsonValue value && value.GetValueKind() == JsonValueKind.Number
		&& double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

	/// <summary>The axis or the button that it reads. Null for a program, and if it can't be read.</summary>
	public static object? Input(ComputedSourceDto state) => state.Type switch
	{
		BuiltInSources.AxisZone => BuiltInSources.AxisIn(state),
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
		_ => null,
	};

	/// <summary>The axis with the range in which the edges of its zones are.</summary>
	public static AxisSourceDto Reading(ProfileDocument document, AxisSourceDto axis, CustomKinds? kinds) =>
		RouteReading.InModifier(document, axis, kinds);

	/// <summary>The states that read this axis or button themselves.</summary>
	public static IEnumerable<StateEntry> Of(ProfileDocument document, object control) => All(document).Where(entry => Input(entry.State)?.Equals(control) == true);

	/// <summary>What makes an expression true. One that is turned around as a whole is so in its parts here. Null if it can't be read.</summary>
	public static ButtonSourceDto? Tree(ComputedSourceDto state) => BuiltInSources.ConditionIn(state) is { } tree ? ExpressionTree.Tidy(state.Inverted == true ? Expressions.Not(tree) : tree) : null;

	// Everything below changes the profile.

	/// <param name="id">See <see cref="NewExpressionId"/>, if something has to know it before. Null makes one.</param>
	public static (ProfileDocument Document, string Id) AddExpression(ProfileDocument document, ButtonSourceDto tree, string? id = null) =>
		Add(document, BuiltInSources.Expression, isInverted: false, new() { [Setting.Condition] = Node(tree) }, id);

	public static string NewExpressionId(ProfileDocument document) => ModeEdits.NewId(document, "expression");

	public static ComputedSourceDto WithTree(ComputedSourceDto state, ButtonSourceDto tree) => With(state, Setting.Condition, Node(tree)) with { Inverted = null };

	/// <summary>A state for the top of an axis, or the one that is there already.</summary>
	public static (ProfileDocument Document, string Id) AddZone(ProfileDocument document, AxisSourceDto axis)
	{
		// One that rests at an end has all its travel above 0, so the same share of it is a smaller number.
		var restsAtEnd = axis is DeviceAxisSourceDto device && AxisReading.RestingEnd(document.Devices, device) is not null;
		return CopyZone(document, new(axis, restsAtEnd ? 0.9 : 0.8, 1.0, Inverted: false));
	}

	/// <summary>A state for this zone, or the one that is there already.</summary>
	public static (ProfileDocument Document, string Id) CopyZone(ProfileDocument document, StateZone zone) => FindZone(document, zone) is { } known
		? (document, known.Id)
		: Add(document, BuiltInSources.AxisZone, zone.Inverted, new()
		{
			[Setting.Axis] = Node(zone.Axis), [Setting.Min] = zone.Min, [Setting.Max] = zone.Max,
		});

	public static StateEntry? FindZone(ProfileDocument document, StateZone zone) => All(document).FirstOrDefault(entry =>
		entry.State.Type == BuiltInSources.AxisZone && entry.State.Inverted == true == zone.Inverted
		&& Number(entry.State, Setting.Min) == zone.Min && Number(entry.State, Setting.Max) == zone.Max
		&& BuiltInSources.AxisIn(entry.State) == zone.Axis);

	/// <summary>All zones with their edges in the same range of the same axis as this one, with itself. Only it alone if it has no axis.</summary>
	public static ImmutableArray<StateEntry> OnSameAxis(ProfileDocument document, string id, CustomKinds? kinds)
	{
		var all = All(document);
		return Find(document, id) is not { } state ? []
			: [..all.Where(entry => ProfileIds.Comparer.Equals(entry.Id, id) || BuiltInSources.AxisIn(state) is { } axis && entry.State.Type == BuiltInSources.AxisZone
				&& BuiltInSources.AxisIn(entry.State) is { } other && ZoneLinks.AreTogether(document, axis, other, kinds))];
	}

	/// <summary>
	/// More zones on the axis of this one: they share its widest free part. If nothing is free, the widest zone is divided.
	/// </summary>
	public static ProfileDocument AddZones(ProfileDocument document, string id, int count, ZoneStrip strip, CustomKinds? kinds)
	{
		var there = OnSameAxis(document, id, kinds);
		var axis = BuiltInSources.AxisIn(Find(document, id)!)!;
		var (divided, end, added) = AxisZoneEdits.Share([..there.Select(entry => (Number(entry.State, Setting.Min) ?? strip.Lowest, Number(entry.State, Setting.Max) ?? strip.Highest, entry.State.Inverted == true))], count, strip);
		if (divided >= 0)
		{
			document = ComputedInputs.Change(document, there[divided].Id, state => With(state, Setting.Max, end));
		}

		foreach (var (min, max) in added)
		{
			(document, _) = Add(document, BuiltInSources.AxisZone, isInverted: false, new() { [Setting.Axis] = Node(axis), [Setting.Min] = min, [Setting.Max] = max });
		}

		return document;
	}

	/// <summary>A state for the program that the profile is for.</summary>
	public static (ProfileDocument Document, string Id) AddProgram(ProfileDocument document) => AddProgram(document, document.Activation?.Programs.OrEmpty().FirstOrDefault() ?? string.Empty);

	public static (ProfileDocument Document, string Id) AddProgram(ProfileDocument document, string program) => Add(document, BuiltInSources.Program, isInverted: false, new()
	{
		[Setting.Program] = program, [Setting.When] = Setting.Focused,
	});

	/// <summary>A state that a button switches on and off, or the one that this button has already.</summary>
	public static (ProfileDocument Document, string Id) AddButton(ProfileDocument document, ButtonSourceDto button) => Of(document, button).FirstOrDefault() is { } known
		? (document, known.Id)
		: Add(document, BuiltInSources.ButtonState, isInverted: false, new() { [Setting.Button] = Node(button), [Setting.How] = Setting.Toggle });

	private static (ProfileDocument Document, string Id) Add(ProfileDocument document, string type, bool isInverted, JsonObject settings, string? id = null)
	{
		var kind = Kinds.First(kind => kind.Type == type);
		var used = All(document).Where(entry => entry.State.Type == type).Select(entry => int.Parse(entry.Label.AsSpan(kind.Label.Length + 1), CultureInfo.InvariantCulture));
		id ??= ModeEdits.NewId(document, string.Create(CultureInfo.InvariantCulture, $"{kind.Id}{Free(used)}"));
		var state = new ComputedSourceDto { Type = type, Inverted = isInverted ? true : null, Settings = settings };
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

	/// <summary>Reads another axis or button. The edges of a zone stay, as far as the range of the other axis has them.</summary>
	public static ProfileDocument WithInput(ProfileDocument document, string id, object source, CustomKinds? kinds) => ComputedInputs.Change(document, id, state =>
	{
		if (source is not AxisSourceDto axis)
		{
			return With(state, Setting.Button, Node((ButtonSourceDto)source)!);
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

	private static JsonNode? Node(AxisSourceDto source) => JsonSerializer.SerializeToNode(source, ProfileJsonContext.Default.AxisSourceDto);
	private static JsonNode? Node(ButtonSourceDto source) => JsonSerializer.SerializeToNode(source, ProfileJsonContext.Default.ButtonSourceDto);
}
