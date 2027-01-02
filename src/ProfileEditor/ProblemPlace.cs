using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Where a problem is, in the words of the page, and where the page shows it. The validator names the place as the
/// file has it ("layers[3].onActivated[0].button"), which nobody who uses the editor has ever seen. Every part of
/// the page that names the place of a problem asks here.
/// </summary>
public static class ProblemPlace
{
	/// <param name="Words">"Landing, on entering, step 1".</param>
	/// <param name="Place">Null if no part of the page shows it.</param>
	public readonly record struct Found(string Words, Place? Place);

	public static Found Of(Workspace work, ProfileProblem problem) => new(Words(work, problem.Path), Target(work, problem));

	internal const string DevicePrefix = "device/";
	internal const string OutputPrefix = "output/";

	/// <summary>
	/// Where a problem can be fixed. Null if no part of the page shows it.
	/// </summary>
	public static Place? Target(Workspace work, ProfileProblem problem)
	{
		var document = work.Document;
		var place = new Place { Profile = work.ProfileId, Mode = work.Layer.Id };
		var end = problem.Path.AsSpan().IndexOfAny('.', '[');
		var part = end < 0 ? problem.Path : problem.Path[..end];
		var id = problem.Ids.IsDefaultOrEmpty ? null : problem.Ids[0];
		if (problem.Code == "connection.value")
		{
			// What it lacks is not in the profile. The message starts with the type of the connection.
			return place with { Tab = EditorTab.Profile, Extension = ConnectionProblems.TypeOf(work, problem)?.Package };
		}

		switch (part)
		{
			case "routes" when document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route:
				var inRoute = StagePlace.Names(Split(problem.Path).Skip(1));
				return place with { Mode = route.Layer, Route = route.Id, Stage = StagePlace.Of(document, route, inRoute)?.Stage ?? ModifierSlots.OpenedFor(route, inRoute) };
			case "layers" when id is not null:
				return place with { Mode = id };
			case "layerControls" when document.LayerControls.OrEmpty().FirstOrDefault(control => ProfileIds.Comparer.Equals(control.Id, id)) is { } control:
				// The button is part of the setup of the mode it switches to.
				var mode = control switch
				{
					HoldLayerDto hold => hold.Layer,
					CycleLayersDto cycle => cycle.Layers.OrEmpty().FirstOrDefault(),
					// It is in the setup of every mode.
					PreviousLayerDto => place.Mode,
					_ => null,
				};
				return place with { Mode = mode ?? LayerDto.MainId };
			case "curves" when id is not null && document.Curves?.GetValueOrDefault(id) is { } shared:
				return PlaceText.OfModifier(work, id) with { Stage = StagePlace.In(document, shared, StagePlace.Names(Split(problem.Path).Skip(2)))?.Stage };
			case ComputedInputs.Group when DirectSources.IsDirect(id):
				return DirectOffers.ReaderOf(work, id!) ?? place with { Tab = EditorTab.Profile };
			case ComputedInputs.Group when States.Find(document, id) is not null:
				return PickerStates.PlaceOf(work, id!) with { Mode = place.Mode };
			case ComputedInputs.Group when id is not null:
				return place with { Tab = EditorTab.Inputs, Group = ComputedInputs.GroupOf(document, id), Origin = ComputedInputs.Origin(id) };
			case ValueOutputEdits.Part when id is not null:
				return place with { Tab = EditorTab.Outputs, Group = ControlsModel.ExtensionsGroup, Origin = ValueOutputEdits.Origin(id) };
			case "devices" when id is not null:
				return place with { Tab = EditorTab.Devices, Device = DevicePrefix + id };
			case "outputs" when id is not null && Split(problem.Path) is [_, _, { Name: "atStart" }, { Name: var started }, ..] && ControlNames.TryParseAxis(started, out var axis):
				return place with { Tab = EditorTab.Outputs, Group = ControlsModel.DeviceGroup(id), Origin = ControlsModel.Label(axis) };
			case "outputs" when id is not null:
				return place with { Tab = EditorTab.Devices, Device = OutputPrefix + id };
			case "layers" or "routes" or "layerControls":
				return place;
			case "curves":
				return null;
			default:
				return place with { Tab = EditorTab.Profile };
		}
	}

	/// <summary>
	/// The first route that uses a shared curve: the details show the curve of a route. With the part of its
	/// modifier that has the curve, if that is not what the details show first.
	/// </summary>
	public static Place? OfCurve(Workspace work, string id)
	{
		foreach (var route in work.Document.Routes.OrEmpty())
		{
			if (DetailsCurves.IsUsedBy(work.Document, route, id))
			{
				return new() { Profile = work.ProfileId, Mode = route.Layer, Route = route.Id, Stage = DetailsCurves.StageOf(work.Document, route, id) };
			}
		}

		return null;
	}

	/// <summary>One part of a path: a name, a key of a map, or a name with a place in a list.</summary>
	internal readonly record struct Part(string Name, int? Index);

	/// <summary>The place a path of the profile's file names, by the names the user gave and the words of the panes.</summary>
	public static string Words(Workspace work, string path)
	{
		var parts = Split(path);
		if (parts.Count == 0)
		{
			return "Profile";
		}

		if (SharedSettingPlace.Words(work, path) is { } shared)
		{
			return shared;
		}

		var document = work.Document;
		var words = new List<string>();
		var root = parts[0];
		var key = parts.Count > 1 ? parts[1].Name : null;
		switch (root.Name)
		{
			case "routes" when root.Index is { } index && document.Routes.OrEmpty() is var routes && index < routes.Length:
				words.Add(new RouteText(document).Title(routes[index]));
				if (routes[index] is MergedAxisRouteDto && parts is [_, { Name: "modifier" }, ..])
				{
					// Its inputs have a curve each too.
					words.Add("what comes out");
				}

				AddRest(words, document, parts, 1, StepsOf(document, routes[index]));
				break;
			case "layers" when root.Index is { } index && document.Layers.OrEmpty() is var layers && index < layers.Length:
				words.Add(ModeTree.Name(layers[index]));
				AddRest(words, document, parts, 1, StepsOf(document, layers[index]), isMode: true);
				break;
			case "layers" when root.Index is null:
				words.Add("Modes");
				break;
			case "layerControls" when root.Index is { } index && document.LayerControls.OrEmpty() is var controls && index < controls.Length:
				words.Add(Switch(document, controls[index]));
				break;
			case "curves" when key is not null && document.Curves?.GetValueOrDefault(key) is { } curve:
				words.Add($"Curve {SharedModifiers.Name(document, curve)}");
				AddRest(words, document, parts, 2);
				break;
			case ComputedInputs.Group when key is not null && ComputedInputs.Find(document, key) is { } computed:
				words.Add(DirectSources.IsDirect(key) ? CustomNames.Direct(document, computed).Full : $"{(States.Is(computed) ? "State" : "Computed input")} {ComputedInputs.Name(document, computed)}");
				AddRest(words, document, parts, 2);
				break;
			case ValueOutputEdits.Part when root.Index is { } index && ValueOutputEdits.All(document) is var valued && index < valued.Length:
				words.Add(ValueOutputEdits.Name(document, valued[index]));
				AddRest(words, document, parts, 1);
				break;
			case "devices" when key is not null:
				words.Add($"Device {Device(document, key)}");
				AddDevice(words, document.Devices?.GetValueOrDefault(key), parts);
				break;
			case "outputs" when key is not null:
				words.Add($"Output device {document.Outputs?.GetValueOrDefault(key)?.Name ?? key}");
				AddOutput(words, parts);
				break;
			case "activation":
				words.Add("Starts with a program");
				if (parts.Count > 1 && parts[1] is { Name: "programs", Index: { } program })
				{
					words.Add(Numbered("program", program));
				}
				else if (key == "whenUnfocused")
				{
					words.Add("out of focus");
				}

				break;
			case "startsIn":
				words.Add(StartMode.StartsInLabel);
				break;
			case "pausedWhile":
				words.Add(StartMode.PausedLabel);
				AddRest(words, document, parts, 1);
				break;
			case "packages":
				words.Add(root.Index is { } package && document.Packages.OrEmpty() is var packages && package < packages.Length ? $"Extension {packages[package].Id}" : "Extensions");
				AddRest(words, document, parts, 1);
				break;
			case CompanionEdits.Part when CompanionEdits.At(work, path) is { } companion:
				words.Add(companion.Text);
				AddRest(words, document, parts, 1);
				break;
			case "readBack":
				words.Add(root.Index is { } mark ? $"{ReadBackMarks.Title}, {Numbered("mark", mark)}" : ReadBackMarks.Title);
				break;
			default:
				// Something the page has no part for, or a list that is shorter than the path says.
				words.Add("Profile");
				AddRest(words, document, parts, 0, keepsAll: true);
				break;
		}

		return string.Join(", ", words);
	}

	internal static List<Part> Split(string path)
	{
		var parts = new List<Part>();
		foreach (var piece in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
		{
			var open = piece.IndexOf('[');
			if (open < 0)
			{
				parts.Add(new(piece, null));
				continue;
			}

			// "steps[2][0]" is a list in a list.
			var name = piece[..open];
			foreach (var number in piece[open..].Split(['[', ']'], StringSplitOptions.RemoveEmptyEntries))
			{
				parts.Add(new(name, int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : null));
				name = string.Empty;
			}
		}

		return parts;
	}

	/// <summary>The steps of a list as the user counts them: a tap is one step and three actions in the file.</summary>
	internal static Func<string, ImmutableArray<ModeStep>>? StepsOf(ProfileDocument document, RouteDto route) => route is MacroRouteDto macro
		? list => ModeSteps.Read(document, list == "onPress" ? macro.OnPress : macro.OnRelease)
		: null;

	internal static Func<string, ImmutableArray<ModeStep>> StepsOf(ProfileDocument document, LayerDto layer) =>
		list => ModeSteps.Read(document, list == "onActivated" ? layer.OnActivated : layer.OnDeactivated);

	/// <summary>The place of an action's step in its list, as the page has it.</summary>
	internal static int StepOf(Func<string, ImmutableArray<ModeStep>>? steps, string list, int action)
	{
		if (steps?.Invoke(list) is { IsDefaultOrEmpty: false } known)
		{
			var first = 0;
			for (var step = 0; step < known.Length; step++)
			{
				first += known[step].Actions.Length;
				if (action < first)
				{
					return step;
				}
			}
		}

		return action;
	}

	private static string Numbered(string what, int index) => string.Create(CultureInfo.InvariantCulture, $"{what} {index + 1}");

	/// <param name="start">The first part after the one that is named already.</param>
	/// <param name="steps">The steps of a list of the item, by the list's name in the file.</param>
	/// <param name="isMode">The item is a mode.</param>
	/// <param name="keepsAll">Nothing is known about the place, so every part says something.</param>
	private static void AddRest(List<string> words, ProfileDocument document, List<Part> parts, int start, Func<string, ImmutableArray<ModeStep>>? steps = null,
		bool isMode = false, bool keepsAll = false)
	{
		for (var at = start; at < parts.Count; at++)
		{
			var (name, index) = parts[at];
			string? word;
			switch (name)
			{
				case "onPress" or "onRelease" or "onActivated" or "onDeactivated" when at == start && !keepsAll:
					words.Add(name switch { "onPress" => "on press", "onRelease" => "on release", "onActivated" => "on entering", _ => "on leaving" });
					word = index is { } action ? Numbered("step", StepOf(steps, name, action)) : null;
					break;
				case "values" or "settings" when at + 1 < parts.Count && !keepsAll:
					// The next part is a setting of a custom type, by the name its code gave it.
					at++;
					word = Setting(parts[at].Name) + (parts[at].Index is { } entry ? $" {entry + 1}" : null);
					break;
				// The lever is in the row of the curve, but nobody looks for it inside of one. The input of a lever is the lever.
				case "modifier" when at + 1 < parts.Count && parts[at + 1].Name == "factors" && !keepsAll:
				case "source" when at > start && parts[at - 1].Name is "factors" or "switchAxes" or "first" or "second" && !keepsAll:
					word = null;
					break;
				// How an axis is read is chosen where the axis is, and the message says that it is about that.
				case "base" when !(isMode && at == start) && !keepsAll:
					word = null;
					break;
				// What is chosen there. The part before says where.
				case "id" or "curve" or "device" or "axis" or "button" or "output" or "hat" or "direction" or "program" or "condition" or "key" or "kind" or "value" or "route" when !keepsAll:
					word = null;
					break;
				case "":
					word = index is { } inner ? Numbered("entry", inner) : null;
					break;
				default:
					word = Known(name, index, isMode && at == start) ?? (index is { } number ? Numbered(Setting(name), number) : Setting(name));
					break;
			}

			// "input, input" for the computed input of an input.
			if (word is not null && (words.Count == 0 || !words[^1].EndsWith(word, StringComparison.Ordinal)))
			{
				words.Add(word);
			}
		}
	}

	/// <summary>The parts that have a word of their own in the panes. Null for a plain setting.</summary>
	private static string? Known(string name, int? index, bool isOfMode) => name switch
	{
		"source" => "input",
		"target" => "output",
		"first" => "first input",
		"second" => "second input",
		"coarse" => "coarse output",
		"fine" => "fine output",
		"increase" => "output for more",
		"decrease" => "output for less",
		ModifierSlots.Lower => "lower half",
		ModifierSlots.Upper => "upper half",
		"layer" => "mode",
		"layers" => index is { } mode ? Numbered("mode", mode) : "modes",
		"zones" => index is { } zone ? Numbered("zone", zone) : "zones",
		"rules" => index is { } rule ? Numbered("rule", rule) : "rules",
		"replaces" => "override",
		"blocks" => index is { } block ? Numbered("block", block) : "blocks",
		"base" when isOfMode => "parent",
		"mode" => "range",
		"modifier" => "curve",
		"normal" => "normal curve",
		"precision" => "precision curve",
		"factorCurve" => "curve of the lever",
		"factors" => index is > 0 and var lever ? Numbered("lever", lever) : "lever",
		"pressed" => "while pressed",
		"notPressed" => "while not pressed",
		"steps" => index is { } step ? Numbered("step", step) : "steps",
		"buttons" => index is { } button ? Numbered("button", button) : "buttons",
		"overflow" => "larger values while pulled",
		CurveTunes.FadeStart => "fades from",
		CurveTunes.FadeEnd => "fades to",
		CurveTunes.LeverSmoothing => "smooth lever",
		"switchAxes" => index is { } axis ? Numbered("switch", axis) : "switches",
		"recenter" => "center with",
		"countsPerUnit" => "counts for full",
		"how" => "when",
		"while" => "pressed while",
		"pulseMs" => "tap",
		"onPress" => "on press",
		"onRelease" => "on release",
		"onActivated" => "on entering",
		"onDeactivated" => "on leaving",
		_ => null,
	};

	/// <summary>"offsetDecayMs" is "offset decay", "fineScale" is "fine scale".</summary>
	private static string Setting(string name)
	{
		var words = CustomText.Words(name.Length > 2 && name.EndsWith("Ms", StringComparison.Ordinal) ? name[..^2] : name);
		return words.Length == 0 ? words : char.ToLowerInvariant(words[0]) + words[1..];
	}

	private static void AddDevice(List<string> words, DeviceDto? device, List<Part> parts)
	{
		if (parts.Count < 4)
		{
			return;
		}

		var control = parts[3].Name;
		switch (parts[2].Name)
		{
			case "axes":
				words.Add($"axis {AxisWords(control)}");
				if (parts.Count > 4 && parts[4].Name == "neutral")
				{
					words.Add("rests at");
				}
				else if (parts.Count > 4 && parts[4].Name == "ends")
				{
					words.Add("measured ends");
				}

				break;
			case "buttons":
				words.Add($"button {control}");
				break;
			case "hats":
				words.Add($"hat {control}");
				if (parts.Count > 5 && parts[4].Name == "directions")
				{
					words.Add($"direction {parts[5].Name}");
				}

				break;
			case "groups" when device?.Groups?.GetValueOrDefault(control) is { } group:
				// "Hat 2 right", as the inputs of the group are called.
				var part = parts.Count > 5 && parts[4].Name == "parts" ? parts[5].Name : null;
				words.Add(InputNames.OfGroup(device, control) + (part is null ? null : $" {GroupParts.Find(group.Kind, part)?.Word ?? $"“{part}”"}"));
				break;
		}
	}

	private static void AddOutput(List<string> words, List<Part> parts)
	{
		if (parts.Count < 3)
		{
			return;
		}

		var control = parts.Count > 3 ? parts[3].Name : string.Empty;
		words.Add(parts[2].Name switch
		{
			"deviceId" => "device number",
			"buttonCount" => "number of buttons",
			"buttonNames" => $"name of button {control}",
			"hatCount" => "number of hats",
			"hatNames" => parts.Count > 5 ? $"name of hat {control}, direction {parts[5].Name}" : $"names of hat {control}",
			"axisNames" => $"name of axis {AxisWords(control)}",
			"smoothed" => $"smoothing of axis {AxisWords(control)}",
			"atStart" => $"axis {AxisWords(control)} at the start",
			"whilePaused" => $"axis {AxisWords(control)} while paused",
			var other => Setting(other),
		});
	}

	private static string AxisWords(string name) => Enum.TryParse<Axis>(name, ignoreCase: true, out var axis) && Enum.IsDefined(axis) ? RouteText.AxisName(axis) : $"“{name}”";

	private static string Device(ProfileDocument document, string alias) =>
		document.Devices?.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, alias)) is { Key: not null, Value.Name: { Length: > 0 } name } ? name : alias;

	/// <summary>The button of a mode: "Button that switches to Gimbals". Or its expression: "When Gimbals is active".</summary>
	private static string Switch(ProfileDocument document, LayerControlDto control)
	{
		var layers = document.Layers.OrEmpty();
		var modes = control switch
		{
			HoldLayerDto hold => ModeTree.Name(layers, hold.Layer),
			CycleLayersDto cycle => string.Join(", ", cycle.Layers.OrEmpty().Select(layer => ModeTree.Name(layers, layer))),
			PreviousLayerDto => "the mode before",
			_ => string.Empty,
		};
		return control.Source is ExpressionSourceDto ? $"When {(modes.Length > 0 ? modes : "a mode")} is active" : modes.Length > 0 ? $"Button that {(control is PreviousLayerDto ? "goes back" : "switches")} to {modes}" : "Button that switches modes";
	}
}
