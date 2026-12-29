using System.Globalization;
using System.Runtime.CompilerServices;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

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

	/// <summary>The name of a kept version, or another branch as in <see cref="VersionsView.KeyOf"/>. Null for the line "Now".</summary>
	public string? Version { get; private set; }

	/// <summary>The id of a package in the Profile tab, whose details are shown. Null while a version is selected.</summary>
	public string? Extension { get; private set; }

	/// <summary>The details of a route with a blend show its precision curve and not the normal one.</summary>
	public bool ShowsPrecision { get; set; }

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
		if (Version != version || Extension is not null)
		{
			(Version, Extension) = (version, null);
			Changed?.Invoke();
		}
	}

	public void SelectExtension(string? extension)
	{
		if (Extension != extension)
		{
			(Version, Extension) = (null, extension);
			Changed?.Invoke();
		}
	}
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
			_ => place.Extension is { } extension ? $"Extension {extension}"
				: VersionsView.Of(work).Branches.FirstOrDefault(branch => VersionsView.KeyOf(branch.Id) == place.Version) is { } branch ? $"Branch {branch.Name}"
				: place.Version is { } name && StoredVersion.Parse(name) is { } version
				? $"Version of {ProfileVersions.When(version.SavedAt.LocalDateTime, DateTime.Now)}"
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

		if (IsComputed(place) && ComputedInputs.Find(work.Document, place.Origin) is null || IsState(place) && States.Find(work.Document, place.Origin) is null)
		{
			place = place with { Origin = null };
		}

		return Device(work.Document, place.Device) is null ? place with { Device = null } : place;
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
			case ComputedInputs.Group when id is not null:
				return place with { Tab = EditorTab.Inputs, Group = ComputedInputs.GroupOf(document, id), Origin = ComputedInputs.Origin(id) };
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

	/// <summary>
	/// What a path such as "routes[3].modifier" is in, by the user's names, and where the page shows it. Null if the
	/// profile has nothing there.
	/// </summary>
	public static (string Text, Place? Place)? OfPath(Workspace work, string path)
	{
		var document = work.Document;
		var end = path.AsSpan().IndexOfAny('.', '[');
		if (end < 0)
		{
			return null;
		}

		var rest = path[(end + 1)..];
		var stop = rest.AsSpan().IndexOfAny('.', ']');
		var name = stop < 0 ? rest : rest[..stop];
		var index = int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : -1;
		var problem = new ProfileProblem { Severity = ProblemSeverity.Warning, Code = string.Empty, Path = path, Message = string.Empty };
		switch (path[..end])
		{
			case "routes" when document.Routes.OrEmpty() is var routes && index >= 0 && index < routes.Length:
				var route = routes[index];
				return ($"{new RouteText(document).Name(route)}, {ModeTree.Name(work.Layers, route.Layer)}", Of(work, problem with { Ids = [route.Id] }));
			case "layers" when document.Layers.OrEmpty() is var layers && index >= 0 && index < layers.Length:
				return ($"Steps of {ModeTree.Name(layers[index])}", Of(work, problem with { Ids = [layers[index].Id] }));
			case "curves" when document.Curves?.GetValueOrDefault(name) is { } curve:
				return ($"Shared modifier {SharedModifiers.Name(document, curve)}", OfCurve(work, name));
			case ComputedInputs.Group when document.Computed?.GetValueOrDefault(name) is { } source:
				return ($"{(States.Is(source) ? "State" : "Input")} {ComputedInputs.Name(document, source)}", Of(work, problem with { Ids = [name] }));
			default:
				return null;
		}
	}

	/// <summary>Where custom types are used. Several settings of one route are one line.</summary>
	public static IEnumerable<(string Text, Place? Place)> OfUses(Workspace work, IEnumerable<CustomUse> uses) =>
		uses.Select(use => OfPath(work, use.Path) ?? (use.Path, null)).DistinctBy(static use => use.Text);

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

	private static bool HasRoute(Workspace work, string routeId, string modeId) =>
		ModeTree.Find(work.Layers, modeId) is { } mode
		&& work.Document.Routes.OrEmpty().FirstOrDefault(route => route.Id == routeId) is { } route
		&& ModeTree.IsUnder(work.Layers, mode, route.Layer);

	private static string? Route(Workspace work, Place place, LayerDto mode) =>
		place.Route is null ? "Routes"
		: HasRoute(work, place.Route, mode.Id)
			? $"Route {new RouteText(work.Document).Name(work.Document.Routes.OrEmpty().First(route => route.Id == place.Route))}"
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

		if (IsComputed(place))
		{
			return place.Origin is null ? "Computed inputs"
				: ComputedInputs.Find(document, place.Origin) is { } source ? $"Input {ComputedInputs.Name(document, source)}"
				: null;
		}

		if (IsState(place))
		{
			return place.Origin is null ? States.GroupName
				: States.Find(document, place.Origin) is { } state ? $"State {States.Name(document, state)}"
				: null;
		}

		return place.Origin is null
			? (isInput ? "Inputs of " : "Outputs of ") + group
			: (isInput ? "Input " : "Output ") + (ControlName(document, place) ?? $"{group} {place.Origin}");
	}

	private static bool IsComputed(Place place) => place is { Tab: EditorTab.Inputs, Group: ComputedInputs.Group };
	private static bool IsState(Place place) => place is { Tab: EditorTab.Inputs, Group: States.Group };

	private static string? GroupName(ProfileDocument document, Place place) => place.Group switch
	{
		_ when IsComputed(place) => ComputedInputs.GroupName,
		_ when IsState(place) => States.GroupName,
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
