using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Which controls the list shows.</summary>
public enum ControlScope
{
	All,
	Profile,
	Mode,
	Own,
}

/// <summary>One button, axis or key of a device, and what it does in the mode being edited.</summary>
public sealed record ControlLine
{
	/// <summary>The physical control, such as "Button 5". There is one of each in a group.</summary>
	public required string Origin { get; init; }

	/// <summary>What the list shows for it. A computed input has an id there, which says nothing to the user.</summary>
	public string Label
	{
		get => field ?? Origin;
		init;
	}

	/// <summary>The same part of a group as the device also reports it: "Hat 1 right" of "Button 18". Both are one line. Null if there is none.</summary>
	public HatSourceDto? Twin { get; init; }

	/// <summary>The device's words for it that <see cref="Label"/> doesn't have, "Button 18, Hat 1 right", if it is in a group. Dim behind it. Null for none.</summary>
	public string? Hardware { get; init; }

	/// <summary><see cref="Label"/> is the name that is shown, not one that the user gave it.</summary>
	public bool IsCalledByLabel => End.Name == Label;

	/// <summary>Everything else that a filter or a search finds it by. Empty without a group.</summary>
	public ImmutableArray<string> Words { get; init; } = [];

	public required Endpoint End { get; init; }

	/// <summary><see cref="Origin"/> of <see cref="Twin"/>.</summary>
	public string? TwinOrigin => Twin is { } twin ? RouteText.HatName(twin.Hat, twin.Direction) : null;

	/// <summary>Whether it is the line of a control, by either word that the device has for it.</summary>
	public bool Is(string? origin) => origin is not null && (origin == Origin || Twin is not null && origin == TwinOrigin);

	/// <summary>What a state is, if its name is the user's and doesn't say that.</summary>
	public string? About { get; init; }

	/// <summary>How the button of a state without a name of the user's counts, which its name says at its end. Null for everything else.</summary>
	public string? Way { get; init; }

	/// <summary>Not an output that exists, but a type of an extension. A route to it gets a new one, with its own settings.</summary>
	public bool IsNewOfType { get; init; }

	/// <summary>What its number is like, if it is a value. It isn't an axis then, although <see cref="Control"/> is stored like one. Null for everything else.</summary>
	public NumberFacts? Number { get; init; }

	/// <summary>It is one of the States tab.</summary>
	public bool IsState { get; init; }

	/// <summary>A state that is a zone of an axis or value.</summary>
	public bool IsZone { get; init; }

	/// <summary>A zone that is only on the bar of its axis or value, see <see cref="ControlGroup.Zones"/>.</summary>
	public bool IsUnlisted { get; init; }

	/// <summary>Not an input of the profile but what an extension reports, see <see cref="ReportedThings"/>. Its values can be added as inputs.</summary>
	public ReportedThing? Thing { get; init; }

	/// <summary>Something that an extension can make, see <see cref="ReportedThings"/>. Like <see cref="Thing"/>, but without a value.</summary>
	public OfferedKind? Offered { get; init; }

	/// <summary>It says what an extension can do, whatever the device. Nothing uses that, and it counts nowhere.</summary>
	public bool IsGeneral => Offered is { Device: null };

	/// <summary>The heading above it, and a smaller one below that. Null for a control, which has none.</summary>
	public string? Heading { get; init; }

	/// <inheritdoc cref="Heading"/>
	public string? Section { get; init; }

	/// <summary>The profile has an input for <see cref="Thing"/>, also if nothing uses it yet.</summary>
	public bool IsAdded { get; init; }

	/// <summary>What the list says in place of its name, where the label already has a part of that.</summary>
	public string? ListName { get; init; }

	/// <summary>What a route has as its source or target for this control, for the pickers.</summary>
	public object? Control { get; init; }

	/// <summary>What an input does, or what feeds an output. Empty if there is nothing in this mode.</summary>
	public string Use { get; init; } = string.Empty;

	/// <summary>The parts of <see cref="Use"/>, the most important first, for where there is no room for all of them.</summary>
	public ImmutableArray<string> Uses { get; init; } = [];

	/// <summary>The outputs or inputs named in <see cref="Use"/>, for their links. Null if there are none.</summary>
	public Endpoint? UseEnd { get; init; }

	/// <summary>How much of a use is the device in front of the first name, as in "VJoy1 · Button 4". Where there is no room it is what gives way first.</summary>
	/// <param name="use"><see cref="Use"/>, or the first of <see cref="Uses"/>.</param>
	public int DeviceIn(string use) => UseEnd?.Links.FirstOrDefault() is { Group.Length: > 0 } end && use.StartsWith($"{end.Group} · ", StringComparison.Ordinal) ? end.Group.Length + 3 : 0;

	/// <summary>The route to open. Null if nothing but a mode uses the control here.</summary>
	public RouteDto? Route { get; init; }

	public bool InProfile { get; init; }
	public bool InMode { get; init; }
	public bool IsOwn { get; init; }

	public bool IsIn(ControlScope scope) => scope switch
	{
		ControlScope.Profile => InProfile,
		ControlScope.Mode => InMode,
		ControlScope.Own => IsOwn,
		_ => true,
	};
}

/// <summary>A device, or the mouse or the keyboard, with everything it has.</summary>
public sealed record ControlGroup(string Id, string Name, string? Hint, ImmutableArray<ControlLine> Lines)
{
	/// <summary>For its tooltip: the button may be too narrow for the name.</summary>
	public string Title => string.IsNullOrEmpty(Hint) ? Name : $"{Name}: {Hint}";

	/// <summary>The id of the profile's device that it is, whose place among the tabs the user chooses. Null for everything else.</summary>
	public string? Device { get; init; }

	/// <summary>
	/// What the list shows too, although its own place is another group: buttons that code works out are as good as a state, and what
	/// an extension knows of a device belongs to the device. Not in the pickers and the search, which would have them twice.
	/// </summary>
	public ImmutableArray<ControlLine> Guests { get; init; } = [];

	/// <summary>What conditions read of an extension without an entry here. Only the list of the extension says so.</summary>
	public ImmutableArray<ControlLine> Direct { get; init; } = [];

	/// <summary>Zones that nobody wanted to have in the lists. They belong to their axis or value, and whoever types their name still finds them.</summary>
	public ImmutableArray<ControlLine> Zones { get; init; } = [];

	/// <summary>What the headings say, by <see cref="ControlLine.Heading"/>.</summary>
	public ImmutableSortedDictionary<string, HeadingNote> Notes { get; init; } = ImmutableSortedDictionary<string, HeadingNote>.Empty;

	/// <summary>Everything in the list.</summary>
	public ImmutableArray<ControlLine> Listed => Guests.IsEmpty ? Lines : [..Lines, ..Guests];

	/// <summary>Its device is not connected, nobody can tell which one it is, or it can't be read.</summary>
	public bool IsBad => Wait is not null || IsUnreadable;

	/// <summary>Its device is connected, but its controls report nothing.</summary>
	public bool IsUnreadable { get; init; }

	/// <summary>Why its controls report nothing. They are still listed, as the profile has them.</summary>
	public DeviceWait? Wait { get; init; }

	/// <summary>A connected device that isn't in the profile, so it has no controls here yet. See <see cref="OtherDevices"/>.</summary>
	public DeviceMatch? Other { get; init; }
}

/// <summary>What a heading says behind its name, such as why there is nothing below it.</summary>
/// <param name="IsBad">It is a fault.</param>
public sealed record HeadingNote(string Text, bool IsBad)
{
	/// <summary>It is no reason for a heading without anything below it.</summary>
	public bool IsOnlyAbove { get; init; }
}

/// <summary>Something that uses an input or output, and where that is.</summary>
/// <param name="Id">Of the route, of the mode or of the computed input.</param>
public sealed record ControlUse(string Id, string Text, Place Place)
{
	/// <summary>Null if it isn't a route.</summary>
	public RouteDto? Route { get; init; }

	/// <summary>The outputs of an input, or the input of an output. Null if the text names none.</summary>
	public Endpoint? End { get; init; }

	/// <summary><see cref="Text"/> in two parts, if it ends with how a button counts. Null if not.</summary>
	public NameWay? Way => NameWay.Of(Text, End?.Links.LastOrDefault()?.Way);

	/// <summary>What stands behind the text and is no part of the link.</summary>
	public string? Detail { get; init; }
}

/// <summary>Where the Inputs or Outputs list has a control.</summary>
public sealed record ControlSpot(bool IsOutput, string Group, string Origin)
{
	/// <summary>A state that code works out is in both lists. Links lead to the one of the states.</summary>
	public Place In(Workspace work) => Group == ComputedInputs.Group && DirectSources.IsDirect(Origin) ? DirectOffers.PlaceOf(work, Origin) : !IsOutput && Group == States.Group && States.Find(work.Document, Origin) is not null ? PickerStates.PlaceOf(work, Origin) : new()
	{
		Profile = work.ProfileId, Mode = work.Layer.Id, Tab = IsOutput ? EditorTab.Outputs : EditorTab.Inputs, Origin = Origin,
		Group = !IsOutput && Group == ComputedInputs.Group && ComputedInputs.IsButton(work.Kinds, ComputedInputs.Find(work.Document, Origin)) ? States.Group : Group,
	};
}

/// <summary>
/// What the user looked at in the two lists. Kept with the workspace, because a pane is created
/// again each time its tab is opened.
/// </summary>
public sealed class ControlsView
{
	private static readonly ConditionalWeakTable<Workspace, ControlsView> Views = [];

	public static ControlsView Of(Workspace work) => Views.GetValue(work, static _ => new());

	public ControlScope Scope { get; set; }

	/// <summary>The Inputs list selects the control that moves.</summary>
	public bool Follows { get; set; }

	/// <summary>Back, forward or search has chosen the control, so the next list doesn't choose the one of the selected route.</summary>
	public bool IsPlaced { get; set; }

	/// <summary>The device that the Inputs tab goes back to after the States tab, which is the same list.</summary>
	private string? _DeviceGroup;

	/// <summary>Whether the list of inputs is that of the States tab.</summary>
	public bool ShowsStates => Inputs.Group == States.Group;

	public void ShowStates()
	{
		if (!ShowsStates)
		{
			(_DeviceGroup, Inputs.Origin, Inputs.Group) = (Inputs.Group, null, States.Group);
		}

		IsPlaced = true;
	}

	/// <summary>The Inputs tab is opened. Whoever has chosen a device for it stays right.</summary>
	public void ShowDevices()
	{
		if (ShowsStates)
		{
			(Inputs.Origin, Inputs.Group) = (null, _DeviceGroup);
		}
	}

	/// <summary>What the Inputs list is filtered by when it is shown next, as if it had been typed there. The list takes it once.</summary>
	public string? FilterWanted { get; set; }

	/// <summary>The list that is shown puts the cursor into the name of the selected control.</summary>
	public event Action? NameWanted;

	public void AskName() => NameWanted?.Invoke();

	public ControlsPlace Inputs { get; } = new();
	public ControlsPlace Outputs { get; } = new();
}

public sealed class ControlsPlace
{
	/// <summary>The list has selected another device or control.</summary>
	public event Action? Changed;

	public string? Group
	{
		get;
		set => Set(ref field, value);
	}

	public string? Origin
	{
		get;
		set
		{
			if (field != value)
			{
				// It was one of the axis before.
				_Zone = null;
			}

			Set(ref field, value);
		}
	}

	private string? _Zone;

	/// <summary>See <see cref="Place.Zone"/>.</summary>
	public string? Zone
	{
		get => _Zone;
		set => Set(ref _Zone, value);
	}

	private void Set(ref string? field, string? value)
	{
		if (field != value)
		{
			field = value;
			Changed?.Invoke();
		}
	}
}

/// <summary>Builds the lists of the Inputs and Outputs tabs.</summary>
public sealed class ControlsModel
{
	internal const string MouseGroup = "mouse";
	internal const string KeyboardGroup = "keyboard";

	/// <summary>The outputs that the user's own code and packages bring.</summary>
	internal const string ExtensionsGroup = "extensions";
	internal const string ExtensionsName = "Extensions";


	private readonly record struct ControlId(string Group, string Origin);

	private sealed class Usage
	{
		public List<string> Texts { get; } = [];

		/// <summary>The controls that the texts name, in the same order.</summary>
		public List<Endpoint> Ends { get; } = [];
		/// <summary>What is between the texts. A comma isn't enough beside an expression.</summary>

		public RouteDto? Route { get; set; }
		public bool InProfile { get; set; }
		public bool InMode { get; set; }
		public bool IsOwn { get; set; }

		public void Say(string text, Endpoint? end = null)
		{
			if (text.Length > 0 && !Texts.Contains(text))
			{
				Texts.Add(text);
				if (end is not null)
				{
					Ends.AddRange(end.Links);
				}
			}
		}
	}

	private readonly Workspace _Work;
	private readonly ProfileDocument _Document;
	private readonly RouteText _Text;
	private readonly Dictionary<ControlId, Usage> _Usages = [];

	// A profile can use keys that have no name in the library, by their number.
	private readonly HashSet<Key> _UsedKeys = [];

	private ControlsModel(Workspace work)
	{
		_Work = work;
		_Document = work.Document;
		_Text = new(_Document);
	}

	/// <param name="work">The profile.</param>
	/// <param name="live">Adds what the devices report and the profile doesn't know.</param>
	/// <param name="allDirections">
	/// Also the diagonals of a hat that nothing uses and that have no name. A list of inputs leaves those out; whoever
	/// chooses an input can take one.
	/// </param>
	public static ImmutableArray<ControlGroup> Inputs(Workspace work, LiveControls? live = null, bool allDirections = false)
	{
		var model = new ControlsModel(work);
		model.CollectInputs();
		return model.InputGroups(live, allDirections);
	}

	/// <summary>
	/// How many hats each device of the profile has here: what the connected device says, or else what the profile kept
	/// of it. A profile from before hats were read kept nothing.
	/// </summary>
	public static Dictionary<string, int> HatCounts(Workspace work)
	{
		var devices = work.Document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;
		var counts = new Dictionary<string, int>(ProfileIds.Comparer);
		foreach (var match in DeviceMatch.Find(devices, DevicesView.Of(work).Report.List))
		{
			if (match.Alias is { } alias)
			{
				var identity = devices[alias].Identities?.GetValueOrDefault(DevicesView.Of(work).Report.System) ?? devices[alias].Identities?.Values.FirstOrDefault();
				counts[alias] = Math.Clamp(match.Current?.HatCount ?? identity?.HatCount ?? 0, 0, HatStates.MaxHats);
			}
		}

		return counts;
	}

	/// <summary>
	/// The line of an axis or a button of one of the profile's devices, also of one that the list doesn't have because
	/// neither the profile nor the device has said that it exists. Null without the device.
	/// </summary>
	/// <param name="work">The profile.</param>
	/// <param name="alias">The device.</param>
	/// <param name="source">A <see cref="DeviceAxisSourceDto"/>, a <see cref="DeviceButtonSourceDto"/> or a <see cref="HatSourceDto"/> of it.</param>
	internal static (ControlGroup Group, ControlLine Line)? InputLine(Workspace work, string alias, object source)
	{
		var model = new ControlsModel(work);
		model.CollectInputs();
		var id = DeviceGroup(alias);
		if (model.InputGroups(null, allDirections: true).FirstOrDefault(group => group.Id == id) is not { } found)
		{
			return null;
		}

		var line = source is DeviceAxisSourceDto axis ? model.Line(id, axis) : model.Line(id, (ButtonSourceDto)source);
		return (found, found.Lines.FirstOrDefault(known => known.Origin == line.Origin) ?? line);
	}

	/// <summary>The line of a key or a button of the mouse. Null if the list has none for it.</summary>
	internal static (ControlGroup Group, ControlLine Line)? InputLine(Workspace work, object source)
	{
		var model = new ControlsModel(work);
		model.CollectInputs();
		return model.Id(source) is { } id && model.InputGroups(null, allDirections: true).FirstOrDefault(group => group.Id == id.Group) is { } found
		       && found.Lines.FirstOrDefault(known => known.Origin == id.Origin) is { } line
			? (found, line)
			: null;
	}

	/// <param name="work">The profile.</param>
	/// <param name="allDirections">Also the diagonals of a hat that nothing uses and that have no name, for whoever chooses an output. The list leaves those out.</param>
	public static ImmutableArray<ControlGroup> Outputs(Workspace work, bool allDirections = false)
	{
		var model = new ControlsModel(work);
		model.CollectOutputs();
		return model.OutputGroups(allDirections);
	}

	/// <summary>Where the list finds the input or output of a route. Null if it isn't in the list.</summary>
	public static (string Group, string Origin)? Find(Workspace work, RouteDto route, bool outputs)
	{
		var model = new ControlsModel(work);
		var found = outputs
			? model.Targets(route).Select(static id => (ControlId?)id).FirstOrDefault()
			: model.Sources(route).Select(static id => (ControlId?)id).FirstOrDefault();
		return found is { } id ? (id.Group, id.Origin) : null;
	}

	/// <summary>Which of the outputs of a route a row of the Outputs list is: 0 for the first. -1 if it is none of them.</summary>
	public static int OutputIndex(Workspace work, RouteDto route, string? group, string? origin)
	{
		var index = 0;
		foreach (var id in new ControlsModel(work).Targets(route))
		{
			if ((id.Group, id.Origin) == (group, origin))
			{
				return index;
			}

			index++;
		}

		return -1;
	}

	/// <summary>Where the lists have a control. Null if they don't have it.</summary>
	public static ControlSpot? Find(Workspace work, Endpoint end)
	{
		var model = new ControlsModel(work);
		return end.Control switch
		{
			AxisSourceDto source => At(false, model.Id(source)),
			ButtonSourceDto source => At(false, model.Id(source)),
			AxisTargetDto target => At(true, Id(target)),
			ButtonTargetDto target => At(true, model.Id(target)),
			ValueOutputDto output => At(true, Id(output)),
			MouseDirection direction => At(true, Id(direction)),
			ScrollAxis axis => At(true, Id(axis)),
			_ => null,
		};

		static ControlSpot? At(bool isOutput, ControlId? found) => found is { } id ? new(isOutput, id.Group, id.Origin) : null;
	}

	/// <summary>Everything that sends to an output, in all modes, and from which input.</summary>
	public static List<ControlUse> OutputUses(Workspace work, string group, string origin)
	{
		var model = new ControlsModel(work);
		var wanted = new ControlId(group, origin);
		var place = new Place { Profile = work.ProfileId };
		var uses = new List<ControlUse>();
		foreach (var output in ValueOutputEdits.All(work.Document).Where(output => Id(output) == wanted))
		{
			// What it shows is decided by its rules, and not by routes.
			var schema = ValueOutputEdits.Schema(work.Kinds, output);
			foreach (var rule in output.Rules.OrEmpty())
			{
				var end = rule.Along is { } along ? model._Text.Source(along) : rule.When is InputConditionDto input ? model._Text.Source(input.Source) : null;
				uses.Add(new(rule.Id, ValueOutputEdits.Said(work.Document, schema, rule), rule.When switch
				{
					LayerConditionDto mode => place with { Mode = mode.Layer },
					_ when end is not null && Find(work, end) is { } spot => spot.In(work),
					_ => place with { Mode = work.Layer.Id },
				}) { End = end });
			}
		}

		foreach (var layer in work.Layers)
		{
			var ofMode = place with { Mode = layer.Id };
			foreach (var route in work.Document.Routes.OrEmpty().Where(route => ProfileIds.Comparer.Equals(route.Layer, layer.Id)))
			{
				if (model.Targets(route).Contains(wanted))
				{
					// The route itself is called like this output, which says nothing here, unless it has a name.
					var line = model._Text.Line(route);
					var isNamed = route is MacroRouteDto { Name: not null };
					uses.Add(new(route.Id, $"{ModeName(layer)}: {(isNamed ? $"{line.Output.Name}, " : null)}from {line.Input.Full}", ofMode with { Route = route.Id })
					{
						Route = route, End = isNamed ? Endpoint.Join([line.Output, line.Input], ", ") : line.Input,
					});
				}
			}

			if (model.Steps(layer.OnActivated).Concat(model.Steps(layer.OnDeactivated)).Contains(wanted))
			{
				uses.Add(new(layer.Id, $"{ModeName(layer)}: a step on entering or leaving", ofMode));
			}
		}

		return uses;
	}

	/// <summary>Everything that reads an input, in all modes, and what it does with it.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="group">See <see cref="ControlGroup.Id"/>.</param>
	/// <param name="origin">See <see cref="ControlLine.Origin"/>.</param>
	public static List<ControlUse> Uses(Workspace work, string group, string origin) => Uses(work, group, origin, DeviceOf(work.Document, group));

	/// <param name="device">The name of the device whose input was asked for. A light of it doesn't say its device.</param>
	private static List<ControlUse> Uses(Workspace work, string group, string origin, string? device)
	{
		var model = new ControlsModel(work);
		var wanted = new ControlId(group, origin);
		var place = new Place { Profile = work.ProfileId };
		var uses = new List<ControlUse>();
		foreach (var layer in work.Layers)
		{
			var ofMode = place with { Mode = layer.Id };
			foreach (var route in work.Document.Routes.OrEmpty().Where(route => ProfileIds.Comparer.Equals(route.Layer, layer.Id)))
			{
				// Without a name, a macro would be called like this input.
				var does = $"{ModeName(layer)}: {(route is MacroRouteDto ? model.Does(model._Text.Line(route)) : model._Text.Name(route))}";
				var end = Endpoint.Join(model._Text.Outputs(route), ", ");
				if (model.Sources(route).Any(id => id == wanted))
				{
					uses.Add(new(route.Id, does, ofMode with { Route = route.Id }) { Route = route, End = end });
				}

				uses.AddRange(model.Helpers(route).Where(helper => helper.Id == wanted)
					.Select(helper => new ControlUse(route.Id, $"{does} ({helper.Role})", ofMode with { Route = route.Id }) { Route = route, End = end }));
			}

			if (model.InSteps(layer.OnActivated).Concat(model.InSteps(layer.OnDeactivated)).Contains(wanted))
			{
				uses.Add(new(layer.Id, $"{ModeName(layer)}: a step on entering or leaving", ofMode));
			}
		}

		foreach (var control in work.Document.LayerControls.OrEmpty().Where(control => Read(control.Source).Any(source => model.Id(source) == wanted)))
		{
			foreach (var layer in Switched(control).Select(id => ModeTree.Find(work.Layers, id)).OfType<LayerDto>())
			{
				uses.Add(new(layer.Id, $"Switches to {ModeName(layer)}", place with { Mode = layer.Id }));
			}

			if (control is PreviousLayerDto)
			{
				uses.Add(new(control.Id, "Goes back to the mode before", place with { Mode = LayerDto.MainId }));
			}
		}

		if (work.Document.PausedWhile is { } paused && Read(paused).Any(source => model.Id(source) == wanted))
		{
			uses.Add(new("pausedWhile", "Pauses the profile", place with { Mode = work.Layer.Id, Tab = EditorTab.Profile }));
		}

		foreach (var output in ValueOutputEdits.All(work.Document))
		{
			if (output.Rules.OrEmpty().Any(rule => ValueOutputEdits.SourcesOf(rule).Any(source => model.Id(source) == wanted)))
			{
				var end = PictureLights.EndOf(work.Document, output, work.Kinds);
				uses.Add(new(output.Id, $"Rule of {end.Name}{(end.Group.Length > 0 && end.Group != device ? $", {end.Group}" : null)}", place with { Mode = work.Layer.Id, Tab = EditorTab.Outputs, Group = ExtensionsGroup, Origin = Id(output).Origin }) { End = end });
			}
		}

		foreach (var (id, source) in work.Document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty)
		{
			if (model.Reads(source).Any(read => read.Id == wanted))
			{
				if (source.IsListed == false)
				{
					uses.AddRange(Uses(work, States.Group, ComputedInputs.Origin(id), device).Select(use => use with { Detail = States.ShortZone(work.Document, source) }));
					continue;
				}

				var name = States.ShortOf(work.Document, new ComputedButtonSourceDto { Source = id }) ?? ComputedInputs.Name(work.Document, source);
				uses.Add(new(id, States.Is(source) ? $"State {name}" : $"{ComputedInputs.GroupName}: {name}",
					place with { Mode = work.Layer.Id, Tab = EditorTab.Inputs, Group = ComputedInputs.GroupOf(work.Document, id), Origin = ComputedInputs.Origin(id) }));
			}
		}

		return uses;
	}

	/// <summary>The inputs that a computed one reads without a setting that shows them, see <see cref="ComputedInputs.ReadHidden"/>.</summary>
	public static List<Endpoint> HiddenReads(Workspace work, ComputedSourceDto source)
	{
		var model = new ControlsModel(work);
		return [..ComputedInputs.ReadHidden(work.Kinds, source).DistinctBy(input => model.Id(input)).Where(input => model.Id(input) is not null).Select(model.End)];
	}

	private Endpoint End(object input) => input is AxisSourceDto axis ? _Text.Source(axis) : _Text.Source((ButtonSourceDto)input);

	private IEnumerable<(string Setting, Endpoint End, ControlId Id)> Reads(ComputedSourceDto source)
	{
		foreach (var (setting, input) in ComputedInputs.Read(_Work.Kinds, source.Type, source.Package, source.Settings))
		{
			if (Id(input) is { } id)
			{
				yield return (setting, End(input), id);
			}
		}
	}

	private static ImmutableArray<string> Switched(LayerControlDto control) => control switch
	{
		HoldLayerDto hold => [hold.Layer],
		CycleLayersDto cycle => cycle.Layers.OrEmpty(),
		_ => [],
	};

	public static string ModeName(LayerDto layer) =>
		layer.Name ?? (ProfileIds.IsMain(layer.Id) ? "Main" : "Unnamed mode");

	private void CollectInputs()
	{
		foreach (var route in _Document.Routes.OrEmpty())
		{
			foreach (var id in Sources(route).Concat(Helpers(route).Select(static helper => helper.Id)))
			{
				var usage = Use(id);
				usage.InProfile = true;
				usage.IsOwn |= IsCurrent(route.Layer);
			}
		}

		var rows = ModeRoutes.For(_Work);
		foreach (var row in rows)
		{
			foreach (var id in Sources(row.Line.Route))
			{
				var usage = Use(id);
				usage.InMode = true;
				usage.Route ??= row.Line.Route;
				usage.Say(row.Block is null ? Does(row.Line) : "Blocked", row.Block is null ? Ends(row.Line) : null);
			}
		}

		// After all the routes that an input drives itself, so that those come first in the text and when opening.
		foreach (var row in rows.Where(static row => row.Block is null))
		{
			foreach (var (id, role) in Helpers(row.Line.Route))
			{
				var usage = Use(id);
				usage.InMode = true;
				usage.Route ??= row.Line.Route;
				usage.Say($"{Does(row.Line)} ({role})", Ends(row.Line));
			}
		}

		foreach (var control in _Document.LayerControls.OrEmpty())
		{
			foreach (var id in Read(control.Source).Select(Id).OfType<ControlId>().Distinct())
			{
				var usage = Use(id);
				usage.InProfile = usage.InMode = true;
				foreach (var layerId in Switched(control))
				{
					usage.IsOwn |= IsCurrent(layerId);
					if (_Work.Layers.FirstOrDefault(layer => ProfileIds.Comparer.Equals(layer.Id, layerId)) is { } layer)
					{
						usage.Say($"mode {ModeName(layer)}");
					}
				}

				if (control is PreviousLayerDto)
				{
					usage.Say("back to the mode before");
				}
			}
		}

		foreach (var id in _Document.PausedWhile is { } paused ? Read(paused).Select(Id).OfType<ControlId>().Distinct() : [])
		{
			var usage = Use(id);
			usage.InProfile = usage.InMode = true;
			usage.Say("pauses the profile");
		}

		foreach (var layer in _Work.Layers)
		{
			foreach (var id in InSteps(layer.OnActivated).Concat(InSteps(layer.OnDeactivated)))
			{
				var usage = Use(id);
				usage.InProfile = true;
				usage.InMode |= IsCurrent(layer.Id);
				usage.IsOwn |= IsCurrent(layer.Id);
				usage.Say($"step of {ModeName(layer)}");
			}
		}

		// The rules of a light belong to no mode, so they hold in each.
		foreach (var output in ValueOutputEdits.All(_Document))
		{
			foreach (var id in output.Rules.OrEmpty().SelectMany(ValueOutputEdits.SourcesOf).Select(Id).OfType<ControlId>().Distinct())
			{
				var usage = Use(id);
				usage.InProfile = usage.InMode = true;
				var end = PictureLights.EndOf(_Document, output, _Work.Kinds);
				usage.Say(end.Full, end);
			}
		}

		// Last, because an input is used where the computed one that reads it is.
		// Zones that aren't listed come after everything that can use them.
		foreach (var (id, source) in (_Document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty).OrderBy(static entry => entry.Value.IsListed == false))
		{
			var computed = _Usages.GetValueOrDefault(ComputedId(id));
			foreach (var read in Reads(source))
			{
				var usage = Use(read.Id);
				usage.InProfile = true;
				usage.InMode |= computed?.InMode == true;
				usage.IsOwn |= computed?.IsOwn == true;
				if (source.IsListed == false)
				{
					// It has no row of its own that could say it.
					foreach (var text in computed?.Texts ?? [])
					{
						usage.Say(text);
					}

					usage.Ends.AddRange(computed?.Ends ?? []);
					continue;
				}

				var name = States.ShortOf(_Document, new ComputedButtonSourceDto { Source = id }) ?? ComputedInputs.Name(_Document, source);
				usage.Say(States.Is(source) ? $"state {name}" : name, _Text.Source(new ComputedAxisSourceDto { Source = id }));
			}
		}
	}

	/// <summary>The inputs of what a mode or a rule waits for: those in its expression, or the only one.</summary>
	internal static IEnumerable<object> Read(ButtonSourceDto source) => source is ExpressionSourceDto or PressSourceDto ? Expressions.Inputs(source) : [source];

	/// <summary>The inputs that custom steps read.</summary>
	private IEnumerable<ControlId> InSteps(ImmutableArray<MacroActionDto>? steps) => steps.OrEmpty().OfType<CustomActionDto>()
		.SelectMany(step => ComputedInputs.Read(_Work.Kinds, step.Type, step.Package, step.Values))
		.Select(input => Id(input.Source)).OfType<ControlId>();

	private void CollectOutputs()
	{
		foreach (var route in _Document.Routes.OrEmpty())
		{
			foreach (var id in Targets(route))
			{
				var usage = Use(id);
				usage.InProfile = true;
				usage.IsOwn |= IsCurrent(route.Layer);
			}
		}

		foreach (var layer in _Work.Layers)
		{
			foreach (var id in Steps(layer.OnActivated).Concat(Steps(layer.OnDeactivated)))
			{
				var usage = Use(id);
				usage.InProfile = true;
				usage.IsOwn |= IsCurrent(layer.Id);
			}
		}

		// Macros last: a route made for the output comes before a macro that also presses it.
		foreach (var row in ModeRoutes.For(_Work).Where(static row => row.Block is null).OrderBy(static row => row.Line.Route is MacroRouteDto ? 1 : 0))
		{
			foreach (var id in Targets(row.Line.Route))
			{
				var usage = Use(id);
				usage.InMode = true;
				usage.Route ??= row.Line.Route;
				usage.Say(row.Line.Input.IsNamed ? row.Line.Input.Name : row.Line.Source, row.Line.Input);
			}
		}

		foreach (var layer in WithParents(_Work.Layer))
		{
			SayAll(Steps(layer.OnActivated), $"{ModeName(layer)} on entering");
			SayAll(Steps(layer.OnDeactivated), $"{ModeName(layer)} on leaving");
		}

		foreach (var output in ValueOutputEdits.All(_Document))
		{
			var usage = Use(Id(output));
			foreach (var rule in output.Rules.OrEmpty())
			{
				usage.InProfile = true;
				// One text for a rule: after a comma, what it waits for would read like the next rule.
				var axis = rule.Along is { } along ? _Text.Source(along) : null;
				if (axis is not null)
				{
					usage.Say(ValueOutputEdits.Condition(_Document, rule), axis);
					usage.InMode |= rule.When is null;
				}

				switch (rule.When)
				{
					case InputConditionDto input:
						usage.InMode = true;
						var end = _Text.Source(input.Source);
						if (axis is null)
						{
							usage.Say(ExpressionText.NameOf(_Document, input.Source), end);
						}
						else
						{
							usage.Ends.AddRange(end.Links);
						}

						break;
					case LayerConditionDto mode:
						usage.InMode |= WithParents(_Work.Layer).Any(layer => ProfileIds.Comparer.Equals(layer.Id, mode.Layer));
						usage.IsOwn |= IsCurrent(mode.Layer);
						if (axis is null)
						{
							usage.Say(ValueOutputEdits.Condition(_Document, mode));
						}

						break;
				}
			}
		}

		// Where nothing in this mode feeds an output, another mode that does it by itself is still not "No route".
		var unsaid = _Usages.Where(static entry => entry.Value.Texts.Count == 0).Select(static entry => entry.Key).ToHashSet();
		foreach (var layer in _Work.Layers)
		{
			foreach (var id in Steps(layer.OnActivated).Concat(Steps(layer.OnDeactivated)).Where(unsaid.Contains))
			{
				Use(id).Say(ModeName(layer));
			}
		}

		void SayAll(IEnumerable<ControlId> steps, string text)
		{
			foreach (var id in steps)
			{
				var usage = Use(id);
				usage.InMode = true;
				usage.Say(text);
			}
		}
	}

	private IEnumerable<LayerDto> WithParents(LayerDto layer)
	{
		var current = layer;
		for (var steps = 0; current is not null && steps < _Work.Layers.Length; steps++)
		{
			yield return current;
			var parent = current.Base ?? LayerDto.MainId;
			current = ProfileIds.IsMain(current.Id)
				? null
				: _Work.Layers.FirstOrDefault(other => ProfileIds.Comparer.Equals(other.Id, parent));
		}
	}

	private string Does(RouteLine line) => line.Route switch
	{
		ZonesRouteDto zones when !zones.SendsNothing() => string.Join(", ", zones.Bound.Select(zone => _Text.Target(zone.Target!).Name).Distinct()),
		MacroRouteDto { Name: null } => $"Macro ({line.Output.Name})",
		_ => line.Target,
	};

	/// <summary>The outputs that <see cref="Does"/> names.</summary>
	private Endpoint? Ends(RouteLine line) => line.Route switch
	{
		ZonesRouteDto zones when !zones.SendsNothing() => Endpoint.Join(zones.Bound.Select(zone => _Text.Target(zone.Target!)).DistinctBy(static end => end.Name), ", "),
		MacroRouteDto { Name: null } or ZonesRouteDto => null,
		_ => line.Output,
	};

	private ImmutableArray<ControlGroup> InputGroups(LiveControls? live, bool allDirections)
	{
		var groups = ImmutableArray.CreateBuilder<ControlGroup>();
		var hatCounts = HatCounts(_Work);

		// The devices of a shared device file are in the document too (SharedDevices). If that file can't be read, what they
		// have reported before, or still do, would only be ids without names.
		var devices = _Document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;
		var others = (_Document is { DeviceFile: not null, Devices: null } ? [] : live?.DeviceIds ?? []).Where(id => !devices.Keys.Contains(id, ProfileIds.Comparer))
			.Order(ProfileIds.Comparer).Select(static id => KeyValuePair.Create(id, new DeviceDto()));
		foreach (var (alias, device) in DevicesEdits.InOrder(devices).Concat(others))
		{
			var identity = device.Identities?.GetValueOrDefault(DevicesView.Find(_Work)?.Report.System ?? DeviceMatching.Windows) ?? device.Identities?.Values.FirstOrDefault();
			var group = DeviceGroup(alias);
			LiveControl[] reported = [..live?.In(group) ?? []];
			var axes = new SortedSet<Axis>(identity?.Axes.OrEmpty() ?? []);
			foreach (var name in device.Axes?.Keys ?? [])
			{
				if (ControlNames.TryParseAxis(name, out var axis))
				{
					axes.Add(axis);
				}
			}

			// The profile knows them from the groups too.
			DeviceInput[] grouped = [..(device.Groups?.Values ?? []).SelectMany(static known => GroupParts.InOrder(known)).SelectMany(static part => part.Part.Inputs)];
			axes.UnionWith(grouped.Select(static input => input.Axis).OfType<Axis>());
			axes.UnionWith(UsedAxes(group));
			axes.UnionWith(reported.Select(static control => control.Axis).OfType<Axis>());
			var lines = ImmutableArray.CreateBuilder<ControlLine>();
			foreach (var axis in axes)
			{
				lines.Add(Line(group, new DeviceAxisSourceDto { Device = alias, Axis = axis }));
			}

			foreach (var button in Buttons(group, identity?.ButtonCount, device.Buttons?.Keys)
				         .Union(reported.Select(static control => control.Button).OfType<int>()).Union(grouped.Select(static input => input.Button).OfType<int>()).Order())
			{
				lines.Add(Line(group, new DeviceButtonSourceDto { Device = alias, Button = button }));
			}

			// Four rows per hat. A diagonal has one once something uses it or it has a name of its own.
			foreach (var hat in HatRows.Hats(hatCounts.GetValueOrDefault(alias), device.Hats?.Keys, UsedNumbers(group, "Hat ").Union(grouped.Select(static input => input.Hat).OfType<int>()), reported.Select(static control => control.Hat).OfType<int>()))
			{
				var named = device.Hats?.GetValueOrDefault(hat.ToString(System.Globalization.CultureInfo.InvariantCulture));
				foreach (var direction in Enum.GetValues<HatDirection>())
				{
					var input = DeviceInput.OfHat(hat, direction);
					if (InputNames.Lead(device, input) != input)
					{
						// The line of the button stands for both.
						continue;
					}

					var line = Line(group, new HatSourceDto { Device = alias, Hat = hat, Direction = direction });
					if (HatRows.Has(direction, named, line.InProfile, allDirections || grouped.Contains(input)))
					{
						lines.Add(line);
					}
				}
			}

			groups.Add(new(group, device.Name ?? alias, DeviceWaits.Hint(_Work, alias, device) ?? identity?.ProductName ?? "Not assigned to a device", InGroups(alias, device, lines.ToImmutable()))
			{
				Device = devices.ContainsKey(alias) ? alias : null,
				IsUnreadable = DevicesView.Find(_Work)?.Report.Unreadable.Contains(alias) == true,
				Wait = DevicesView.Find(_Work)?.StateOf(alias) is { } state and (DeviceState.Missing or DeviceState.Unclear)
					? new(alias, device.Name ?? alias, state, false)
					: null,
			});
		}

		AxisSourceDto[] mouseAxes = [.. Enum.GetValues<MouseAxis>().Select(static axis => new MouseAxisSourceDto { Axis = axis })];
		var mouseButtons = Enum.GetValues<NamedMouseButton>().Select(static button => (int)button)
			.Union(UsedNumbers(MouseGroup, "Button "))
			.Select(static button => new MouseButtonSourceDto { Button = new(button) });
		groups.Add(new(MouseGroup, "Mouse", null, UsedFirst(
		[
			..mouseButtons.Select(button => Line(MouseGroup, button)),
			..mouseAxes.Select(axis => Line(MouseGroup, axis)),
		])));
		groups.Add(new(KeyboardGroup, "Keyboard", null, UsedFirst(Keys(static key => new KeySourceDto { Key = key }, source => _Text.Source(source)))));

		// Somebody without code for one has no use for an empty group.
		var computed = _Document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty;
		var ofCode = computed.Where(static entry => !States.Is(entry.Value) && !DirectSources.IsDirect(entry.Key)).ToList();
		if (ofCode.Count > 0 || PickerCustom.Schemas(_Work, CustomCategories.Source).Any())
		{
			groups.Add(new(ComputedInputs.Group, ComputedInputs.GroupName, "Inputs that code works out from other inputs", [..ofCode.Select(Computed)])
			{
				Direct = [..computed.Where(static entry => DirectSources.IsDirect(entry.Key)).Select(Computed)],
			});
		}

		// Always there, because the States tab shows it. The Inputs tab has no button for it.
		var states = States.All(_Document).Select(State).ToList();
		groups.Add(new(States.Group, States.GroupName, null, [..states.Where(static line => !line.IsUnlisted)])
		{
			Zones = [..states.Where(static line => line.IsUnlisted)],
			Guests = [..ofCode.Where(entry => ComputedInputs.IsButton(_Work.Kinds, entry.Value)).Select(entry => Computed(entry) with { Label = "Extension", About = TypeOf(entry.Value), IsState = true })],
		});
		return groups.ToImmutable();
	}

	/// <summary>
	/// Calls the inputs of groups by their parts and puts those of a group together, in the order of its parts, where the
	/// first of them stands.
	/// </summary>
	private static ImmutableArray<ControlLine> InGroups(string alias, DeviceDto device, ImmutableArray<ControlLine> lines)
	{
		if (device.Groups is not { Count: > 0 } groups)
		{
			return lines;
		}

		var parts = new Dictionary<string, List<ControlLine>>();
		var order = new List<object>();
		foreach (var line in lines)
		{
			if (DeviceInput.Of(line.Control) is not { } input || InputNames.GroupOf(device, input) is not { } grouped)
			{
				order.Add(line);
				continue;
			}

			if (!parts.TryGetValue(grouped.Id, out var together))
			{
				parts[grouped.Id] = together = [];
				order.Add(together);
			}

			together.Add(line with
			{
				Label = InputNames.Shown(device, input),
				Twin = grouped.Part is { Button: not null, Hat: { } hat, Direction: { } direction } ? new() { Device = alias, Hat = hat, Direction = direction } : null,

				Hardware = InputNames.Beside(device, input),
				Words = InputNames.SearchWords(device, input),
			});
		}

		foreach (var (id, together) in parts)
		{
			string[] places = [..GroupParts.InOrder(groups[id]).Select(static part => part.Kind.Key)];
			var sorted = together.OrderBy(line => Array.IndexOf(places, InputNames.GroupOf(device, DeviceInput.Of(line.Control)!.Value)!.Kind.Key)).ToList();
			together.Clear();
			together.AddRange(sorted);
		}

		return [..order.SelectMany(static entry => entry is ControlLine line ? [line] : (IEnumerable<ControlLine>)entry)];
	}

	/// <summary>Null if it is called like that anyway.</summary>
	private string? TypeOf(ComputedSourceDto source)
	{
		if (BuiltInSources.IsAxis(source))
		{
			return source.Name is { Length: > 0 } ? $"from {ValueAxes.ValueOf(_Document, source) ?? "a value"}" : null;
		}

		if (BuiltInSources.IsMoved(source))
		{
			return source.Name is { Length: > 0 } ? MovedAxes.By(_Document, source) : null;
		}

		var schema = ComputedInputs.Schema(_Work.Kinds, source);
		var name = schema is not null && CustomText.Name(schema) is var type && ComputedInputs.Name(_Document, source) != type ? type : null;
		if (name is not null && ComputedInputs.OfferedName(_Document, _Work.Kinds, source) is { } offered)
		{
			name = $"{offered}, {name}";
		}

		return ComputedInputs.DevicesOf(_Document, schema, source) is { } devices ? name is null ? devices : $"{devices}, {name}" : name;
	}

	private ControlLine State(StateEntry entry) => Line(States.Group, new ComputedButtonSourceDto { Source = entry.Id }) with
	{
		Words = ComputedInputs.Find(_Document, entry.Id) is { } source && ComputedInputs.OfferedName(_Document, _Work.Kinds, source) is { } offered ? [offered] : [],
		Label = entry.Label, IsState = true, IsZone = BuiltInSources.IsZone(entry.State), IsUnlisted = !States.IsListed(entry.State),
		About = entry.State.Name is { Length: > 0 } ? States.Describe(_Document, entry.State) : null,
		Way = entry.State.Name is { Length: > 0 } ? null : States.WayOf(_Document, entry.State),
	};

	private ControlLine Computed(KeyValuePair<string, ComputedSourceDto> entry)
	{
		var axis = new ComputedAxisSourceDto { Source = entry.Key };
		var line = ComputedInputs.Schema(_Work.Kinds, entry.Value)?.Output switch
		{
			CustomOutputs.Axis => Line(ComputedInputs.Group, axis) with { Label = "Axis" },
			CustomOutputs.Value => Line(ComputedInputs.Group, axis) with { Label = "Value", Number = ComputedInputs.NumberOf(_Work, axis) },
			CustomOutputs.Button => Line(ComputedInputs.Group, new ComputedButtonSourceDto { Source = entry.Key }) with { Label = "State" },
			// Nobody knows where it fits, so it can't be chosen for anything.
			_ => Line(ComputedId(entry.Key), _Text.Source(axis)) with { Label = "Unknown" },
		};
		return ComputedInputs.OfferedName(_Document, _Work.Kinds, entry.Value) is { } offered ? line with { Words = [..line.Words, offered] } : line;
	}

	private ImmutableArray<ControlGroup> OutputGroups(bool allDirections)
	{
		var groups = ImmutableArray.CreateBuilder<ControlGroup>();
		foreach (var (id, output) in _Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty)
		{
			var group = DeviceGroup(id);
			var axes = new SortedSet<Axis>(output.Axes.OrEmpty());
			foreach (var name in output.AxisNames?.Keys ?? [])
			{
				if (ControlNames.TryParseAxis(name, out var axis))
				{
					axes.Add(axis);
				}
			}

			axes.UnionWith(UsedAxes(group));
			groups.Add(new(group, output.ShownName, null,
			[
				..axes.Select(axis => new AxisTargetDto { Output = id, Axis = axis })
					.Select(target => Line(new(group, Label(target.Axis)), _Text.Target(target)) with { Control = target }),
				..Buttons(group, output.ButtonCount, output.ButtonNames?.Keys)
					.Select(button => LineOf(new OutputButtonTargetDto { Output = id, Button = button })),
				..HatRows.Hats(output.HatCount ?? 0, output.HatNames?.Keys, UsedNumbers(group, "Hat "), [])
					.SelectMany(hat => Enum.GetValues<HatDirection>().Select(direction => new OutputHatTargetDto { Output = id, Hat = hat, Direction = direction }))
					.Where(target => HatRows.Has(target.Direction, output.HatNames?.GetValueOrDefault(target.Hat.ToString(System.Globalization.CultureInfo.InvariantCulture)),
						_Usages.ContainsKey(Id(target)!.Value), allDirections))
					.Select(LineOf),
			]));
		}

		groups.Add(new(MouseGroup, "Mouse", null, UsedFirst(
		[
			..Enum.GetValues<MouseDirection>().Select(direction => Line(Id(direction), Moves(direction)) with { Control = direction }),
			..Enum.GetValues<ScrollAxis>().Select(axis => Line(Id(axis), Scrolls(axis)) with { Control = axis }),
			..Enum.GetValues<ScrollDirection>().Select(direction => LineOf(new ScrollTargetDto { Direction = direction })),
			..Enum.GetValues<OutputMouseButton>().Select(button => LineOf(new MouseButtonTargetDto { Button = button })),
		])));
		groups.Add(new(KeyboardGroup, "Keyboard", null, UsedFirst(Keys(static key => new KeyTargetDto { Key = key }, target => _Text.Target(target)))));

		// One with other settings is another output, so each used one has a line, and one more for a new one of its type.
		CustomButtonTargetDto[] used = [..CustomOutputUses.Of(_Document, _Work.Kinds).DistinctBy(CustomNames.KeyOf)];
		CustomButtonTargetDto[] unused = [..PickerCustom.Schemas(_Work, CustomCategories.Output).Select(PickerCustom.NewOutput).ExceptBy(used.Select(CustomNames.KeyOf), CustomNames.KeyOf)];
		var valued = ValueOutputEdits.All(_Document);
		if (used.Length + unused.Length + valued.Length > 0 || PickerCustom.Schemas(_Work, CustomCategories.ValueOutput).Any())
		{
			groups.Add(new(ExtensionsGroup, ExtensionsName, null,
			[
				..valued.Select(Valued).OrderBy(static line => line.End.Name, StringComparer.CurrentCultureIgnoreCase),
				..used.Select(target => LineOf(target) with { Label = CustomNames.OfType(target), ListName = CustomNames.Which(_Document, target) is { Length: > 0 } which ? which : "Without settings" }).OrderBy(static line => line.End.Name, StringComparer.CurrentCultureIgnoreCase),
				..unused.Select(target => LineOf(target) with { Label = CustomNames.OfType(target), ListName = "New, with its own settings", IsNewOfType = true }),
			]));
		}

		return groups.ToImmutable();

		ControlLine LineOf(ButtonTargetDto target) => Line(Id(target)!.Value, _Text.Target(target)) with { Control = target };

		ControlLine Valued(ValueOutputDto output)
		{
			var which = CustomNames.Which(_Document, output);
			return Line(Id(output), ValueOutputEdits.End(_Document, output)) with
			{
				Label = CustomNames.OfType(output), Control = output,
				ListName = output.Name is { Length: > 0 } name ? name : which.Length > 0 ? which : CustomNames.IsLacking(output) ? "Not set up yet" : "Usual settings",
				About = output.Name is { Length: > 0 } && which.Length > 0 ? which : null,
			};
		}
	}

	private IEnumerable<ControlLine> Keys<T>(Func<Key, T> create, Func<T, Endpoint> describe) =>
		Enum.GetValues<NamedKey>().Select(static key => (Key)key)
			.Union(_UsedKeys)
			.Select(key => (Key: key, Control: create(key)))
			.Select(entry => Line(new(KeyboardGroup, Label(entry.Key)), describe(entry.Control)) with { Control = entry.Control });

	// The mouse and the keyboard have far more controls than a profile uses, so the used ones are at the top.
	private static ImmutableArray<ControlLine> UsedFirst(IEnumerable<ControlLine> lines) =>
		[.. lines.OrderBy(static line => line.InProfile ? 0 : 1)];

	private ControlLine Line(string group, AxisSourceDto source) => Line(Id(source) ?? new(group, string.Empty), _Text.Source(source)) with { Control = source };
	private ControlLine Line(string group, ButtonSourceDto source) => Line(Id(source) ?? new(group, string.Empty), _Text.Source(source)) with { Control = source };

	/// <summary>What the profile calls the device of a group. Null for every other group.</summary>
	private static string? DeviceOf(ProfileDocument document, string group) =>
		document.Devices?.FirstOrDefault(device => DeviceGroup(device.Key) == group) is { Key: { } alias, Value: { } found } ? found.Name ?? alias : null;

	/// <summary>A light of the same device is called without it.</summary>
	private Usage OnDevice(Usage usage, string group)
	{
		if (!usage.Ends.Exists(static end => end is { Control: ValueOutputDto, Group.Length: > 0 }) || DeviceOf(_Document, group) is not { } device)
		{
			return usage;
		}

		foreach (var (index, end) in usage.Ends.Index().ToList())
		{
			if (end.Control is ValueOutputDto && end.Group == device)
			{
				if (usage.Texts.IndexOf(end.Full) is >= 0 and var at)
				{
					usage.Texts[at] = end.Name;
				}

				usage.Ends[index] = end with { Group = string.Empty };
			}
		}

		return usage;
	}

	private ControlLine Line(ControlId id, Endpoint end) => _Usages.TryGetValue(id, out var found) && OnDevice(found, id.Group) is var usage
		? new()
		{
			Origin = id.Origin,
			End = end,
			Use = string.Join(", ", usage.Texts),
			Uses = [..usage.Texts],
			UseEnd = usage.Ends.Count == 0 ? null : Endpoint.Join(usage.Ends, ", "),
			Route = usage.Route,
			InProfile = usage.InProfile,
			InMode = usage.InMode,
			IsOwn = usage.IsOwn,
		}
		: new() { Origin = id.Origin, End = end };

	private Usage Use(ControlId id)
	{
		if (!_Usages.TryGetValue(id, out var usage))
		{
			_Usages[id] = usage = new();
		}

		return usage;
	}

	private bool IsCurrent(string layerId) => ProfileIds.Comparer.Equals(layerId, _Work.Layer.Id);

	/// <summary>The inputs a route sends to its output.</summary>
	private IEnumerable<ControlId> Sources(RouteDto route)
	{
		ControlId?[] ids = route switch
		{
			ButtonRouteDto button => [Id(button.Source)],
			AxisRouteDto axis => [Id(axis.Source)],
			ZonesRouteDto zones => [Id(zones.Source)],
			AxisToMouseRouteDto mouse => [Id(mouse.Source)],
			AxisToScrollRouteDto scroll => [Id(scroll.Source)],
			MacroRouteDto macro => [Id(macro.Source)],
			MergedAxisRouteDto merged => [Id(merged.First.Source), Id(merged.Second.Source)],
			FineAxisRouteDto fine => [Id(fine.Source)],
			AbsoluteRelativeRouteDto relative => [Id(relative.Source)],
			SplitAxisRouteDto split => [Id(split.Source)],
			StepsRouteDto steps => [Id(steps.Source)],
			_ => [],
		};
		return ids.OfType<ControlId>();
	}

	/// <summary>The inputs that only change how a route works, such as the lever of a blended curve.</summary>
	private IEnumerable<(ControlId Id, string Role)> Helpers(RouteDto route)
	{
		var found = new List<(ControlId, string)>();
		switch (route)
		{
			case AxisRouteDto axis:
				AddSource(axis.Source);
				AddModifier(axis.Modifier, "curve", 0);
				break;
			case ZonesRouteDto zones:
				AddSource(zones.Source);
				break;
			case AxisToMouseRouteDto mouse:
				AddSource(mouse.Source);
				AddModifier(mouse.Modifier, "curve", 0);
				break;
			case AxisToScrollRouteDto scroll:
				AddSource(scroll.Source);
				AddModifier(scroll.Modifier, "curve", 0);
				break;
			case MergedAxisRouteDto merged:
				foreach (var input in (MergedInputDto[])[merged.First, merged.Second])
				{
					AddSource(input.Source);
					AddModifier(input.Modifier, "curve", 0);
				}

				break;
			case FineAxisRouteDto fine:
				AddSource(fine.Source);
				AddModifier(fine.Modifier, "curve", 0);
				foreach (var modifier in fine.SwitchAxes.OrEmpty())
				{
					AddModifier(modifier, "coarse or fine", 0);
				}

				break;
			case AbsoluteRelativeRouteDto relative:
				AddSource(relative.Source);
				break;
			case SplitAxisRouteDto split:
				AddSource(split.Source);
				AddModifier(split.Lower.Modifier, "curve", 0);
				AddModifier(split.Upper.Modifier, "curve", 0);
				break;
			case StepsRouteDto steps:
				AddSource(steps.Source);
				break;
			case MacroRouteDto macro:
				found.AddRange(InSteps(macro.OnPress).Concat(InSteps(macro.OnRelease)).Select(static id => (id, "step")));
				break;
		}

		return found;

		void Add(ControlId? id, string role)
		{
			if (id is { } known)
			{
				found.Add((known, role));
			}
		}

		void AddSource(AxisSourceDto source)
		{
			if (source is MouseAxisSourceDto { Recenter: { } recenter })
			{
				Add(Id(recenter), "recenter");
			}
		}

		// Shared curves may refer to each other in a circle until the user fixes it, so the depth is limited.
		void AddModifier(ModifierDto? modifier, string role, int depth)
		{
			if (depth > 16)
			{
				return;
			}

			switch (modifier)
			{
				case CurveReferenceDto reference:
					AddModifier(_Document.Curves?.GetValueOrDefault(reference.Curve), role, depth + 1);
					break;
				case BlendedCurveDto blended:
					AddModifier(blended.Normal, role, depth + 1);
					AddModifier(blended.Precision, role, depth + 1);
					foreach (var factor in blended.Factors.OrEmpty())
					{
						AddModifier(factor, "blend", depth + 1);
					}

					AddModifier(blended.FactorCurve, role, depth + 1);
					break;
				case WhenPressedDto pressed:
					foreach (var button in pressed.Buttons.OrEmpty())
					{
						Add(Id(button), "switch");
					}

					AddModifier(pressed.Pressed, role, depth + 1);
					AddModifier(pressed.NotPressed, role, depth + 1);
					break;
				case AxisValueDto value:
					Add(Id(value.Source), role);
					AddSource(value.Source);
					AddModifier(value.Modifier, role, depth + 1);
					break;
				case RoundDeadzoneDto deadzone:
					Add(Id(deadzone.Other), "deadzone");
					break;
				case TrimDto trim:
					foreach (var button in new[] { trim.Hold, trim.More, trim.Less, trim.Reset }.OfType<ButtonSourceDto>())
					{
						Add(Id(button), "trim");
					}

					break;
				case ModifierChainDto chain:
					foreach (var step in chain.Steps.OrEmpty())
					{
						AddModifier(step, role, depth + 1);
					}

					break;
				case CustomModifierDto custom:
					foreach (var (_, input) in ComputedInputs.Read(_Work.Kinds, custom.Type, custom.Package, custom.Values))
					{
						Add(Id(input), role);
					}

					break;
			}
		}
	}

	/// <summary>The outputs of one kind of all routes, those of the route that was added last first.</summary>
	internal static IEnumerable<object> OutputsFromLast(Workspace work, FreeKind kind) =>
		work.Document.Routes.OrEmpty().Reverse().SelectMany(route => (IEnumerable<object?>)(route switch
		{
			ButtonRouteDto button => [button.Target],
			AxisRouteDto axis => [axis.Target],
			ZonesRouteDto zones => zones.Zones.OrEmpty().Reverse().Select(static zone => zone.Target),
			MacroRouteDto macro => macro.OnPress.OrEmpty().Concat(macro.OnRelease.OrEmpty()).Reverse().Select(static action => (object?)(action switch
			{
				PressDto press => new OutputButtonTargetDto { Output = press.Output, Button = press.Button },
				PressHatDto press => new OutputHatTargetDto { Output = press.Output, Hat = press.Hat, Direction = press.Direction },
				_ => null,
			})),
			MergedAxisRouteDto merged => [merged.Target],
			FineAxisRouteDto fine => [fine.Fine, fine.Coarse],
			AbsoluteRelativeRouteDto relative => [relative.Decrease, relative.Increase],
			SplitAxisRouteDto split => [split.Upper.Target, split.Lower.Target],
			StepsRouteDto steps => [steps.Less, steps.More],
			_ => [],
		})).OfType<object>().Where(target => PickerFree.KindOf(target) == kind);

	private IEnumerable<ControlId> Targets(RouteDto route)
	{
		IEnumerable<ControlId?> ids = route switch
		{
			ButtonRouteDto { Target: MouseMoveTargetDto move } => Moved(move),
			ButtonRouteDto button => [Id(button.Target)],
			AxisRouteDto axis => [Id(axis.Target)],
			ZonesRouteDto zones => zones.Bound.SelectMany(zone => zone.Target is MouseMoveTargetDto move ? Moved(move) : [Id(zone.Target!)]),
			AxisToMouseRouteDto mouse => [Id(mouse.Direction)],
			AxisToScrollRouteDto scroll => [Id(scroll.Axis)],
			MacroRouteDto macro => Steps(macro.OnPress).Concat(Steps(macro.OnRelease)).Select(static id => (ControlId?)id),
			MergedAxisRouteDto merged => [Id(merged.Target)],
			FineAxisRouteDto fine => [Id(fine.Coarse), Id(fine.Fine)],
			AbsoluteRelativeRouteDto relative => [Id(relative.Increase), Id(relative.Decrease)],
			SplitAxisRouteDto split => RouteSources.AxisOutputs(split).Select(target => (ControlId?)Id(target)),
			StepsRouteDto steps => StepsFields.Targets(steps).Select(target => Id(target)),
			_ => [],
		};
		return ids.OfType<ControlId>().Distinct();

		// Straight up, there is nothing to the side.
		IEnumerable<ControlId?> Moved(MouseMoveTargetDto move) =>
		[
			move.Direction % 180.0 != 0.0 ? Id(MouseDirection.X) : null,
			(move.Direction + 90.0) % 180.0 != 0.0 ? Id(MouseDirection.Y) : null,
		];
	}

	private IEnumerable<ControlId> Steps(ImmutableArray<MacroActionDto>? actions) =>
		actions.OrEmpty().SelectMany(Outputs).Distinct();

	private IEnumerable<ControlId> Outputs(MacroActionDto action)
	{
		IEnumerable<ControlId?> ids = action switch
		{
			PressDto press => [Id(new OutputButtonTargetDto { Output = press.Output, Button = press.Button })],
			ReleaseDto release => [Id(new OutputButtonTargetDto { Output = release.Output, Button = release.Button })],
			PressHatDto press => [Id(new OutputHatTargetDto { Output = press.Output, Hat = press.Hat, Direction = press.Direction })],
			ReleaseHatDto release => [Id(new OutputHatTargetDto { Output = release.Output, Hat = release.Hat, Direction = release.Direction })],
			PressKeyDto key => [Id(new KeyTargetDto { Key = key.Key })],
			ReleaseKeyDto key => [Id(new KeyTargetDto { Key = key.Key })],
			PressMouseButtonDto mouse => [Id(new MouseButtonTargetDto { Button = mouse.Button })],
			ReleaseMouseButtonDto mouse => [Id(new MouseButtonTargetDto { Button = mouse.Button })],
			PressCustomDto press => [Id(press.Target)],
			ReleaseCustomDto release => [Id(release.Target)],
			ScrollDto scroll => [Id(new ScrollTargetDto { Direction = scroll.Direction })],
			MoveMouseDto move =>
			[
				move.Dx != 0 ? Id(MouseDirection.X) : null,
				move.Dy != 0 ? Id(MouseDirection.Y) : null,
			],
			MoveMouseToDto => [Id(MouseDirection.X), Id(MouseDirection.Y)],
			MoveAxisDto move => [Id(new AxisTargetDto { Output = move.Output, Axis = move.Axis })],
			_ => [],
		};
		return ids.OfType<ControlId>();
	}

	private ControlId? Id(AxisSourceDto source) => source switch
	{
		DeviceAxisSourceDto axis => new(DeviceGroup(axis.Device), Label(axis.Axis)),
		MouseAxisSourceDto mouse => new(MouseGroup, MouseAxisLabel(mouse.Axis)),
		ComputedAxisSourceDto computed => ComputedId(computed.Source),
		_ => null,
	};

	internal static string MouseAxisLabel(MouseAxis axis) => axis == MouseAxis.Wheel ? "Scroll" : $"Move {axis}";

	private ControlId ComputedId(string id) => new(ComputedInputs.GroupOf(_Document, id), ComputedInputs.Origin(id));

	private ControlId? Id(object source) => source is AxisSourceDto axis ? Id(axis) : Id((ButtonSourceDto)source);

	private ControlId? Id(ButtonSourceDto source) => source switch
	{
		ComputedButtonSourceDto computed => ComputedId(computed.Source),
		PressSourceDto press => Id(press.Source),
		DeviceButtonSourceDto button => new(DeviceGroup(button.Device), ButtonLabel(button.Button)),
		HatSourceDto hat => new(DeviceGroup(hat.Device), InputNames.Word(InputNames.Lead(DeviceOf(hat.Device), DeviceInput.OfHat(hat.Hat, hat.Direction)))),
		KeySourceDto key => Id(key.Key),
		MouseButtonSourceDto mouse => new(MouseGroup, MouseButtonLabel(mouse.Button.Index)),
		_ => null,
	};

	private DeviceDto? DeviceOf(string alias) =>
		_Document.Devices is not { } devices ? null
		: devices.GetValueOrDefault(alias) ?? devices.FirstOrDefault(device => ProfileIds.Comparer.Equals(device.Key, alias)).Value;

	private static ControlId Id(AxisTargetDto target) => new(DeviceGroup(target.Output), Label(target.Axis));

	private ControlId? Id(ButtonTargetDto target) => target switch
	{
		OutputButtonTargetDto button => new(DeviceGroup(button.Output), $"Button {button.Button}"),
		OutputHatTargetDto hat => new(DeviceGroup(hat.Output), RouteText.HatName(hat.Hat, hat.Direction)),
		KeyTargetDto key => Id(key.Key),
		MouseButtonTargetDto mouse => new(MouseGroup, MouseButtonLabel((int)mouse.Button)),
		ScrollTargetDto scroll => new(MouseGroup, $"Wheel {scroll.Direction.ToString().ToLowerInvariant()}"),
		CustomButtonTargetDto custom => new(ExtensionsGroup, CustomNames.KeyOf(custom)),
		_ => null,
	};

	private static ControlId Id(ValueOutputDto output) => new(ExtensionsGroup, ValueOutputEdits.Origin(output.Id));
	private static ControlId Id(MouseDirection direction) => new(MouseGroup, $"Move {direction}");
	private static ControlId Id(ScrollAxis axis) => new(MouseGroup, axis == ScrollAxis.Vertical ? "Scroll" : "Scroll side");

	private ControlId Id(Key key)
	{
		_UsedKeys.Add(key);
		return new(KeyboardGroup, Label(key));
	}

	// The same words as RouteText has for the outputs of these routes.
	private static Endpoint Moves(MouseDirection direction) => new($"Mouse {direction}", "Mouse", $"Mouse, {direction}", IsNamed: true);
	private static Endpoint Scrolls(ScrollAxis axis) => new($"Scroll {axis}", "Mouse", $"Mouse wheel, {axis}", IsNamed: true);

	internal static string DeviceGroup(string id) => $"device/{ProfileIds.Normalize(id)}";

	internal static string ButtonLabel(int button) => $"Button {button}";

	internal static string Label(Axis axis) => axis switch
	{
		Axis.Slider1 => "Slider 1",
		Axis.Slider2 => "Slider 2",
		_ => axis.ToString(),
	};

	internal static string Label(Key key) => RouteText.Label(key);

	internal static string MouseButtonLabel(int button) => button switch
	{
		1 => "Left",
		2 => "Right",
		3 => "Middle",
		4 => "Back",
		5 => "Forward",
		_ => $"Button {button}",
	};

	private IEnumerable<Axis> UsedAxes(string group) =>
		Enum.GetValues<Axis>().Where(axis => _Usages.ContainsKey(new(group, Label(axis))));

	private IEnumerable<int> Buttons(string group, int? count, IEnumerable<string>? named) =>
		Enumerable.Range(1, Math.Max(0, count ?? 0)).Union(Numbers(named)).Union(UsedNumbers(group, "Button ")).Order();

	private static IEnumerable<int> Numbers(IEnumerable<string>? keys)
	{
		foreach (var key in keys ?? [])
		{
			if (int.TryParse(key, out var number))
			{
				yield return number;
			}
		}
	}

	// "Button 5" and "Hat 1 up" with their prefix give 5 and 1.
	private IEnumerable<int> UsedNumbers(string group, string prefix) => Numbers(_Usages.Keys
		.Where(id => id.Group == group && id.Origin.StartsWith(prefix, StringComparison.Ordinal))
		.Select(id => id.Origin[prefix.Length..].Split(' ')[0]));
}
