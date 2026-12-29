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
			"devices" when id.Length > 0 => Find(document => document.Devices?.GetValueOrDefault(id)?.Name, "Device"),
			"outputs" when id.Length > 0 => Find(document => document.Outputs?.GetValueOrDefault(id) is { } output ? output.Name ?? $"vJoy {output.DeviceId}" : null, "Output"),
			"name" => "Profile name",
			"layers" => "Modes",
			var other => CustomText.Words(other),
		};

		// The item's own ids say nothing. What is in a source, target or modifier is named by its last part.
		var setting = PictureSetting(ours, theirs, change) ?? (IsTabOrder(change) ? TabOrder : null) ?? (change.IsOrder ? "Order" : path.Length > 2 ? SettingOf(path) : string.Empty);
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

	/// <summary>What a mode does when it starts or ends, in the words of its own pane: "release Fire, tap Landing gear".</summary>
	private static string Steps(ProfileDocument document, ImmutableArray<MacroActionDto>? actions) =>
		ModeSteps.Read(document, actions) is { IsEmpty: false } steps
			? string.Join(", ", steps.Select(static step => step.Text.Length == 0 ? step.What : $"{char.ToLowerInvariant(step.Text[0])}{step.Text[1..]} {step.What}".TrimEnd()))
			: "nothing";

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

	/// <summary>The user has moved the device's tab (<see cref="DevicesEdits.MoveInput"/>). The number itself says nothing to anybody.</summary>
	public static bool IsTabOrder(ProfileChange change) => change.Path is ["devices", _, "ui", ..] path && path.Length switch
	{
		3 => OnlyOrder(change.Before) && OnlyOrder(change.After) && (change.Before ?? change.After) is not null,
		4 => path[3] == DevicesEdits.OrderKey,
		_ => false,
	};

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
			return change.IsOrder ? "Order of the pictures" : "Pictures";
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
		var control = zone is null ? null : PictureEdits.ControlOf(alias, zone) switch
		{
			AxisSourceDto axis => new RouteText(ours).Source(axis).Name,
			HatSourceDto hat => $"Hat {hat.Hat}",
			ButtonSourceDto button => new RouteText(ours).Source(button).Name,
			_ => null,
		};
		var what = control is null ? $"{name}, zone" : $"{name}, zone of {control}";
		return path.Length == 7 ? what : $"{what}, {path[^1] switch { "x" or "y" => "place", "width" or "height" => "size", "axis" or "button" or "hat" => "control", var other => Lower(CustomText.Words(other)) }}";

		static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];
	}

	private static string SettingOf(ImmutableArray<string> path)
	{
		switch (path)
		{
			// The words of the mode's own pane.
			case ["layers", _, "onActivated"]:
				return "On entering";
			case ["layers", _, "onDeactivated"]:
				return "On leaving";
			case ["layers", _, "blocks"]:
				return "Blocked";
			// A device has many controls, so the setting says whose it is.
			case ["devices", _, "axes" or "buttons" or "hats", var control, .. var rest]:
				var which = path[2] switch
				{
					"axes" => Enum.TryParse<Axis>(control, ignoreCase: true, out var axis) ? RouteText.AxisName(axis) : control,
					"buttons" => $"Button {control}",
					_ => $"Hat {control}",
				};
				return rest.Length == 0 ? which : $"{which}, {Lower(CustomText.Words(rest[^1]))}";
		}

		var name = CustomText.Words(path[^1]);
		return path[^2] switch
		{
			"target" or "source" => ChangeWords.OfEnd(path[^2], name),
			_ => name,
		};

		static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];
	}

	/// <summary>The value that a change leads to.</summary>
	public static string Value(ProfileChange change) =>
		change.IsOrder ? "another order" : change.After is null ? change.Path.Length == 2 ? "removed" : "default" : Value(JsonNode.Parse(change.After));

	/// <summary>A value in one state of a profile. What it names is called by its name there, and not by its id.</summary>
	/// <param name="path">As in <see cref="ProfileChange.Path"/>.</param>
	/// <param name="json">Null if the setting isn't there, which leaves it at its default.</param>
	public static string Value(ProfileDocument document, ImmutableArray<string> path, string? json)
	{
		// A list without ids is one value, which the profile itself can say better than its JSON.
		if (path is ["layers", var mode, "onActivated" or "onDeactivated" or "blocks"])
		{
			var of = json is null ? null : ModeTree.Find(document.Layers ?? [], mode);
			return path[2] switch
			{
				"blocks" => Blocks(document, of?.Blocks),
				"onActivated" => Steps(document, of?.OnActivated),
				_ => Steps(document, of?.OnDeactivated),
			};
		}

		if (json is null)
		{
			return "default";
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
			?? document.Computed?.GetValueOrDefault(id)?.Name
			?? id;
	}

	/// <summary>What there is here, in the place of a change made elsewhere.</summary>
	public static string Here(MergeChange change) => change.Ours switch
	{
		[] => change.Theirs.IsOrder ? string.Empty
			: change.Theirs.Before is { } before ? Value(JsonNode.Parse(before)) : change.Theirs.Path.Length == 2 ? "not there" : "default",
		[var ours] when ours.Path.Length <= change.Theirs.Path.Length => Value(ours),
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
