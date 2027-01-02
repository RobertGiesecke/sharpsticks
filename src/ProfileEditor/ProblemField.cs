using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The field where a problem is fixed, by the id of its element. The list of problems leads there, and the field is red
/// for as long as it has the problem. <see cref="ProblemPlace"/> says on which part of the page it is.
/// </summary>
public static class ProblemField
{
	/// <summary>Where the details of a route choose its whole modifier.</summary>
	private const string Modifier = "curve-select";

	/// <summary>Null if the place has no field of its own for it.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="problem">The problem.</param>
	/// <param name="modeId">The mode that is shown. A button that cycles through modes is in the setup of each of them.</param>
	/// <param name="route">The route that is shown, for the problems of a shared curve. Null if the tab Modifiers shows it.</param>
	/// <param name="kinds">For the fields of settings that are set once, which an extension can have.</param>
	public static string? Of(ProfileDocument document, ProfileProblem problem, string modeId, RouteDto? route = null, CustomKinds? kinds = null)
	{
		var parts = ProblemPlace.Split(problem.Path);
		if (parts is [{ Name: ComputedInputs.Group }, { Name: var state }, { Name: "settings" }, { Name: BuiltInSources.Settings.Axis or BuiltInSources.Settings.Button }, ..] && States.Find(document, state) is not null)
		{
			// The details of a state have one button for what it reads. A custom type has a field for each of its settings.
			return PressWays.FieldOf(CustomText.FieldId($"{ComputedInputs.Path(state)}.settings.{BuiltInSources.Settings.How}"), Names(parts, 4)) ?? "state-input";
		}

		if ((SharedSettingPlace.FieldOf(document, kinds, problem) ?? AxisUse.FieldOf(problem) ?? CustomText.FieldOf(problem)) is { } known)
		{
			return known;
		}

		return parts switch
		{
			[{ Name: "routes", Index: { } index }, .. var rest] when document.Routes.OrEmpty() is var routes && index < routes.Length => OfRoute(document, routes[index], rest),
			[{ Name: "layers", Index: { } index }, .. var rest] when document.Layers.OrEmpty() is var layers && index < layers.Length => OfMode(document, layers[index], rest),
			[{ Name: "layerControls", Index: { } index }, { Name: not ("layer" or "layers") }, ..] when document.LayerControls.OrEmpty() is var controls && index < controls.Length =>
				OfSwitch(document, modeId, controls[index], Names(parts, 2)),
			[{ Name: "startsIn" }, ..] => StartMode.StartsInId,
			[{ Name: "pausedWhile" }, ..] => (document.PausedWhile is PressSourceDto ? PressWays.FieldOf(StartMode.PausedWhenId, Names(parts, 1)) : null) ?? StartMode.PausedId,
			[{ Name: "curves" }, { Name: var id }, .. var rest] => OfCurve(document, id, rest, route),
			[{ Name: ValueOutputEdits.Part }] when problem.Code == ProfileValidator.DuplicateValueOutput => "value-output-other",
			[{ Name: ValueOutputEdits.Part }, { Name: "rules", Index: { } rule }, { Name: "when" }, { Name: "source" }, _, ..] when problem.Code.StartsWith("press.", StringComparison.Ordinal) && PressWays.FieldOf($"rule-{Text(rule)}-counts", Names(parts, 4)) is { } counts => counts,
			[{ Name: ValueOutputEdits.Part }, { Name: "rules", Index: { } rule }, { Name: "when" }, ..] => $"rule-{Text(rule)}-when",
			[{ Name: ValueOutputEdits.Part, Index: { } output }, { Name: "rules", Index: { } rule }, { Name: "value" }, ..] => CustomText.FieldId($"{ValueOutputEdits.Part}[{Text(output)}].rules[{Text(rule)}].value"),
			[{ Name: ValueOutputEdits.Part }, { Name: "rules", Index: { } rule }, { Name: "zones" }, ..] => $"rule-{Text(rule)}-ends",
			[{ Name: ValueOutputEdits.Part }, { Name: "rules", Index: { } rule }] => $"rule-{Text(rule)}",
			[{ Name: "devices" }, _] => "device-assign",
			[{ Name: "devices" }, { Name: var device }, { Name: "axes" }, { Name: var axis }, { Name: "neutral" }, ..] => RestId(device, axis),
			[{ Name: "devices" }, { Name: var device }, { Name: "axes" }, { Name: var axis }, { Name: "ends" }, ..] => $"{AxisMeasuring.IdOf(device, axis)}-start",
			[{ Name: "outputs" }, _, { Name: "atStart" }, ..] => "at-start",
			[{ Name: "devices" }, _, { Name: "groups" }, { Name: var group }, ..] => GroupId(group),
			[{ Name: "outputs" }, _, { Name: "deviceId" }] => "device-assign",
			[{ Name: "outputs" }, _, { Name: "buttonCount" }] => "device-buttons",
			[{ Name: "outputs" }, _, { Name: "hatCount" }] => "device-hat-count",
			[{ Name: "activation" }, { Name: "programs", Index: { } program }] => ProgramId(program),
			[{ Name: CompanionEdits.Part, Index: { } companion }, ..] when document.Companions.OrEmpty() is var companions && companion < companions.Length => CustomText.FieldId($"{CompanionEdits.Part} {companions[companion].Key}"),
			_ => null,
		};
	}

	/// <summary>A button that switches modes, or goes back. An expression has its parts in the details.</summary>
	/// <param name="path">What the path has behind the button.</param>
	private static string? OfSwitch(ProfileDocument document, string modeId, LayerControlDto control, IEnumerable<string> path)
	{
		if (ModeBacks.FieldOf(document, modeId, control) is not { } button)
		{
			return null;
		}

		var list = control is PreviousLayerDto back ? ModeBacks.WhenId(ModeBacks.Of(document).IndexOf(back)) : ModeWhen(ModeTree.Controls(document, modeId).IndexOf(control));
		return (control.Source is not ExpressionSourceDto ? PressWays.FieldOf(list, path) : null) ?? button;
	}

	/// <summary>The range of an axis of a device.</summary>
	/// <param name="device">Its id in the profile.</param>
	/// <param name="axis">As the profile has it.</param>
	public static string RestId(string device, string axis) => $"rest-{device}-{axis}".ToLowerInvariant();

	/// <summary>The list that says when a button of a mode counts.</summary>
	/// <param name="control">Which button of the mode, from 0.</param>
	public static string ModeWhen(int control) => $"mode-when-{Text(control)}";

	/// <summary>The line of a group of inputs. It opens the group, whose parts are only shown then.</summary>
	public static string GroupId(string group) => $"group-{group}";

	/// <summary>The group of inputs that a problem is about, if the device has it. Its text is below the line of the group then. Null for all others.</summary>
	public static string? GroupOf(ProfileDocument document, ProfileProblem problem) =>
		ProblemPlace.Split(problem.Path) is [{ Name: "devices" }, { Name: var device }, { Name: "groups" }, { Name: var group }, ..]
		&& document.Devices?.GetValueOrDefault(device)?.Groups?.ContainsKey(group) == true ? group : null;

	/// <summary>A program that the profile starts with.</summary>
	public static string ProgramId(int index) => $"pf-program-{Text(index)}";

	/// <summary>Which side of a route's blend has the problem, because the details show one of them: true for the precision curve. Null if it isn't in one.</summary>
	public static bool? IsPrecision(ProfileProblem problem) => ProblemPlace.Split(problem.Path) switch
	{
		[{ Name: "routes" }, { Name: "modifier" }, { Name: "normal" }, ..] or [{ Name: "curves" }, _, { Name: "normal" }, ..] => false,
		[{ Name: "routes" }, { Name: "modifier" }, { Name: "precision" }, ..] or [{ Name: "curves" }, _, { Name: "precision" }, ..] => true,
		_ => null,
	};

	private static string? OfRoute(ProfileDocument document, RouteDto route, List<ProblemPlace.Part> rest)
	{
		if (rest.Count == 0)
		{
			return null;
		}

		if (StagePlace.Of(document, route, StagePlace.Names(rest)) is { } inside)
		{
			return inside.Field;
		}

		var (name, index) = rest[0];
		if (route is StepsRouteDto && StepsFields.IdOf(name) is { } ofSteps)
		{
			return rest.Count > 1 && rest[1].Name is "amount" or "unit" ? $"{ofSteps}-notches" : ofSteps;
		}

		switch (name)
		{
			case ModifierSlots.Lower or ModifierSlots.Upper:
				return rest.Count > 1 && rest[1].Name == "modifier" ? $"stage-select-{name}" : rest.Count > 1 && rest[1].Name == "invert" ? $"s-invert-{name}" : name == ModifierSlots.Lower ? "origin-out" : "origin-out2";
			case "splitAt":
				return "s-split";
			case "gap" or "travel":
				return $"s-{name}";
			case "source":
				return PickerRoutes.ButtonOf(route) is not null ? PressWays.FieldOf("p-when", Names(rest, 1)) ?? "origin-in" : rest.Count > 1 ? OfSource(rest[1].Name, "origin-in") : "origin-in";
			case "first" or "second":
				if (rest.Count > 1 && rest[1].Name == "modifier")
				{
					return $"stage-select{(name == "second" ? ModifierSlots.KeyOf(name) : null)}";
				}

				// The settings of both inputs share their fields, so only the input itself can be told apart.
				return rest.Count > 1 && rest[1].Name == "source" ? name == "first" ? "origin-in" : "origin-in2" : null;
			case "target" when rest.Count > 1 && rest[1].Name == "amount":
				return "p-notches";
			case "target" when rest.Count > 1 && rest[1].Name is "direction" or "speed" && route is ButtonRouteDto { Target: MouseMoveTargetDto }:
				return $"p-{rest[1].Name}";
			case "repeat":
				return rest.Count < 2 ? "macro-times" : rest[1].Name switch { "times" => "macro-times", "pauseMs" => "macro-pause", "settings" => "macro-settings", _ => "macro-repeat" };
			case "othersWait":
				return "macro-others-wait";
			case "target" or "coarse" or "increase":
				return "origin-out";
			case "fine" or "decrease":
				return "origin-out2";
			case "scale" or "offset" or "sensitivity":
				return $"p-{name}";
			case "fineScale":
				return "f-scale";
			case "fineDeadzone":
				return "f-deadzone";
			case "hysteresis":
				return "f-hysteresis";
			case "switchThreshold":
				return "f-threshold";
			case "overflow":
				return "f-overflow";
			case "switchAxes" when index is { } lever:
				return $"fine-lever-{Text(lever)}";
			case "onPress" or "onRelease" when index is { } action:
				return $"{(name == "onPress" ? "macro-press" : "macro-release")}-{Text(ProblemPlace.StepOf(ProblemPlace.StepsOf(document, route), name, action))}-{PartOfStep(rest)}";
			case "zones" when index is { } zone:
				return $"zone-{Text(zone)}-{(rest.Count < 2 ? "to" : OfZone(rest[1].Name, rest.Count > 2 ? rest[2].Name : null) ?? "to")}";
			case "modifier" when route is MergedAxisRouteDto:
				return $"stage-select{ModifierSlots.KeyOf(ModifierSlots.Result)}";
			case "modifier":
				return OfModifier(rest.GetRange(1, rest.Count - 1));
			default:
				return route is AbsoluteRelativeRouteDto && name is not ("id" or "layer" or "replaces") ? $"r-{name}" : null;
		}
	}

	/// <summary>What the id of a field of a zone ends with. Null if a setting has no field of its own.</summary>
	/// <param name="setting">As the zone has it.</param>
	/// <param name="inner">The setting in it.</param>
	public static string? OfZone(string setting, string? inner) => setting switch
	{
		"min" => "from",
		"max" => "to",
		"target" => inner is "amount" or "unit" ? "notches" : inner is "direction" or "speed" ? inner : "output",
		"mode" or "inverted" => "how",
		"pulseMs" => "tap",
		"settings" => "settings",
		"name" => "name",
		"includeMax" => "edge",
		"from" => "comes",
		_ => null,
	};

	private static IEnumerable<string> Names(List<ProblemPlace.Part> parts, int from) => parts.Skip(from).Select(static part => part.Name);

	private static string PartOfStep(List<ProblemPlace.Part> step) => step is not [_, { Name: var setting }, ..] ? "what" : setting switch
	{
		"amount" => "notches",
		"startOverAfterMs" => "startover",
		"to" => "position",
		"overMs" => "over",
		"volume" or "speed" or "voice" or "arguments" => setting,
		"workingFolder" => "folder",
		_ => "what",
	};

	/// <summary>The settings that belong to the input in the file have fields of their own on the page.</summary>
	private static string OfSource(string name, string origin) => name switch
	{
		"mode" => "p-range",
		"deadzone" => "p-deadzone",
		"countsPerUnit" => "p-counts",
		"recenter" => "p-center",
		_ => origin,
	};

	private static string? OfMode(ProfileDocument document, LayerDto mode, List<ProblemPlace.Part> rest) => rest switch
	{
		[{ Name: "base" }] => "mode-parent",
		[{ Name: "takesOverNothing" }] => "mode-alone",
		[{ Name: "onActivated" or "onDeactivated", Index: { } action } list, ..] =>
			$"{(list.Name == "onActivated" ? "mode-enter" : "mode-leave")}-{Text(ProblemPlace.StepOf(ProblemPlace.StepsOf(document, mode), list.Name, action))}-{PartOfStep(rest)}",
		_ => null,
	};

	/// <summary>A shared curve has its fields in its own details, and in those of a route that uses it for its whole modifier.</summary>
	private static string? OfCurve(ProfileDocument document, string id, List<ProblemPlace.Part> rest, RouteDto? route) =>
		route is null ? StagePlace.In(document, new CurveReferenceDto { Curve = id }, StagePlace.Names(rest))?.Field ?? (OfModifier(rest) is var field && field == Modifier ? "shared-name" : field)
		: RouteModifier.Get(route) is CurveReferenceDto { Curve: var used } shared && ProfileIds.Comparer.Equals(used, id) ? StagePlace.In(document, shared, StagePlace.Names(rest))?.Field ?? OfModifier(rest)
		: DetailsCurves.IsUsedBy(document, route, id) ? Modifier
		: null;

	private static string OfModifier(List<ProblemPlace.Part> rest) => rest switch
	{
		// The details show one side of a blend at a time, see IsPrecision.
		[{ Name: "normal" or "precision" }, { Name: "max" or "exponent" or "linearShare" or "saturation" } setting] => OfSetting(setting.Name),
		[{ Name: "normal" or "precision" } side, { Name: "steps", Index: { } step }, ..] => $"stage-step-{side.Name}-{Text(step)}-name",
		[{ Name: "normal" or "precision" }, ..] => "side-select",
		// The rows of the steps are always shown, whichever is selected.
		[{ Name: "steps", Index: { } step }, ..] => $"stage-step-{Text(step)}-name",
		[{ Name: "factors" }, ..] => "blend-lever",
		[{ Name: "max" or "exponent" or "linearShare" or "saturation" } setting] => OfSetting(setting.Name),
		_ => Modifier,
	};

	private static string OfSetting(string name) => name == "linearShare" ? "p-linear" : $"p-{name}";

	private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The fields on the page that have a problem now. A field asks for its own id while it is drawn, so the answer is kept
/// until something it depends on has changed.
/// </summary>
/// <param name="modifier">The selected shared modifier while the tab of those is open, which shows no route.</param>
public sealed class ProblemFields(Func<Workspace?> work, Func<Workspace, string?> device, Func<Workspace, bool> showsPrecision, Func<Workspace, string?>? modifier = null)
{
	private readonly record struct State(ProfileDocument Document, ImmutableArray<ProfileProblem> Problems, string Mode, string? Route, string? Device, bool ShowsPrecision, string? Modifier);

	private State _State;
	private HashSet<string> _Ids = [];

	/// <summary>For the attribute aria-invalid. Null leaves it out.</summary>
	public string? Invalid(string id)
	{
		if (work() is not { } shown || shown.Problems.IsEmpty)
		{
			return null;
		}

		var state = new State(shown.Document, shown.Problems, shown.LayerId, shown.RouteId, device(shown), showsPrecision(shown), modifier?.Invoke(shown));
		if (state != _State)
		{
			(_State, _Ids) = (state, Find(shown, state));
		}

		return _Ids.Contains(id) ? "true" : null;
	}

	/// <summary>Most ids are those of the pane and not of what it shows, so a problem only counts while its place is shown.</summary>
	private static HashSet<string> Find(Workspace work, State state)
	{
		var ids = new HashSet<string>();
		foreach (var problem in state.Problems)
		{
			if (problem.Severity != ProblemSeverity.Error || ProblemField.IsPrecision(problem) is { } side && side != state.ShowsPrecision)
			{
				continue;
			}

			var isShown = ProblemPlace.Split(problem.Path) switch
			{
				[{ Name: "curves" }, { Name: var id }, ..] when state.Modifier is not null => ProfileIds.Comparer.Equals(id, state.Modifier),
				[{ Name: "routes" }, ..] when state.Modifier is not null => false,
				[{ Name: "routes" }, ..] => problem.Ids is { IsDefaultOrEmpty: false } own && own[0] == state.Route,
				[{ Name: "layers" }, ..] => problem.Ids is { IsDefaultOrEmpty: false } own && ProfileIds.Comparer.Equals(own[0], state.Mode),
				[{ Name: "devices" or "outputs" }, ..] => ProblemPlace.Target(work, problem)?.Device == state.Device,
				_ => true,
			};
			if (isShown && ProblemField.Of(state.Document, problem, state.Mode, state.Modifier is null ? work.Route : null, work.Kinds) is { } field)
			{
				ids.Add(field);
			}
		}

		return ids;
	}
}
