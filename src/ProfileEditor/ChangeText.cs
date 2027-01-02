using System.Collections.Immutable;
using System.Globalization;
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
	/// <param name="kinds">For the settings of custom types. Null if they aren't known.</param>
	/// <param name="from">How much of the path the reader knows already: the start of a step for what is changed in it.</param>
	public static ChangeText Of(ProfileDocument ours, ProfileDocument theirs, ProfileChange change, CustomKinds? kinds = null, int from = 2)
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
			ValueOutputEdits.Part when id.Length > 0 => Find(document => ValueOutputEdits.Find(document, id) is { } output ? ValueOutputEdits.Name(document, output) : null, "Output"),
			"namedSettings" when id.Length > 0 => Find(document => document.NamedSettings?.GetValueOrDefault(id) is { } named ? named.Name ?? id : null, "Named settings"),
			"layers" when id.Length > 0 => Find(document => ModeTree.Find(document.Layers ?? [], id) is { } layer ? ModeTree.Name(layer) : null, "Mode"),
			"layerControls" when id.Length > 0 => Find(document => document.LayerControls?.FirstOrDefault(control => ProfileIds.Comparer.Equals(control.Id, id)) is { } control
				? Switch(document, control)
				: null, "Mode switch"),
			// An ignored one is not among the devices in effect.
			"devices" when id.Length > 0 => Find(document => document.Devices?.GetValueOrDefault(id)?.Name ?? document.Followed?.Own?.GetValueOrDefault(id)?.Name
				?? document.Followed?.Library?.GetValueOrDefault(id)?.Name, "Device"),
			"outputs" when id.Length > 0 => Find(document => document.Outputs?.GetValueOrDefault(id) is { } output ? output.ShownName : null, "Output"),
			"name" => "Profile name",
			"layers" => "Modes",
			"deviceFile" => "Device library",
			"activation" => "When it starts",
			"startsIn" => StartMode.StartsInLabel,
			"pausedWhile" => StartMode.PausedLabel,
			"readBack" => ReadBackMarks.Title,
			"ui" => id == EditorSession.ImportDoneKey ? "Summary of the import" : "Settings of the editor",
			var other => CustomText.Words(other),
		};

		// The item's own ids say nothing. What is in a source, target or modifier is named by its last part.
		var setting = PictureSetting(ours, theirs, change) ?? (IsTabOrder(change) ? TabOrder : null) ?? (change.IsOrder ? "Order" : IsSaidWhole(path) ? string.Empty : path.Length > 2 || path[0] == "activation" ? SettingOf(ours, theirs, path, kinds, from) : string.Empty);
		return new(item, setting) { End = id.Length > 0 ? EndOf(ours, path[0], id) : null };

		string Find(Func<ProfileDocument, string?> name, string otherwise) => name(ours) ?? name(theirs) ?? otherwise;
	}

	/// <summary>What the profile itself has, and says in one line, however much of it was changed.</summary>
	internal static bool IsSaidWhole(ImmutableArray<string> path) => path[0] is "startsIn" or "pausedWhile";

	/// <summary>The button of a mode, like a route: "Gimbal button → Gimbals".</summary>
	private static string Switch(ProfileDocument document, LayerControlDto control)
	{
		var layers = document.Layers ?? [];
		var modes = control switch
		{
			HoldLayerDto hold => ModeTree.Name(layers, hold.Layer),
			CycleLayersDto cycle => string.Join(", ", cycle.Layers.Select(layer => ModeTree.Name(layers, layer))),
			PreviousLayerDto => "the mode before",
			_ => string.Empty,
		};
		return $"{new RouteText(document).Source(control.Source).Full} → {modes}";
	}

	/// <summary>What a mode does when it starts or ends, or a macro. Null if the path is about something else.</summary>
	/// <param name="path">As in <see cref="ProfileChange.Path"/>.</param>
	internal static ImmutableArray<ModeStep>? Steps(ProfileDocument document, ImmutableArray<string> path)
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

		return ModeSteps.Read(document, actions);
	}

	/// <summary>Steps in one line, in the words of their own pane: "release Fire, tap Landing gear".</summary>
	/// <param name="detail">See <see cref="ModeSteps.Say"/>.</param>
	internal static string Join(ProfileDocument document, ImmutableArray<ModeStep> steps, int detail = 0) =>
		steps.IsEmpty ? "nothing" : string.Join(", ", steps.Select(step => ModeSteps.Say(document, step, detail)));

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
			ValueOutputEdits.Part when ValueOutputEdits.Find(document, id) is { } output => ValueOutputEdits.End(document, output),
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
			return path.Length == 5 ? name : path[5] == "zones" ? $"{name}, zones" : $"{name}, {(path[5] == "view" ? "camera angle" : Lower(CustomText.Words(path[5])))}";
		}

		var zone = Find(ours)?.Zones.FirstOrDefault(zone => zone.Id == path[6]) ?? Find(theirs)?.Zones.FirstOrDefault(zone => zone.Id == path[6]);
		var control = zone is null ? null : WholeOf(ours, zone) ?? WholeOf(theirs, zone) ?? PictureEdits.ControlOf(alias, zone) switch
		{
			AxisSourceDto axis => new RouteText(ours).Source(axis).Name,
			HatSourceDto hat when zone.Direction is null => $"Hat {hat.Hat}",
			ButtonSourceDto button => new RouteText(ours).Source(button).Name,
			_ => zone.Light is { } light ? PictureLights.Name(ours, light, null) : null,
		};
		var what = control is null ? $"{name}, zone" : $"{name}, zone of {control}";
		return path.Length == 7 ? what : path[7] == "light" ? $"{what}, output" : $"{what}, {path[^1] switch { "x" or "y" => "place", "width" or "height" => "size", "axis" or "button" or "hat" or "direction" or "group" => "control", var other => Lower(CustomText.Words(other)) }}";

		string? WholeOf(ProfileDocument document, PictureZone zone) =>
			document.Devices?.GetValueOrDefault(alias) is { } device && LinkedZones.WholeOf(device, zone) is { } id ? InputNames.OfGroup(device, id) : null;
	}

	private static string SettingOf(ProfileDocument ours, ProfileDocument theirs, ImmutableArray<string> path, CustomKinds? kinds, int from)
	{
		switch (path)
		{
			case ["activation", "programs"]:
				return StartText.ProgramLabel;
			case ["activation", "whenUnfocused"]:
				return StartText.OutOfFocus;
			case ["activation", "runWhileEditorFocused"]:
				return StartText.RunsWithEditor;
			case ["layers", _, "defaults"]:
				return "Defaults";
			case ["namedSettings", _, "values", _] when (SharedSettingPlace.NamedSetting(ours, path, kinds) ?? SharedSettingPlace.NamedSetting(theirs, path, kinds)) is var (shared, _):
				return shared;
			case ["layers", _, "base"]:
				return "Parent";
			// The words of the select, see RouteReads.
			case ["routes", _, "first", "source", "base"]:
				return "First axis reads";
			case ["routes", _, "second", "source", "base"]:
				return "Second axis reads";
			case ["routes", _, "source" or "axis", "base"]:
				return "Reads";
			case [_, _, .., "source" or "other", "base"] when ChangeWords.IsInModifiers(path):
				return (ShownChanges.AxisAt(ours, path[..^1]) ?? ShownChanges.AxisAt(theirs, path[..^1])) is { } lever ? $"{new RouteText(ours).Source(lever).Name}, reads" : "Reads";
			case ["routes", var route, "zones", var zone]:
				return ZoneName(ours, route, zone) ?? ZoneName(theirs, route, zone) ?? "Zone";
			// The words of the mode's own pane.
			case ["layers", _, "onActivated"]:
				return "On entering";
			case ["layers", _, "onDeactivated"]:
				return "On leaving";
			case ["layers", _, "blocks"]:
				return "Blocked";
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
				return rest is [] ? which : $"{which}, {Lower(rest is ["neutral", ..] ? RestText.Label : rest is ["ends", ..] ? AxisMeasuring.Label : CustomText.Words(rest[^1]))}";
			case ["devices", _, "axes"]:
				return SettingFields.Axes;
			case ["devices", _, "buttons"]:
				return "Names of buttons";
			case ["devices", var alias, "identities"]:
				return $"Device on {string.Join(" and ", (ours.Devices?.GetValueOrDefault(alias)?.Identities?.Keys ?? []).Union(theirs.Devices?.GetValueOrDefault(alias)?.Identities?.Keys ?? []).Select(DevicesModel.SystemName))}";
			case ["devices", _, "identities", var system, .. var fact]:
				var label = fact switch
				{
					[] or ["productName"] => null,
					["instanceName"] when system == DeviceMatching.Linux => SettingFields.UniqueId,
					_ => SettingFields.Find(typeof(DeviceIdentityDto), fact[0])?.Label ?? CustomText.Words(fact[0]),
				};
				return $"Device on {DevicesModel.SystemName(system)}{(label is null ? null : $", {Lower(label)}")}";
			case ["outputs", _, "axisNames"]:
				return "Names of axes";
			case ["outputs", _, "buttonNames"]:
				return "Names of buttons";
			case ["outputs", _, "axisNames", var named]:
				return $"{AxisWord(named)}, name";
			case ["outputs", _, "buttonNames", var numbered]:
				return $"Button {numbered}, name";
			case ["outputs", _, "hatNames"]:
				return "Names of hats";
			case ["outputs", _, "hatNames", var ofHat, "directions", var towards, ..]:
				return $"Hat {ofHat} {(towards is not null && HatDto.TryParseDirection(towards, out var pushed) ? RouteText.DirectionName(pushed) : towards)}, name";
			case ["outputs", _, "hatNames", var ofHat, ..]:
				return $"Hat {ofHat}, names";
			case ["outputs", _, "smoothed"]:
				return SmoothingFields.Name;
			case ["outputs", _, "smoothed", var smoothed, .. var number]:
				return $"{AxisWord(smoothed)}, {Lower(number is [var setting] && SmoothingFields.Find(setting) is { } dial ? dial.Field.Label : SmoothingFields.Name)}";
			case ["outputs", _, "atStart"]:
				return AtStart.Label;
			case ["outputs", _, "atStart", var started]:
				return $"{AxisWord(started)}, {Lower(AtStart.Label)}";
			case ["outputs", _, "whilePaused"]:
				return PausedText.Label;
			case ["outputs", _, "whilePaused", var paused, ..]:
				return $"{AxisWord(paused)}, {Lower(PausedText.Label)}";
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
					["showAs"] => $"{name}, {Lower(SettingFields.ShowAs.Label)}",
					["parts", var part, ..] => $"{name} {PartWord(ours, alias, id, part) ?? PartWord(theirs, alias, id, part) ?? part}",
					_ => $"{name}, {Lower(CustomText.Words(rest[^1]))}",
				};
		}

		if ((ValueOutputEdits.RuleSetting(ours, path) ?? ValueOutputEdits.RuleSetting(theirs, path)) is { } rule)
		{
			return rule;
		}

		if ((CustomSetting.Of(ours, path, kinds) ?? CustomSetting.Of(theirs, path, kinds)) is { } custom)
		{
			return path[0] is "computed" or ValueOutputEdits.Part ? custom.Label : InPart(ours, theirs, path[..path.IndexOf("values")], from, custom.Label);
		}

		if ((SettingFields.Find(ours, path) ?? SettingFields.Find(theirs, path)) is { } found)
		{
			return Placed(ours, theirs, found.Path, found.Field.Label, from);
		}

		var last = CustomText.Words(path[^1]);
		return path[^2] switch
		{
			"target" or "source" => ChangeWords.OfEnd(path[^2], last),
			_ => last,
		};
	}

	/// <summary>A route can have the same setting several times. Then the part that has it comes first: "Precision, exponent".</summary>
	/// <param name="from">See <see cref="Of"/>.</param>
	private static string Placed(ProfileDocument ours, ProfileDocument theirs, ImmutableArray<string> path, string label, int from)
	{
		if (path is ["routes", var route, "zones", var zone, ..])
		{
			// A single zone needs no number.
			return (IsOneOfSeveral(ours) || IsOneOfSeveral(theirs)) && (ZoneName(ours, route, zone) ?? ZoneName(theirs, route, zone)) is { } name ? $"{name}, {Lower(label)}" : label;

			bool IsOneOfSeveral(ProfileDocument document) => SettingFields.At(document, path[..3]) is ImmutableArray<ZoneDto> { IsDefault: false, Length: > 1 };
		}

		return path switch
		{
			// The two inputs have a line each.
			["routes", _, "first", "source"] => RouteSources.InputLabel,
			["routes", _, "second", "source"] => RouteSources.SecondLabel,
			// So do the two outputs of a split axis.
			["routes", _, ModifierSlots.Lower, "target"] => RouteSources.LowerLabel,
			["routes", _, ModifierSlots.Upper, "target"] => RouteSources.UpperLabel,
			// Another axis for a lever is another lever.
			[.. var lever, "factors" or "switchAxes", _, "source"] => InPart(ours, theirs, lever, from, SettingFields.Lever),
			_ => InPart(ours, theirs, path[..^1], from, label),
		};
	}

	/// <summary>A setting with the part of the modifiers that has it: "Precision, exponent". Only the setting if there is no such part.</summary>
	/// <param name="path">To what has the setting.</param>
	/// <param name="from">See <see cref="Of"/>.</param>
	internal static string InPart(ProfileDocument ours, ProfileDocument theirs, ImmutableArray<string> path, int from, string label)
	{
		if (!ChangeWords.IsInModifiers(path))
		{
			return label;
		}

		var parts = new List<string>();
		for (var index = from; index < path.Length; index++)
		{
			var part = path[index] switch
			{
				"modifier" when index == 2 && (SettingFields.At(ours, path[..2]) ?? SettingFields.At(theirs, path[..2])) is MergedAxisRouteDto => "Comes out",
				"first" when index == 2 => "First input",
				"second" when index == 2 => "Second input",
				ModifierSlots.Lower when index == 2 => RouteSources.LowerLabel,
				ModifierSlots.Upper when index == 2 => RouteSources.UpperLabel,
				"normal" => "Normal",
				"precision" => "Precision",
				"factorCurve" => SettingFields.LeverCurve,
				"pressed" => SettingFields.WhileHeld,
				"notPressed" => SettingFields.WhileNotHeld,
				_ => null,
			};
			if (part is not null)
			{
				parts.Add(parts.Count == 0 ? part : Lower(part));
			}
			else if (path[index] is "factors" or "switchAxes" && index + 1 < path.Length
			         && (SettingFields.At(ours, path[..(index + 2)]) ?? SettingFields.At(theirs, path[..(index + 2)])) is AxisValueDto lever)
			{
				parts.Add(new RouteText(ours).Source(lever.Source).Name);
			}
		}

		return parts.Count == 0 ? label : $"{string.Join(", ", parts)}, {Lower(label)}";
	}

	private static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];

	/// <summary>"Zone 2", by its place in the route. Null if the route doesn't have it.</summary>
	private static string? ZoneName(ProfileDocument document, string route, string zone) =>
		SettingFields.At(document, ["routes", route, "zones"]) is ImmutableArray<ZoneDto> { IsDefault: false } zones && zones.ToList().FindIndex(other => ProfileIds.Comparer.Equals(other.Id, zone)) is >= 0 and var index
			? string.Create(CultureInfo.InvariantCulture, $"Zone {index + 1}")
			: null;

	private static string AxisWord(string key) => Enum.TryParse<Axis>(key, ignoreCase: true, out var axis) ? RouteText.AxisName(axis) : key;

	internal const string GroupedInputs = "Grouped inputs";

	/// <summary>
	/// What has words of its own, also where the file says nothing. That is what only a profile says about a device of the
	/// library: that it takes nothing from it, ignores it, or has removed something of it. And how the profile starts.
	/// </summary>
	/// <returns>Null for everything else.</returns>
	private static string? OwnValue(ImmutableArray<string> path, string? json) => path switch
	{
		["activation", "programs"] => json is not null && JsonNode.Parse(json) is JsonArray { Count: > 0 } programs ? string.Join(", ", programs.Select(static program => program?.ToString())) : "none",
		["activation", "whenUnfocused"] => json is "\"keepRunning\"" ? StartText.KeepRunning : StartText.Pause,
		["activation", "runWhileEditorFocused"] => json is "false" ? "off" : "on",
		["devices", _, "from"] => json is null ? "from the library" : "only in this profile",
		["devices", _, "ignored"] => json is "true" ? "yes" : "no",
		["devices", _, "ui", DeviceThings.PictureOrderKey] => json is null ? InLibrary : "another order",
		["devices", ..] when json is not null && IsRemoved(JsonNode.Parse(json)) => "removed",
		_ => null,
	};

	/// <summary>
	/// What has words that only the profile knows, also where the file says nothing: what is read of an axis, the parent of a
	/// mode, what is read back on purpose, and the library without the ending of its file.
	/// </summary>
	/// <returns>Null for everything else.</returns>
	private static string? InEffect(ProfileDocument document, ImmutableArray<string> path, string? json)
	{
		switch (path)
		{
			case ["deviceFile"]:
				return json is null ? "none" : Value(JsonNode.Parse(json)) is var file && file.EndsWith(FileEnding, StringComparison.OrdinalIgnoreCase) ? file[..^FileEnding.Length] : file;
			case ["startsIn", ..]:
				return StartMode.Text(document);
			case ["pausedWhile", ..]:
				return StartMode.PauseText(document);
			case ["readBack"]:
				return ChangeWords.ReadBack(document) is { IsEmpty: false } marks ? string.Join(", ", marks) : "none";
			case ["layers", _, "base"]:
				return ModeTree.Name(document.Layers ?? [], json is null ? LayerDto.MainId : JsonNode.Parse(json)!.ToString());
			// The input of a route that was not imported.
			case ["routes", _, "axis", "base"]:
				return json is null ? "as the axis is set" : JsonNode.Parse(json)!.ToString() == "axis" ? "relative to the axis" : "ignoring the axis’ setting";
			case [_, _, .., "source" or "other" or "along", "base"] when ChangeWords.IsInModifiers(path) || ValueOutputEdits.IsOfAxis(path):
				bool? isRelative = json is null ? ShownChanges.ReadingAt(document, path[..^1])?.FollowsAxis : JsonNode.Parse(json)!.ToString() == "axis";
				return isRelative switch { true => "relative to the axis", false => "ignoring the axis’ setting", null => null };
			case [_, _, .., "source" or "along", "mode"] when (ChangeWords.IsInModifiers(path) || ValueOutputEdits.IsOfAxis(path)) && ShownChanges.ReadingAt(document, path[..^1]) is { RestsAt: not null, FollowsAxis: true }:
				return SettingFields.RangeOfAxis;
			case ["routes", var route, "zones", var id]:
				return SettingFields.At(document, path) is ZoneDto zone ? $"{DetailsText.Short(zone.Min)} to {DetailsText.Short(zone.Max)}, {new RouteText(document).Zone(zone)}" : "none";
			default:
				return OfDevice(document, path) ?? (SettingFields.Find(document, path) is { } found ? found.Say(document, json is null ? null : JsonNode.Parse(json)) : null);
		}
	}

	/// <summary>What the profile knows about a device or an output, in one line. Null if the path is about something else.</summary>
	private static string? OfDevice(ProfileDocument document, ImmutableArray<string> path)
	{
		if (path is not ["devices" or "outputs", var alias, _, ..])
		{
			return null;
		}

		var (device, output) = (document.Devices?.GetValueOrDefault(alias), document.Outputs?.GetValueOrDefault(alias));
		return path switch
		{
			["devices", _, "axes"] => List((device?.Axes ?? ImmutableSortedDictionary<string, DeviceAxisDto>.Empty).Where(static axis => axis.Value is not { Name: null, Neutral: null, Ends: null }).Select(static axis => $"{AxisWord(axis.Key)} {Axis(axis.Value)}")),
			["devices", _, "axes", var axis] when device?.Axes?.GetValueOrDefault(axis) is { } known && known is not { Neutral: null, Ends: null } => Axis(known),
			["devices", _, "axes", var axis, "ends", ..] => AxisMeasuring.Of(device?.Axes?.GetValueOrDefault(axis)?.Ends),
			["devices", _, "axes", var axis, "neutral", ..] => RestText.Of(device?.Axes?.GetValueOrDefault(axis)?.Neutral),
			["devices", _, "buttons"] => List((device?.Buttons?.Values ?? []).Select(static button => button.Name)),
			["devices", _, "identities"] => device?.Identities is { IsEmpty: false } identities ? string.Join(", ", identities.Values.Select(static identity => identity.ProductName)) : NoDevice,
			["devices", _, "identities", var system, .. var fact] when fact is [] or ["productName"] => device?.Identities?.GetValueOrDefault(system)?.ProductName ?? NoDevice,
			["outputs", _, "axisNames"] => List(output?.AxisNames?.Values ?? []),
			["outputs", _, "buttonNames"] => List(output?.ButtonNames?.Values ?? []),
			["outputs", _, "smoothed"] => output?.Smoothed is { IsEmpty: false } smoothed ? string.Join(", ", smoothed.Select(static axis => $"{AxisWord(axis.Key)}: {SmoothingFields.Say(axis.Value)}")) : SmoothingFields.Say(null),
			["outputs", _, "smoothed", var axis] => SmoothingFields.Say(output?.Smoothed?.GetValueOrDefault(axis)),
			["outputs", _, "atStart"] => output?.AtStart is { IsEmpty: false } starts ? string.Join(", ", starts.Select(static axis => $"{AxisWord(axis.Key)}: {AtStart.Of(axis.Value)}")) : AtStart.Of(null),
			["outputs", _, "atStart", var axis] => AtStart.Of(output?.AtStart is { } known && known.TryGetValue(axis, out var at) ? at : null),
			["outputs", _, "whilePaused"] => output?.WhilePaused is { IsEmpty: false } paused ? string.Join(", ", paused.Select(static axis => $"{AxisWord(axis.Key)}: {PausedText.Of(axis.Value)}")) : PausedText.Of(null),
			["outputs", _, "whilePaused", var axis, ..] => PausedText.Of(output?.WhilePaused?.GetValueOrDefault(axis)),
			_ => null,
		};

		static string Axis(DeviceAxisDto axis) => $"{(axis.Name is null ? null : $"“{axis.Name}”")}{(axis.Neutral is null ? null : $" rests at {RestText.Of(axis.Neutral).ToLowerInvariant()}")}{(axis.Ends is null ? null : $" measured {AxisMeasuring.Of(axis.Ends)}")}".Trim();
	}

	private static string List(IEnumerable<string?> names) => string.Join(", ", names.Where(static name => !string.IsNullOrEmpty(name))) is { Length: > 0 } text ? text : "none";

	private const string InLibrary = "as in the library";

	private const string NoDevice = "none chosen";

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
			["devices", var having, "hats", var hat, "directions"] => List((document.Devices?.GetValueOrDefault(having)?.Hats?.GetValueOrDefault(hat)?.Directions?.Values ?? []).Select(static way => way.Name)),
			["outputs", var having, "hatNames"] => document.Outputs?.GetValueOrDefault(having)?.HatNames is { } hats ? Named(hats) : "none",
			["outputs", var having, "hatNames", var hat] => document.Outputs?.GetValueOrDefault(having)?.HatNames?.GetValueOrDefault(hat) is { } names ? List((names.Directions?.Values ?? []).Select(static way => way.Name)) : "none",
			["outputs", var having, "hatNames", var hat, "directions"] => List((document.Outputs?.GetValueOrDefault(having)?.HatNames?.GetValueOrDefault(hat)?.Directions?.Values ?? []).Select(static way => way.Name)),
			["devices", _, "groups"] => groups is null ? "none" : string.Join(", ", groups.Keys.Select(id => GroupName(document, path[1], id))),
			["devices", _, "groups", var id, .. var rest] when rest is [] or ["name"] => GroupName(document, path[1], id) ?? "none",
			["devices", _, "groups", var id, "kind"] => groups?.GetValueOrDefault(id) is { } group ? GroupParts.KindName(group.Kind) : null,
			["devices", _, "groups", var id, "showAs"] => SettingFields.ShowAs.Text(groups?.GetValueOrDefault(id)?.ShowAs),
			["devices", _, "groups", var id, "parts"] => groups?.GetValueOrDefault(id)?.Parts is { } parts ? List(parts.Values.Select(Inputs)) : "none",
			["devices", _, "groups", var id, "parts", var part, ..] => groups?.GetValueOrDefault(id)?.Parts?.GetValueOrDefault(part) is { } known ? Inputs(known) : "not set",
			_ => null,
		};

		static string Inputs(GroupPartDto part) => string.Join(" and ", part.Inputs.Select(InputNames.Word));

		static string Named(ImmutableSortedDictionary<string, HatDto> hats) =>
			List(hats.Values.SelectMany(static hat => (hat.Directions?.Values.Select(static way => way.Name) ?? []).Prepend(hat.Name)));
	}

	/// <summary>The value that a change leads to.</summary>
	/// <param name="document">The state that has it, for the names in it.</param>
	public static string Value(ProfileChange change, ProfileDocument document, CustomKinds? kinds = null) =>
		change.IsOrder ? "another order"
		: change.After is null && change.Path is [not "activation", _] && !IsSaidWhole(change.Path) ? "removed"
		: Value(document, change.Path, change.After, change.Before, kinds: kinds);

	/// <summary>
	/// Whether a change only writes out what applies anyway, or leaves that out: "scale": 1. Nothing is different then.
	/// </summary>
	/// <param name="old">Where it was before. A step can have another number now.</param>
	public static bool IsSame(ProfileDocument before, ProfileDocument after, ProfileChange change, ImmutableArray<string> old, CustomKinds? kinds = null)
	{
		var path = change.Path;
		if ((ChangeWords.IsSteps(path) || ChangeWords.IsLevers(path)) && ShownChanges.Inside(change) is { IsEmpty: false } inner)
		{
			return inner.All(one => old.AddRange(one.Path[path.Length..]) is var was && (ShownChanges.IsHidden(before, after, one, was) || IsSame(before, after, one, was, kinds)));
		}

		if (path is ["layers", _, "blocks" or "onActivated" or "onDeactivated"] or ["routes", _, "onPress" or "onRelease"])
		{
			return JsonNode.DeepEquals(Plain(change.Before), Plain(change.After));
		}

		if (IsSaidWhole(path))
		{
			return Value(before, old, change.Before) == Value(after, path, change.After);
		}

		if (change.IsOrder || (change.Before is null) == (change.After is null) || path is [not "activation", _] or [_] or ["devices", _, "identities" or "ui" or "from", ..])
		{
			return false;
		}

		// Its text is rounded.
		if (SettingFields.Find(after, path) is { Field: NumberField { Usual: { } usual } })
		{
			return JsonNode.Parse((change.Before ?? change.After)!) is JsonValue value && value.TryGetValue<double>(out var number) && number == usual;
		}

		return Value(before, old, change.Before, change.After, kinds: kinds) == Value(after, path, change.After, change.Before, kinds: kinds);
	}

	/// <summary>Steps or blocks without the usual values that a file can write out.</summary>
	private static JsonArray Plain(string? json)
	{
		var list = JsonNode.Parse(json ?? "[]")!.AsArray();
		foreach (var item in list.OfType<JsonObject>())
		{
			foreach (var (name, usual) in (ReadOnlySpan<(string, JsonNode)>)[("output", "center"), ("unit", "notch"), ("amount", 1)])
			{
				if (JsonNode.DeepEquals(item[name], usual))
				{
					item.Remove(name);
				}
			}
		}

		return list;
	}

	/// <summary>Whether the other state only gives a name to an input or output that has none in this one, not even from the library.</summary>
	private static bool IsNotNamed(ProfileDocument document, ImmutableArray<string> path, string other) => path switch
	{
		["devices", var alias, "axes" or "buttons", var control, .. var rest] when rest is [] or ["name"] => !IsRemoved(JsonNode.Parse(other))
			&& (rest.Length > 0 || JsonNode.Parse(other) is JsonObject { Count: 1 } item && item.ContainsKey("name"))
			&& string.IsNullOrEmpty(path[2] == "axes" ? document.Devices?.GetValueOrDefault(alias)?.Axes?.GetValueOrDefault(control)?.Name : document.Devices?.GetValueOrDefault(alias)?.Buttons?.GetValueOrDefault(control)?.Name),
		["outputs", _, "axisNames" or "buttonNames", _] => true,
		["outputs", _, "hatNames", _, ..] => true,
		["devices", _, "hats", _, ..] => path[^1] == "name",
		_ => false,
	};

	/// <summary>A value in one state of a profile. What it names is called by its name there, and not by its id.</summary>
	/// <param name="path">As in <see cref="ProfileChange.Path"/>.</param>
	/// <param name="json">Null if the setting isn't there, which leaves it at its default.</param>
	/// <param name="other">What it is in the state that this one is compared with.</param>
	/// <param name="detail">For steps, see <see cref="ModeSteps.Say"/>.</param>
	/// <param name="kinds">For the settings of custom types. Null if they aren't known.</param>
	public static string Value(ProfileDocument document, ImmutableArray<string> path, string? json, string? other = null, int detail = 0, CustomKinds? kinds = null)
	{
		// What is read directly stands there with all its settings. As the source that it is, it has a name.
		(json, other) = (json is null ? null : DirectSources.Lift(json), other is null ? null : DirectSources.Lift(other));

		// A list without ids is one value, which the profile itself can say better than its JSON.
		if (path is ["layers", var mode, "blocks"])
		{
			return Blocks(document, json is null ? null : ModeTree.Find(document.Layers ?? [], mode)?.Blocks);
		}

		if (SharedSettingPlace.IsDefaults(path))
		{
			return SharedSettingPlace.Text(document, json, kinds);
		}

		if (SharedSettingPlace.NamedSetting(document, path, kinds) is var (_, shared))
		{
			return SharedSettingPlace.Text(document, shared, json);
		}

		if (Steps(document, path) is { } steps)
		{
			return Join(document, json is null ? [] : steps, detail);
		}

		if ((ValueOutputEdits.RuleValue(document, path, kinds) ?? CustomSetting.Of(document, path, kinds)?.Say(document)) is { } custom)
		{
			return custom;
		}

		if ((OwnValue(path, json) ?? InEffect(document, path, json) ?? Grouped(document, path)) is { } said)
		{
			return said;
		}

		if (json is null)
		{
			return other is not null && IsNotNamed(document, path, other) ? "not named"
				: path is not ["devices", ..] ? "default"
				: other is not null && IsRemoved(JsonNode.Parse(other)) ? InLibrary
				: "not set";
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

		return NameOf(document, path, id) ?? id;
	}

	/// <summary>
	/// The name of what a setting leads to by its id. Null if it leads to nothing: the left mouse button isn't a device that
	/// happens to have the id "left".
	/// </summary>
	private static string? NameOf(ProfileDocument document, ImmutableArray<string> path, string id)
	{
		// Only the code of a custom type knows what its settings are.
		if (path is ["computed", _, "settings", ..] || path.Contains("values"))
		{
			return Curve() ?? Mode() ?? Device() ?? Output() ?? Computed() ?? (path[^1] == "settings" ? Named() : null);
		}

		return path[^1] switch
		{
			"curve" => Curve(),
			"layer" => Mode(),
			"device" => Device(),
			"output" when path[0] != "outputs" => Output(),
			"source" or "state" => Computed(),
			"settings" => Named(),
			_ => null,
		};

		string? Named() => document.NamedSettings?.GetValueOrDefault(id)?.Name;
		string? Curve() => document.Curves?.GetValueOrDefault(id)?.Name;
		string? Mode() => ModeTree.Find(document.Layers ?? [], id) is { } layer ? ModeTree.Name(layer) : null;
		string? Device() => document.Devices?.GetValueOrDefault(id)?.Name;
		string? Output() => document.Outputs?.GetValueOrDefault(id)?.Name;
		string? Computed() => States.Find(document, id) is { } state ? States.Name(document, state) : document.Computed?.GetValueOrDefault(id)?.Name;
	}

	/// <summary>What there is here, in the place of a change made elsewhere.</summary>
	/// <param name="document">What this window shows.</param>
	public static string Here(MergeChange change, ProfileDocument document, CustomKinds? kinds = null) => change.Ours switch
	{
		[] => change.Theirs.IsOrder ? string.Empty
			: change.Theirs.Before is null && change.Theirs.Path is [not "activation", _] ? "not there"
			: Value(document, change.Theirs.Path, change.Theirs.Before, change.Theirs.After, kinds: kinds),
		[var ours] when ours.Path.Length <= change.Theirs.Path.Length => Value(ours, document, kinds),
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
