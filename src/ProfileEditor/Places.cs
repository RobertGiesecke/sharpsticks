using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the middle of the page shows.</summary>
public enum EditorTab
{
	Routes,
	Inputs,
	Outputs,
	Devices,
	Profile,
}

/// <summary>
/// What is selected in a pane that the workspace doesn't know about. The pane reads it when it is
/// created and calls <see cref="SelectDevice"/> or <see cref="SelectVersion"/> when the user selects
/// something, so that back and forward find it again.
/// </summary>
public sealed class PaneSelection
{
	private static readonly ConditionalWeakTable<Workspace, PaneSelection> Selections = [];

	public static PaneSelection Of(Workspace work) => Selections.GetValue(work, static _ => new());

	/// <summary>
	/// A line of the Devices tab: "device/" or "output/" with the id it has in the profile, "mouse" or
	/// "keyboard". The pane may use other texts for lines that are not in the profile.
	/// </summary>
	public string? Device { get; private set; }

	/// <summary>The name of a kept version. Null for the line "Now".</summary>
	public string? Version { get; private set; }

	public event Action? Changed;

	public void SelectDevice(string? device)
	{
		if (Device != device)
		{
			Device = device;
			Changed?.Invoke();
		}
	}

	public void SelectVersion(string? version)
	{
		if (Version != version)
		{
			Version = version;
			Changed?.Invoke();
		}
	}
}

/// <summary>What the page shows: everything needed to come back to it.</summary>
public sealed record Place
{
	public required string Profile { get; init; }
	public EditorTab Tab { get; init; }
	public string Mode { get; init; } = LayerDto.MainId;
	public string? Route { get; init; }

	/// <summary>The device of the Inputs or Outputs tab, as <see cref="ControlGroup.Id"/>.</summary>
	public string? Group { get; init; }

	/// <summary>The selected control in it, as <see cref="ControlLine.Origin"/>.</summary>
	public string? Origin { get; init; }

	public string? Device { get; init; }
	public string? Version { get; init; }

	/// <summary>What is selected in the tab. Null if nothing is.</summary>
	[JsonIgnore]
	public string? Selected => Tab switch
	{
		EditorTab.Routes => Route,
		EditorTab.Inputs or EditorTab.Outputs => Origin,
		EditorTab.Devices => Device,
		_ => Version,
	};

	private bool IsControls => Tab is EditorTab.Inputs or EditorTab.Outputs;

	/// <summary>Whether both are one entry of the history. The Profile tab is the same in every mode.</summary>
	public bool IsSame(Place other) =>
		Tab == other.Tab
		&& ProfileIds.Comparer.Equals(Profile, other.Profile)
		&& (Tab == EditorTab.Profile || ProfileIds.Comparer.Equals(Mode, other.Mode))
		&& (!IsControls || Group == other.Group)
		&& Selected == other.Selected;

	/// <summary>Whether only the selection in the list differs.</summary>
	public bool IsSameList(Place other) =>
		Tab == other.Tab && ProfileIds.Comparer.Equals(Profile, other.Profile) && ProfileIds.Comparer.Equals(Mode, other.Mode);

	/// <summary>Whether nothing was selected here yet, so that a first selection needs no way back.</summary>
	public bool IsBlankFor(Place next) => Selected is null && (!IsControls || Group is null || Group == next.Group);
}

/// <summary>Places in the words of the user, and what is left of a place after the profile has changed.</summary>
public static class PlaceText
{
	private const string DevicePrefix = "device/";
	private const string OutputPrefix = "output/";
	private const string Mouse = "mouse";
	private const string Keyboard = "keyboard";

	public static string DeviceKey(string alias) => DevicePrefix + alias;
	public static string OutputKey(string id) => OutputPrefix + id;

	/// <summary>Null if the place doesn't exist anymore.</summary>
	public static (string Title, string Detail)? Describe(Workspace work, Place place)
	{
		var document = work.Document;
		if (ModeTree.Find(work.Layers, place.Mode) is not { } mode)
		{
			return null;
		}

		var title = place.Tab switch
		{
			EditorTab.Routes => Route(work, place, mode),
			EditorTab.Inputs or EditorTab.Outputs => Control(document, place),
			EditorTab.Devices => Device(document, place.Device),
			_ => place.Version is { } name && StoredVersion.Parse(name) is { } version
				? $"Version applied {ProfileVersions.When(version.SavedAt.LocalDateTime, DateTime.Now)}"
				: $"Profile {document.Name}",
		};
		return title is null ? null : (title, ModeTree.Name(mode));
	}

	/// <summary>The place, without the parts that don't exist anymore.</summary>
	public static Place Nearest(Workspace work, Place place)
	{
		if (ModeTree.Find(work.Layers, place.Mode) is null)
		{
			place = place with { Mode = LayerDto.MainId, Route = null };
		}

		if (place.Route is not null && !HasRoute(work, place.Route, place.Mode))
		{
			place = place with { Route = null };
		}

		if (place.Group is not null && GroupName(work.Document, place) is null)
		{
			place = place with { Group = null, Origin = null };
		}

		return Device(work.Document, place.Device) is null ? place with { Device = null } : place;
	}

	/// <summary>Input and output of a route, as the route list shows them.</summary>
	public static string Route(RouteText text, RouteDto route)
	{
		var line = text.Line(route);
		var output = route is ZonesRouteDto { Zones: { IsDefaultOrEmpty: false } zones }
			? string.Join(", ", zones.Select(zone => text.Target(zone.Target).Name))
			: line.Output.Name;
		return $"{line.Input.Name} → {output}";
	}

	/// <summary>
	/// Where a problem can be fixed. Null if no part of the page shows it: a shared curve that no
	/// route uses.
	/// </summary>
	public static Place? Of(Workspace work, ProfileProblem problem)
	{
		var document = work.Document;
		var place = new Place { Profile = work.ProfileId, Mode = work.Layer.Id };
		var end = problem.Path.AsSpan().IndexOfAny('.', '[');
		var part = end < 0 ? problem.Path : problem.Path[..end];
		var id = problem.Ids.IsDefaultOrEmpty ? null : problem.Ids[0];
		switch (part)
		{
			case "routes" when document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route:
				return place with { Mode = route.Layer, Route = route.Id };
			case "layers" when id is not null:
				return place with { Mode = id };
			case "layerControls" when document.LayerControls.OrEmpty().FirstOrDefault(control => ProfileIds.Comparer.Equals(control.Id, id)) is { } control:
				// The button is part of the setup of the mode it switches to.
				var mode = control switch
				{
					HoldLayerDto hold => hold.Layer,
					CycleLayersDto cycle => cycle.Layers.OrEmpty().FirstOrDefault(),
					_ => null,
				};
				return place with { Mode = mode ?? LayerDto.MainId };
			case "curves" when id is not null:
				return OfCurve(work, id);
			case "devices" when id is not null:
				return place with { Tab = EditorTab.Devices, Device = DeviceKey(id) };
			case "outputs" when id is not null:
				return place with { Tab = EditorTab.Devices, Device = OutputKey(id) };
			case "layers" or "routes" or "layerControls":
				return place;
			case "curves":
				return null;
			default:
				return place with { Tab = EditorTab.Profile };
		}
	}

	/// <summary>The first route that uses a shared curve: the details show the curve of a route.</summary>
	//TODO: open the precision side of a blend if the curve is only used there. The details keep that choice to themselves.
	public static Place? OfCurve(Workspace work, string id)
	{
		foreach (var route in work.Document.Routes.OrEmpty())
		{
			if (DetailsCurves.Uses(work.Document with { Routes = [route] }, id) > 0)
			{
				return new() { Profile = work.ProfileId, Mode = route.Layer, Route = route.Id };
			}
		}

		return null;
	}

	private static bool HasRoute(Workspace work, string routeId, string modeId) =>
		ModeTree.Find(work.Layers, modeId) is { } mode
		&& work.Document.Routes.OrEmpty().FirstOrDefault(route => route.Id == routeId) is { } route
		&& ModeTree.IsUnder(work.Layers, mode, route.Layer);

	private static string? Route(Workspace work, Place place, LayerDto mode) =>
		place.Route is null ? "Routes"
		: HasRoute(work, place.Route, mode.Id)
			? Route(new RouteText(work.Document), work.Document.Routes.OrEmpty().First(route => route.Id == place.Route))
			: null;

	private static string? Control(ProfileDocument document, Place place)
	{
		var isInput = place.Tab == EditorTab.Inputs;
		if (place.Group is null)
		{
			return isInput ? "Inputs" : "Outputs";
		}

		if (GroupName(document, place) is not { } group)
		{
			return null;
		}

		return place.Origin is null
			? (isInput ? "Inputs of " : "Outputs of ") + group
			: (isInput ? "Input " : "Output ") + (ControlName(document, place) ?? $"{group} {place.Origin}");
	}

	private static string? GroupName(ProfileDocument document, Place place) => place.Group switch
	{
		Mouse => "Mouse",
		Keyboard => "Keyboard",
		{ } group when place.Tab == EditorTab.Outputs => document.Outputs is { } outputs && Find(outputs.Keys, group) is { } id
			? outputs[id].Name ?? id
			: null,
		{ } group => document.Devices is { } devices && Find(devices.Keys, group) is { } alias ? devices[alias].Name ?? alias : null,
		_ => null,
	};

	// The lists know a device by its normalized id.
	private static string? Find(IEnumerable<string> ids, string group) =>
		group.StartsWith(DevicePrefix, StringComparison.Ordinal)
			? ids.FirstOrDefault(id => ProfileIds.Comparer.Equals(id, group[DevicePrefix.Length..]))
			: null;

	/// <summary>The user's name for a control. Null if it has none.</summary>
	private static string? ControlName(ProfileDocument document, Place place)
	{
		var text = new RouteText(document);
		var isInput = place.Tab == EditorTab.Inputs;
		var id = Find((isInput ? document.Devices?.Keys : document.Outputs?.Keys) ?? [], place.Group!);
		if (id is null)
		{
			return null;
		}

		Endpoint? end = null;
		if (place.Origin!.StartsWith("Button ", StringComparison.Ordinal) && int.TryParse(place.Origin["Button ".Length..], out var button))
		{
			end = isInput
				? text.Source(new DeviceButtonSourceDto { Device = id, Button = button })
				: text.Target(new OutputButtonTargetDto { Output = id, Button = button });
		}
		else
		{
			foreach (var axis in Enum.GetValues<Axis>())
			{
				if (RouteText.AxisName(axis) == place.Origin)
				{
					end = isInput
						? text.Source(new DeviceAxisSourceDto { Device = id, Axis = axis })
						: text.Target(new AxisTargetDto { Output = id, Axis = axis });
					break;
				}
			}
		}

		return end is { IsNamed: true } ? end.Name : null;
	}

	private static string? Device(ProfileDocument document, string? device)
	{
		switch (device)
		{
			case null:
				return "Devices";
			case Mouse:
				return "Device Mouse";
			case Keyboard:
				return "Device Keyboard";
		}

		if (device.StartsWith(DevicePrefix, StringComparison.Ordinal))
		{
			return document.Devices?.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, device[DevicePrefix.Length..])) is { Key: { } alias } found
				? $"Device {found.Value.Name ?? alias}"
				: null;
		}

		if (device.StartsWith(OutputPrefix, StringComparison.Ordinal))
		{
			return document.Outputs?.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, device[OutputPrefix.Length..])) is { Key: { } id } found
				? $"Device {found.Value.Name ?? id}"
				: null;
		}

		// A line of the Devices tab for something that isn't in the profile.
		return "Devices";
	}
}
