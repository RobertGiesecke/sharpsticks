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
				? new RouteText(document).Name(route)
				: null, "Route"),
			"curves" when id.Length > 0 => Find(document => document.Curves?.GetValueOrDefault(id)?.Name, "Curve"),
			"computed" when id.Length > 0 => Find(document => document.Computed?.GetValueOrDefault(id) is { } source ? ComputedInputs.Name(source) : null, "Computed input"),
			"layers" when id.Length > 0 => Find(document => ModeTree.Find(document.Layers ?? [], id) is { } layer ? ModeTree.Name(layer) : null, "Mode"),
			"layerControls" when id.Length > 0 => "Mode switch",
			"devices" when id.Length > 0 => Find(document => document.Devices?.GetValueOrDefault(id)?.Name, "Device"),
			"outputs" when id.Length > 0 => Find(document => document.Outputs?.GetValueOrDefault(id) is { } output ? output.Name ?? $"vJoy {output.DeviceId}" : null, "Output"),
			"name" => "Profile name",
			"layers" => "Modes",
			var other => CustomText.Words(other),
		};

		// The item's own ids say nothing. What is in a source, target or modifier is named by its last part.
		var setting = change.IsOrder ? "Order" : path.Length > 2 ? SettingOf(path) : string.Empty;
		return new(item, setting) { End = id.Length > 0 ? EndOf(ours, path[0], id) : null };

		string Find(Func<ProfileDocument, string?> name, string otherwise) => name(ours) ?? name(theirs) ?? otherwise;
	}

	private static Endpoint? EndOf(ProfileDocument document, string part, string id)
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

	private static string SettingOf(ImmutableArray<string> path)
	{
		var name = CustomText.Words(path[^1]);
		return path[^2] switch
		{
			"target" or "source" => $"{CustomText.Words(path[^2])}, {char.ToLowerInvariant(name[0])}{name[1..]}",
			_ => name,
		};
	}

	/// <summary>The value that a change leads to.</summary>
	public static string Value(ProfileChange change) =>
		change.IsOrder ? "another order" : change.After is null ? change.Path.Length == 2 ? "removed" : "default" : Value(JsonNode.Parse(change.After));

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

/// <summary>Which value of the profile a field of the page is for.</summary>
public static class EditedValue
{
	/// <summary>The path as in <see cref="ProfileChange.Path"/>. Empty for a field that isn't known here.</summary>
	//TODO: the fields of zones, macros, blends and custom types. They are only marked once they have changed the profile themselves.
	public static ImmutableArray<string> PathOf(Workspace work, string? elementId)
	{
		if (elementId == "pf-name")
		{
			return ["name"];
		}

		if (work.Route is not { } route)
		{
			return [];
		}

		var shared = RouteModifier.Has(route) ? RouteModifier.Curve(work.Document, RouteModifier.Get(route))?.SharedId : null;
		return elementId switch
		{
			"p-max" => Curve("max"),
			"p-exponent" => Curve("exponent"),
			"p-linear" => Curve("linearShare"),
			"p-saturation" => Curve("saturation"),
			"p-deadzone" => ["routes", route.Id, "source", "deadzone"],
			"p-scale" => ["routes", route.Id, "scale"],
			"p-offset" => ["routes", route.Id, "offset"],
			"p-sensitivity" => ["routes", route.Id, "sensitivity"],
			_ => [],
		};

		ImmutableArray<string> Curve(string setting) =>
			shared is not null ? ["curves", shared, setting] : ["routes", route.Id, "modifier", setting];
	}
}
