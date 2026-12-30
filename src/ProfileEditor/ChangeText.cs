using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A change of a profile in the user's words.</summary>
/// <param name="Item">The route, curve, mode or device.</param>
/// <param name="Setting">Empty if it is about the whole item.</param>
public sealed record ChangeText(string Item, string Setting)
{
	/// <summary>In one line, for where there is no table.</summary>
	public string Label => Setting.Length > 0 ? $"{Item}, {Setting}" : Item;

	/// <summary>The input or output that the item is called like. Null if it is something else or isn't in this window's profile.</summary>
	public Endpoint? End { get; init; }

	/// <param name="ours">What this window shows.</param>
	/// <param name="theirs">Where the change was made. It may have items that are new.</param>
	public static ChangeText Of(ProfileDocument ours, ProfileDocument theirs, ProfileChange change)
	{
		var path = change.Path;
		var id = path.Length > 1 ? path[1] : string.Empty;
		var item = path[0] switch
		{
			"routes" when id.Length > 0 => Find(document => document.Routes?.FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route
				? new RouteText(document).Title(route)
				: null, "Route"),
			"curves" when id.Length > 0 => Find(document => document.Curves?.GetValueOrDefault(id)?.Name, "Curve"),
			"computed" when id.Length > 0 => Find(document => document.Computed?.GetValueOrDefault(id) is { } source ? ComputedInputs.Name(document, source) : null, "Computed input"),
			"layers" when id.Length > 0 => Find(document => ModeTree.Find(document.Layers ?? [], id) is { } layer ? ModeTree.Name(layer) : null, "Mode"),
			"layerControls" when id.Length > 0 => Find(document => document.LayerControls?.FirstOrDefault(control => ProfileIds.Comparer.Equals(control.Id, id)) is { } control
				? Switch(document, control)
				: null, "Mode switch"),
			// An ignored one is not among the devices in effect.
			"devices" when id.Length > 0 => Find(document => document.Devices?.GetValueOrDefault(id)?.Name ?? document.Followed?.Own?.GetValueOrDefault(id)?.Name
				?? document.Followed?.Library?.GetValueOrDefault(id)?.Name, "Device"),
			"outputs" when id.Length > 0 => Find(document => document.Outputs?.GetValueOrDefault(id) is { } output ? output.Name ?? $"vJoy {output.DeviceId}" : null, "Output"),
			"name" => "Profile name",
			"layers" => "Modes",
			"deviceFile" => "Device library",
			"ui" => id == EditorSession.ImportDoneKey ? "Summary of the import" : "Settings of the editor",
			var other => CustomText.Words(other),
		};

		// The item's own ids say nothing. What is in a source, target or modifier is named by its last part.
		var setting = PictureSetting(ours, theirs, change) ?? (IsTabOrder(change) ? TabOrder : null) ?? (change.IsOrder ? "Order" : path.Length > 2 ? SettingOf(ours, theirs, path) : string.Empty);
		return new(item, setting) { End = id.Length > 0 ? EndOf(ours, path[0], id) : null };

		string Find(Func<ProfileDocument, string?> name, string otherwise) => name(ours) ?? name(theirs) ?? otherwise;
	}

	/// <summary>The button of a mode, like a route: "Gimbal button → Gimbals".</summary>
	private static string Switch(ProfileDocument document, LayerControlDto control)
	{
		var layers = document.Layers ?? [];
		var modes = control switch
		{
			HoldLayerDto hold => ModeTree.Name(layers, hold.Layer),
			CycleLayersDto cycle => string.Join(", ", cycle.Layers.Select(layer => ModeTree.Name(layers, layer))),
			_ => string.Empty,
		};
		return $"{new RouteText(document).Source(control.Source).Full} → {modes}";
	}

	/// <summary>What a mode does when it starts or ends, or a macro, in the words of its own pane: "release Fire", "tap Landing gear". Null if the path is about something else.</summary>
	/// <param name="path">As in <see cref="ProfileChange.Path"/>.</param>
	internal static ImmutableArray<string>? Steps(ProfileDocument document, ImmutableArray<string> path)
	{
		ImmutableArray<MacroActionDto>? actions;
		switch (path)
		{
			case ["layers", var mode, "onActivated" or "onDeactivated"]:
				var layer = ModeTree.Find(document.Layers ?? [], mode);
				actions = path[2] == "onActivated" ? layer?.OnActivated : layer?.OnDeactivated;
				break;
			case ["routes", var id, "onPress" or "onRelease"]:
				var macro = document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) as MacroRouteDto;
				actions = path[2] == "onPress" ? macro?.OnPress : macro?.OnRelease;
				break;
			default:
				return null;
		}

		return [..ModeSteps.Read(document, actions).Select(static step => step.Text.Length == 0 ? step.What : $"{char.ToLowerInvariant(step.Text[0])}{step.Text[1..]} {step.What}".TrimEnd())];
	}

	/// <summary>Steps in one line.</summary>
	internal static string Join(ImmutableArray<string> steps) => steps.IsEmpty ? "nothing" : string.Join(", ", steps);

	/// <summary>What a mode blocks: routes by the name of their output, inputs by their own.</summary>
	private static string Blocks(ProfileDocument document, ImmutableArray<BlockDto>? blocks)
	{
		var text = new RouteText(document);
		return blocks is { IsDefaultOrEmpty: false } list
			? string.Join(", ", list.Select(block => block switch
			{
				{ Route: { } id } => document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route ? text.Name(route) : "a part of a route",
				{ Axis: { } axis } => $"all of {text.Source(axis).Full}",
				{ Button: { } button } => $"all of {text.Source(button).Full}",
				_ => "nothing",
			}))
			: "nothing";
	}

	/// <summary>What a route or a computed input is called like. Null if the profile doesn't have it.</summary>
	/// <param name="part">The part of the profile it is in, such as "routes".</param>
	internal static Endpoint? EndOf(ProfileDocument document, string part, string id)
	{
		var text = new RouteText(document);
		return part switch
		{
			"routes" when document.Routes?.FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route =>
				text.Outputs(route) is { IsEmpty: false } outputs ? outputs[0] : text.Line(route).Input,
			"computed" => text.Source(new ComputedAxisSourceDto { Source = id }),
			_ => null,
		};
	}

	public const string TabOrder = "Place among the device tabs";
	public const string Pictures = "Pictures";

	/// <summary>The user has moved the device's tab (<see cref="DevicesEdits.MoveInput"/>). The number itself says nothing to anybody.</summary>
	public static bool IsTabOrder(ProfileChange change) => change.Path is ["devices", _, "ui", ..] path && path.Length switch
	{
		3 => OnlyOrder(change.Before) && OnlyOrder(change.After) && (change.Before ?? change.After) is not null,
		4 => path[3] == DevicesEdits.OrderKey,
		_ => false,
	};

	/// <summary>The place of the tab is among what a change of all the editor's data of a device came or went with.</summary>
	public static bool HasTabOrder(ProfileChange change) => (change.Before ?? change.After) is { } json && JsonNode.Parse(json) is JsonObject items && items.ContainsKey(DevicesEdits.OrderKey);

	private static bool OnlyOrder(string? json) => json is null || JsonNode.Parse(json) is JsonObject items && items.All(static item => item.Key == DevicesEdits.OrderKey);

	/// <summary>A picture of a device or a zone on it, by the picture's name and the zone's control. Null for everything else.</summary>
	private static string? PictureSetting(ProfileDocument ours, ProfileDocument theirs, ProfileChange change)
	{
		var path = change.Path;
		if (path.Length < 4 || path[0] != "devices" || path[2] != "ui" || path[3] != DevicePictures.Key)
		{
			return null;
		}

		if (path.Length == 4)
		{
			return change.IsOrder ? "Order of the pictures" : Pictures;
		}

		var alias = path[1];
		DevicePicture? Find(ProfileDocument document) => PictureEdits.Of(document, alias).FirstOrDefault(picture => picture.Id == path[4]);
		var picture = Find(ours) ?? Find(theirs);
		var name = picture?.Name is { } given ? $"Picture “{given}”" : "Picture";
		if (path.Length < 7 || path[5] != "zones")
		{
			return path.Length == 5 ? name : path[5] == "zones" ? $"{name}, zones" : $"{name}, {Lower(CustomText.Words(path[5]))}";
		}

		var zone = Find(ours)?.Zones.FirstOrDefault(zone => zone.Id == path[6]) ?? Find(theirs)?.Zones.FirstOrDefault(zone => zone.Id == path[6]);
		var control = zone is null ? null : WholeOf(ours, zone) ?? WholeOf(theirs, zone) ?? PictureEdits.ControlOf(alias, zone) switch
		{
			AxisSourceDto axis => new RouteText(ours).Source(axis).Name,
			HatSourceDto hat when zone.Direction is null => $"Hat {hat.Hat}",
			ButtonSourceDto button => new RouteText(ours).Source(button).Name,
			_ => null,
		};
		var what = control is null ? $"{name}, zone" : $"{name}, zone of {control}";
		return path.Length == 7 ? what : $"{what}, {path[^1] switch { "x" or "y" => "place", "width" or "height" => "size", "axis" or "button" or "hat" or "direction" or "group" => "control", var other => Lower(CustomText.Words(other)) }}";

		string? WholeOf(ProfileDocument document, PictureZone zone) =>
			document.Devices?.GetValueOrDefault(alias) is { } device && LinkedZones.WholeOf(device, zone) is { } id ? InputNames.OfGroup(device, id) : null;

		static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];
	}

	private static string SettingOf(ProfileDocument ours, ProfileDocument theirs, ImmutableArray<string> path)
	{
		switch (path)
		{
			case ["layers", _, "base"]:
				return "Parent";
			// The words of the select, see RouteReads.
			case ["routes", _, "first", "source", "base"]:
				return "First axis reads";
			case ["routes", _, "second", "source", "base"]:
				return "Second axis reads";
			case ["routes", _, "source", "base"]:
				return "Reads";
			case [_, _, .., "source", "base"] when ChangeWords.IsInModifiers(path):
				return (ShownChanges.AxisAt(ours, path[..^1]) ?? ShownChanges.AxisAt(theirs, path[..^1])) is { } lever ? $"Reads, {new RouteText(ours).Source(lever).Name}" : "Reads";
			// Another shared curve for one side of a blend, or for a button.
			case [_, _, .., "normal" or "precision" or "pressed" or "notPressed" or "factorCurve", "curve"] when ChangeWords.IsInModifiers(path):
				return CustomText.Words(path[^2]);
			// The words of the mode's own pane.
			case ["layers", _, "onActivated"]:
				return "On entering";
			case ["layers", _, "onDeactivated"]:
				return "On leaving";
			case ["layers", _, "blocks"]:
				return "Blocked";
			case ["routes", _, "overflow"]:
				return RouteKinds.OverflowLabel;
			// A device has many controls, so the setting says whose it is.
			case ["devices", _, "axes" or "buttons" or "hats", var control, .. var rest]:
				DeviceInput? input = path[2] switch
				{
					"axes" when Enum.TryParse<Axis>(control, ignoreCase: true, out var axis) => DeviceInput.Of(axis),
					"buttons" when int.TryParse(control, out var button) => DeviceInput.OfButton(button),
					"hats" when int.TryParse(control, out var hat) && rest is ["directions", var way, ..] && HatDto.TryParseDirection(way, out var direction) => DeviceInput.OfHat(hat, direction),
					_ => null,
				};
				var which = input is { } known ? InputNames.Shown(ours.Devices?.GetValueOrDefault(path[1]) ?? theirs.Devices?.GetValueOrDefault(path[1]), known)
					: path[2] == "hats" ? $"Hat {control}"
					: control;
				return rest.Length == 0 ? which : $"{which}, {Lower(CustomText.Words(rest[^1]))}";
			case ["devices", _, "hats"]:
				return "Names of hats";
			case ["devices", _, "from"]:
				return "Settings";
			case ["devices", _, "ignored"]:
				return "Ignored";
			case ["devices", _, "ui", DeviceThings.PictureOrderKey]:
				return "Order of the pictures";
			case ["devices", _, "ui"]:
				return Pictures;
			case ["devices", _, "groups"]:
				return GroupedInputs;
			case ["devices", var alias, "groups", var id, .. var rest]:
				var name = GroupName(ours, alias, id) ?? GroupName(theirs, alias, id);
				return rest switch
				{
					_ when name is null => GroupedInputs,
					[] => $"{GroupedInputs}, {name}",
					["parts"] => $"{name}, inputs",
					["parts", var part, ..] => $"{name} {PartWord(ours, alias, id, part) ?? PartWord(theirs, alias, id, part) ?? part}",
					_ => $"{name}, {Lower(CustomText.Words(rest[^1]))}",
				};
		}

		var last = CustomText.Words(path[^1]);
		return path[^2] switch
		{
			"target" or "source" => ChangeWords.OfEnd(path[^2], last),
			_ => last,
		};

		static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];
	}

	internal const string GroupedInputs = "Grouped inputs";

	/// <summary>
	/// What has words of its own, also where the file says nothing. That is what only a profile says about a device of the
	/// library: that it takes nothing from it, ignores it, or has removed something of it. And a choice of a fine axis.
	/// </summary>
	/// <returns>Null for everything else.</returns>
	private static string? OwnValue(ImmutableArray<string> path, string? json) => path switch
	{
		["routes", _, "overflow"] => RouteKinds.Name(json is not null && Enum.TryParse<FineAxisOverflow>(JsonNode.Parse(json)!.ToString(), ignoreCase: true, out var overflow) ? overflow : FineAxisOptions.DefaultOverflow),
		["devices", _, "from"] => json is null ? "from the library" : "only in this profile",
		["devices", _, "ignored"] => json is "true" ? "yes" : "no",
		["devices", _, "ui", DeviceThings.PictureOrderKey] => json is null ? "as in the library" : "another order",
		["devices", ..] when json is not null && IsRemoved(JsonNode.Parse(json)) => "removed",
		_ => null,
	};

	/// <summary>
	/// What has words that only the profile knows, also where the file says nothing: what is read of an axis, the parent of a
	/// mode, and the library without the ending of its file.
	/// </summary>
	/// <returns>Null for everything else.</returns>
	private static string? InEffect(ProfileDocument document, ImmutableArray<string> path, string? json)
	{
		switch (path)
		{
			case ["deviceFile"]:
				return json is null ? "none" : Value(JsonNode.Parse(json)) is var file && file.EndsWith(FileEnding, StringComparison.OrdinalIgnoreCase) ? file[..^FileEnding.Length] : file;
			case ["layers", _, "base"]:
				return ModeTree.Name(document.Layers ?? [], json is null ? LayerDto.MainId : JsonNode.Parse(json)!.ToString());
			case [_, _, .., "source", "base"] when ChangeWords.IsInModifiers(path):
				bool? isRelative = json is null ? ShownChanges.ReadingAt(document, path[..^1])?.FollowsAxis : JsonNode.Parse(json)!.ToString() == "axis";
				return isRelative switch { true => "relative to the axis", false => "ignoring the axis’ setting", null => null };
			default:
				return null;
		}
	}

	private const string FileEnding = ".devices.json";

	/// <summary>An input's name, a picture or anything else of the library that the profile doesn't want.</summary>
	private static bool IsRemoved(JsonNode? node) => node switch
	{
		JsonValue value => value.TryGetValue<string>(out var text) && text == DeviceThings.Mark,
		JsonObject item => item["removed"] is JsonValue removed && removed.TryGetValue<bool>(out var isRemoved) && isRemoved || item["name"] is JsonValue name && IsRemoved(name),
		_ => false,
	};

	internal static string? GroupName(ProfileDocument document, string alias, string id) =>
		document.Devices?.GetValueOrDefault(alias) is { } device && device.Groups?.ContainsKey(id) == true ? InputNames.OfGroup(device, id) : null;

	private static string? PartWord(ProfileDocument document, string alias, string id, string part) =>
		document.Devices?.GetValueOrDefault(alias)?.Groups?.GetValueOrDefault(id) is { } group ? GroupParts.Find(group.Kind, part)?.Word : null;

	/// <summary>What is grouped in one state of a profile. Null if the path is about something else.</summary>
	private static string? Grouped(ProfileDocument document, ImmutableArray<string> path)
	{
		var groups = path is ["devices", var alias, "groups", ..] ? document.Devices?.GetValueOrDefault(alias)?.Groups : null;
		return path switch
		{
			// A name is all that a hat has, itself or for its directions.
			["devices", var having, "hats"] => document.Devices?.GetValueOrDefault(having)?.Hats is { } hats ? Named(hats) : "none",
			["devices", _, "groups"] => groups is null ? "none" : string.Join(", ", groups.Keys.Select(id => GroupName(document, path[1], id))),
			["devices", _, "groups", var id, .. var rest] when rest is [] or ["name"] => GroupName(document, path[1], id) ?? "none",
			["devices", _, "groups", var id, "parts"] => groups?.GetValueOrDefault(id)?.Parts is { Count: > 0 } parts ? string.Join(", ", parts.Values.Select(Inputs)) : "none",
			["devices", _, "groups", var id, "parts", var part, ..] => groups?.GetValueOrDefault(id)?.Parts?.GetValueOrDefault(part) is { } known ? Inputs(known) : "not set",
			_ => null,
		};

		static string Inputs(GroupPartDto part) => string.Join(" and ", part.Inputs.Select(InputNames.Word));

		static string Named(ImmutableSortedDictionary<string, HatDto> hats) =>
			string.Join(", ", hats.Values.SelectMany(static hat => (hat.Directions?.Values.Select(static way => way.Name) ?? []).Prepend(hat.Name)).Where(static name => !string.IsNullOrEmpty(name)));
	}

	/// <summary>The value that a change leads to.</summary>
	/// <param name="document">The state that has it, for the names in it.</param>
	public static string Value(ProfileChange change, ProfileDocument document) =>
		change.IsOrder ? "another order" : (OwnValue(change.Path, change.After) ?? InEffect(document, change.Path, change.After)) is { } own ? own : change.After is null ? change.Path.Length == 2 ? "removed" : "default"
		: ChangeWords.Modifiers(document, change.Path, change.After) ?? Value(JsonNode.Parse(change.After));

	/// <summary>Whether the other state only gives a name to an input or output that has none in this one, not even from the library.</summary>
	private static bool IsNotNamed(ProfileDocument document, ImmutableArray<string> path, string other) => path switch
	{
		["devices", var alias, "axes" or "buttons", var control, .. var rest] when rest is [] or ["name"] => !IsRemoved(JsonNode.Parse(other))
			&& (rest.Length > 0 || JsonNode.Parse(other) is JsonObject { Count: 1 } item && item.ContainsKey("name"))
			&& string.IsNullOrEmpty(path[2] == "axes" ? document.Devices?.GetValueOrDefault(alias)?.Axes?.GetValueOrDefault(control)?.Name : document.Devices?.GetValueOrDefault(alias)?.Buttons?.GetValueOrDefault(control)?.Name),
		["outputs", _, "axisNames" or "buttonNames", _] => true,
		_ => false,
	};

	/// <summary>A value in one state of a profile. What it names is called by its name there, and not by its id.</summary>
	/// <param name="path">As in <see cref="ProfileChange.Path"/>.</param>
	/// <param name="json">Null if the setting isn't there, which leaves it at its default.</param>
	/// <param name="other">What it is in the state that this one is compared with.</param>
	public static string Value(ProfileDocument document, ImmutableArray<string> path, string? json, string? other = null)
	{
		// A list without ids is one value, which the profile itself can say better than its JSON.
		if (path is ["layers", var mode, "blocks"])
		{
			return Blocks(document, json is null ? null : ModeTree.Find(document.Layers ?? [], mode)?.Blocks);
		}

		if (Steps(document, path) is { } steps)
		{
			return json is null ? Join([]) : Join(steps);
		}

		if ((OwnValue(path, json) ?? InEffect(document, path, json) ?? Grouped(document, path)) is { } said)
		{
			return said;
		}

		if (json is null)
		{
			return other is not null && IsNotNamed(document, path, other) ? "not named" : "default";
		}

		if (ChangeWords.Modifiers(document, path, json) is { } modifiers)
		{
			return modifiers;
		}

		var node = JsonNode.Parse(json);
		if (path[^1] is "name" or "kind" or "axis" || node is not JsonValue value || !value.TryGetValue<string>(out var id))
		{
			return Value(node);
		}

		return document.Curves?.GetValueOrDefault(id)?.Name
			?? (ModeTree.Find(document.Layers ?? [], id) is { } layer ? ModeTree.Name(layer) : null)
			?? document.Devices?.GetValueOrDefault(id)?.Name
			?? document.Outputs?.GetValueOrDefault(id)?.Name
			?? (States.Find(document, id) is { } state ? States.Name(document, state) : document.Computed?.GetValueOrDefault(id)?.Name)
			?? id;
	}

	/// <summary>What there is here, in the place of a change made elsewhere.</summary>
	/// <param name="document">What this window shows.</param>
	public static string Here(MergeChange change, ProfileDocument document) => change.Ours switch
	{
		[] => change.Theirs.IsOrder ? string.Empty
			: change.Theirs.Path is ["routes", _, "overflow"] ? OwnValue(change.Theirs.Path, change.Theirs.Before)!
			: InEffect(document, change.Theirs.Path, change.Theirs.Before) is { } here ? here
			: change.Theirs.Before is { } before ? ChangeWords.Modifiers(document, change.Theirs.Path, before) ?? Value(JsonNode.Parse(before)) : change.Theirs.Path.Length == 2 ? "not there" : "default",
		[var ours] when ours.Path.Length <= change.Theirs.Path.Length => Value(ours, document),
		_ => "edited",
	};

	private static string Value(JsonNode? node) => node switch
	{
		JsonValue value when value.TryGetValue<bool>(out var flag) => flag ? "on" : "off",
		JsonValue value when value.TryGetValue<string>(out var text) => text,
		JsonValue value => value.ToJsonString(),
		JsonObject map when map["name"] is JsonValue name => name.ToString(),
		JsonObject map when map["kind"] is JsonValue kind => CustomText.Words(kind.ToString()),
		JsonArray list => list.Count == 1 ? "1 entry" : $"{list.Count} entries",
		_ => "changed",
	};
}
