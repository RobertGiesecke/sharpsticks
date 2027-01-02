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

	/// <summary>The id of the shared modifier that is selected in the tab Modifiers.</summary>
	public string? Modifier { get; private set; }

	/// <summary>The part of it that its details have to open, see <see cref="Place.Stage"/>. They take it once.</summary>
	public string? ModifierStage { get; set; }

	/// <summary>The name of a kept version, or another branch as in <see cref="VersionsView.KeyOf"/>. Null for the line "Now".</summary>
	public string? Version { get; private set; }

	/// <summary>The id of a package in the Profile tab, whose details are shown. Null while a version is selected.</summary>
	public string? Extension { get; private set; }

	/// <summary>The id of one of several connections of <see cref="Extension"/>. Only its settings are shown then.</summary>
	public string? Connection { get; private set; }

	/// <summary>The details of a route with a blend show its precision curve and not the normal one.</summary>
	public bool ShowsPrecision { get; set; }

	public event Action? Changed;

	/// <summary>Something has led to a version, or to another branch, also if it was selected already. Its list should be seen then.</summary>
	public event Action? VersionAsked;

	public void SelectDevice(string? device)
	{
		if (Device != device)
		{
			Device = device;
			Changed?.Invoke();
		}
	}

	public void SelectModifier(string? modifier, string? stage = null)
	{
		if (Modifier != modifier || stage is not null)
		{
			(Modifier, ModifierStage) = (modifier, stage);
			Changed?.Invoke();
		}
	}

	/// <param name="version">See <see cref="Version"/>.</param>
	/// <param name="leadsThere">False if the user didn't ask to see it: it was only kept, or it is what the page showed before.</param>
	public void SelectVersion(string? version, bool leadsThere = true)
	{
		if (version is not null && leadsThere)
		{
			VersionAsked?.Invoke();
		}

		if (Version != version || Extension is not null)
		{
			(Version, Extension, Connection) = (version, null, null);
			Changed?.Invoke();
		}
	}

	public void SelectExtension(string? extension, string? connection = null)
	{
		if (Extension != extension || Connection != connection)
		{
			(Version, Extension, Connection) = (null, extension, connection);
			Changed?.Invoke();
		}
	}
}

/// <summary>Places in the words of the user, and what is left of a place after the profile has changed.</summary>
public static class PlaceText
{
	private const string DevicePrefix = ProblemPlace.DevicePrefix;
	private const string OutputPrefix = ProblemPlace.OutputPrefix;
	private const string Mouse = "mouse";
	private const string Keyboard = "keyboard";
	private const string Extensions = ControlsModel.ExtensionsGroup;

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
			EditorTab.Inputs or EditorTab.Outputs => Control(work, place),
			EditorTab.Modifiers => place.Modifier is not { } modifier ? "Modifiers"
				: document.Curves?.GetValueOrDefault(modifier) is { } shared ? $"Modifier {SharedModifiers.Name(document, shared)}"
				: null,
			EditorTab.Devices => Device(document, place.Device),
			_ => place.Extension is { } extension ? $"Extension {extension}"
				: VersionsView.Of(work).Branches.FirstOrDefault(branch => VersionsView.KeyOf(branch.Id) == place.Version) is { } branch ? $"Branch {branch.Name}"
				: place.Version is { } name && StoredVersion.Parse(name) is { } version
				? $"Version of {TimeText.WithinText(version.SavedAt.LocalDateTime, DateTime.Now)}"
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

		if (place.Group is not null && GroupName(work, place) is null)
		{
			place = place with { Group = null, Origin = null };
		}

		// A state can also be one that an extension brings.
		if ((IsComputed(place) || IsState(place)) && ComputedInputs.Find(work.Document, place.Origin) is null)
		{
			place = place with { Origin = null };
		}

		if (place.Modifier is not null && work.Document.Curves?.ContainsKey(place.Modifier) != true)
		{
			place = place with { Modifier = null };
		}

		if (place.Zone is not null && States.Find(work.Document, place.Zone) is null)
		{
			place = place with { Zone = null };
		}

		return Device(work.Document, place.Device) is null ? place with { Device = null } : place;
	}

	/// <summary>
	/// Where a problem can be fixed. Null if no part of the page shows it.
	/// </summary>
	public static Place? Of(Workspace work, ProfileProblem problem) => ProblemPlace.Target(work, problem);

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
				return ($"Shared modifier {SharedModifiers.Name(document, curve)}", OfModifier(work, name));
			case ComputedInputs.Group when DirectSources.IsDirect(name) && ControlsModel.Uses(work, ComputedInputs.Group, ComputedInputs.Origin(name)) is [var reader, ..]:
				return (reader.Text, reader.Place);
			case ComputedInputs.Group when document.Computed?.GetValueOrDefault(name) is { } source:
				return ($"{(States.Is(source) ? "State" : "Input")} {ComputedInputs.Name(document, source)}", Of(work, problem with { Ids = [name] }));
			case ValueOutputEdits.Part when ValueOutputEdits.All(document) is var outputs && index >= 0 && index < outputs.Length:
				return ($"Output {ValueOutputEdits.Name(document, outputs[index])}", Of(work, problem with { Ids = [outputs[index].Id] }));
			case CompanionEdits.Part when CompanionEdits.At(work, path) is { } companion:
				return ($"“{companion.Text}”", Of(work, problem));
			case "devices" when document.Devices?.GetValueOrDefault(name) is { } device:
				// A light in one of its pictures.
				return ($"{PictureName(device, path)} of {device.Name ?? name}", Of(work, problem with { Ids = [name] }));
			default:
				return null;
		}
	}

	private static string PictureName(DeviceDto device, string path) =>
		ProblemPlace.Split(path).FirstOrDefault(static part => part.Name == DevicePictures.Key).Index is { } index
		&& DevicePictures.Of(device).ElementAtOrDefault(index)?.Name is { Length: > 0 } given
			? $"Picture “{given}”"
			: "Picture";

	/// <summary>Where custom types are used. Several settings of one route are one line, and no line shows a path of the file.</summary>
	public static IEnumerable<(string Text, Place? Place)> OfUses(Workspace work, IEnumerable<CustomUse> uses) =>
		InOrder.OfPlaces(uses.Select(use => (use.Path, Found: OfPath(work, use.Path) ?? ("Somewhere in the profile", null))), static use => use.Path, static use => use.Found.Item1)
			.Select(static use => use.Found).DistinctBy(static use => use.Item1);

	/// <summary>A shared modifier in the tab that lists them.</summary>
	public static Place OfModifier(Workspace work, string id) => new() { Profile = work.ProfileId, Mode = work.Layer.Id, Tab = EditorTab.Modifiers, Modifier = id };

	private static bool HasRoute(Workspace work, string routeId, string modeId) =>
		ModeTree.Find(work.Layers, modeId) is { } mode
		&& work.Document.Routes.OrEmpty().FirstOrDefault(route => route.Id == routeId) is { } route
		&& ModeTree.IsUnder(work.Layers, mode, route.Layer);

	private static string? Route(Workspace work, Place place, LayerDto mode) =>
		place.Route is null ? "Routes"
		: HasRoute(work, place.Route, mode.Id)
			? $"Route {new RouteText(work.Document).Name(work.Document.Routes.OrEmpty().First(route => route.Id == place.Route))}"
			: null;

	private static string? Control(Workspace work, Place place)
	{
		var document = work.Document;
		var isInput = place.Tab == EditorTab.Inputs;
		if (place.Group is null)
		{
			return isInput ? "Inputs" : "Outputs";
		}

		if (GroupName(work, place) is not { } group)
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
				: ComputedInputs.Find(document, place.Origin) is { } made ? $"State {ComputedInputs.Name(document, made)}"
				: null;
		}

		if (isInput && place.Origin is { } origin && ReportedThings.NameAt(work, place.Group, origin) is { } thing)
		{
			return $"{group}: {thing}";
		}

		if (isInput && ReportedThings.IsGroup(place.Group))
		{
			return $"All of {group}";
		}

		return place.Origin is null
			? (isInput ? "Inputs of " : "Outputs of ") + group
			: (isInput ? "Input " : "Output ") + (ControlName(document, place) ?? $"{group} {place.Origin}");
	}

	private static bool IsComputed(Place place) => place is { Tab: EditorTab.Inputs, Group: ComputedInputs.Group };
	private static bool IsState(Place place) => place is { Tab: EditorTab.Inputs, Group: States.Group };

	private static string? GroupName(Workspace work, Place place) =>
		GroupName(work.Document, place) ?? (place.Tab == EditorTab.Inputs ? ReportedThings.NameOf(work, place.Group) : null);

	private static string? GroupName(ProfileDocument document, Place place) => place.Group switch
	{
		_ when IsComputed(place) => ComputedInputs.GroupName,
		_ when IsState(place) => States.GroupName,
		Mouse => "Mouse",
		Keyboard => "Keyboard",
		Extensions when place.Tab == EditorTab.Outputs => ControlsModel.ExtensionsName,
		{ } group when place.Tab == EditorTab.Outputs => document.Outputs is { } outputs && Find(outputs.Keys, group) is { } id
			? outputs[id].ShownName
			: null,
		{ } group => document.Devices is { } devices && Find(devices.Keys, group) is { } alias ? devices[alias].Name ?? alias : null,
		_ => null,
	};

	// The lists know a device by its normalized id.
	private static string? Find(IEnumerable<string> ids, string group) =>
		group.StartsWith(DevicePrefix, StringComparison.Ordinal)
			? ids.FirstOrDefault(id => ProfileIds.Comparer.Equals(id, group[DevicePrefix.Length..]))
			: null;

	/// <summary>The user's name for a control, or the device and what it is there. Null if it can't be found.</summary>
	private static string? ControlName(ProfileDocument document, Place place)
	{
		if (place is { Group: Extensions, Origin: { } key })
		{
			return CustomNames.OfKey(document, key);
		}

		var text = new RouteText(document);
		var isInput = place.Tab == EditorTab.Inputs;
		var id = Find((isInput ? document.Devices?.Keys : document.Outputs?.Keys) ?? [], place.Group!);
		if (id is null)
		{
			return null;
		}

		var end = InputNames.OfWord(place.Origin!) switch
		{
			{ Axis: { } axis } => isInput ? text.Source(new DeviceAxisSourceDto { Device = id, Axis = axis }) : text.Target(new AxisTargetDto { Output = id, Axis = axis }),
			{ Button: { } button } => isInput ? text.Source(new DeviceButtonSourceDto { Device = id, Button = button }) : text.Target(new OutputButtonTargetDto { Output = id, Button = button }),
			{ Hat: { } hat, Direction: { } direction } => isInput ? text.Source(new HatSourceDto { Device = id, Hat = hat, Direction = direction }) : text.Target(new OutputHatTargetDto { Output = id, Hat = hat, Direction = direction }),
			_ => null,
		};
		return end is null ? null : end.IsNamed ? end.Name : $"{end.Group} {end.Name}";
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
