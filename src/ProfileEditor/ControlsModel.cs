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

	public required Endpoint End { get; init; }

	/// <summary>What a route has as its source or target for this control, for the pickers.</summary>
	public object? Control { get; init; }

	/// <summary>What an input does, or what feeds an output. Empty if there is nothing in this mode.</summary>
	public string Use { get; init; } = string.Empty;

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
public sealed record ControlGroup(string Id, string Name, string? Hint, ImmutableArray<ControlLine> Lines);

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
		set => Set(ref field, value);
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

	//TODO: the system the app runs on, once the host tells the page.
	private const string ThisSystem = "windows";

	private readonly record struct ControlId(string Group, string Origin);

	private sealed class Usage
	{
		public List<string> Texts { get; } = [];
		public RouteDto? Route { get; set; }
		public bool InProfile { get; set; }
		public bool InMode { get; set; }
		public bool IsOwn { get; set; }

		public void Say(string text)
		{
			if (text.Length > 0 && !Texts.Contains(text))
			{
				Texts.Add(text);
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

	/// <param name="live">Adds what the devices report and the profile doesn't know.</param>
	public static ImmutableArray<ControlGroup> Inputs(Workspace work, LiveControls? live = null)
	{
		var model = new ControlsModel(work);
		model.CollectInputs();
		return model.InputGroups(live);
	}

	public static ImmutableArray<ControlGroup> Outputs(Workspace work)
	{
		var model = new ControlsModel(work);
		model.CollectOutputs();
		return model.OutputGroups();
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

	/// <summary>Every route that reads an axis, in all modes, and what it does with it.</summary>
	public static List<(RouteDto Route, string Text)> Uses(Workspace work, AxisSourceDto axis)
	{
		var model = new ControlsModel(work);
		var uses = new List<(RouteDto, string)>();
		foreach (var layer in work.Layers)
		{
			foreach (var route in work.Document.Routes.OrEmpty().Where(route => ProfileIds.Comparer.Equals(route.Layer, layer.Id)))
			{
				var does = $"{ModeName(layer)}: {model.Does(model._Text.Line(route))}";
				if (model.Sources(route).Any(id => id == Id(axis)))
				{
					uses.Add((route, does));
				}

				uses.AddRange(model.Helpers(route).Where(helper => helper.Id == Id(axis)).Select(helper => (route, $"{does} ({helper.Role})")));
			}
		}

		return uses;
	}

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
				usage.Say(row.Block is null ? Does(row.Line) : "Blocked");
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
				usage.Say($"{Does(row.Line)} ({role})");
			}
		}

		foreach (var control in _Document.LayerControls.OrEmpty())
		{
			if (Id(control.Source) is not { } id)
			{
				continue;
			}

			var usage = Use(id);
			usage.InProfile = usage.InMode = true;
			ImmutableArray<string> switched = control switch
			{
				HoldLayerDto hold => [hold.Layer],
				CycleLayersDto cycle => cycle.Layers.OrEmpty(),
				_ => [],
			};
			foreach (var layerId in switched)
			{
				usage.IsOwn |= IsCurrent(layerId);
				if (_Work.Layers.FirstOrDefault(layer => ProfileIds.Comparer.Equals(layer.Id, layerId)) is { } layer)
				{
					usage.Say($"mode {ModeName(layer)}");
				}
			}
		}
	}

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
				usage.Say(row.Line.Input.IsNamed ? row.Line.Input.Name : row.Line.Source);
			}
		}

		foreach (var layer in WithParents(_Work.Layer))
		{
			SayAll(Steps(layer.OnActivated), $"{ModeName(layer)} on entering");
			SayAll(Steps(layer.OnDeactivated), $"{ModeName(layer)} on leaving");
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
		ZonesRouteDto zones => string.Join(", ", zones.Zones.OrEmpty().Select(zone => _Text.Target(zone.Target).Name).Distinct()),
		MacroRouteDto => $"Macro ({line.Output.Name})",
		_ => line.Target,
	};

	private ImmutableArray<ControlGroup> InputGroups(LiveControls? live)
	{
		var groups = ImmutableArray.CreateBuilder<ControlGroup>();

		//TODO: devices of a shared device file. The page has to get that file from the host first.
		// Until then its devices are here only while they report something, without names.
		var devices = _Document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;
		var others = (live?.DeviceIds ?? []).Where(id => !devices.Keys.Contains(id, ProfileIds.Comparer))
			.Order(ProfileIds.Comparer).Select(static id => KeyValuePair.Create(id, new DeviceDto()));
		foreach (var (alias, device) in devices.Concat(others))
		{
			var identity = device.Identities?.GetValueOrDefault(ThisSystem) ?? device.Identities?.Values.FirstOrDefault();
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

			axes.UnionWith(UsedAxes(group));
			axes.UnionWith(reported.Select(static control => control.Axis).OfType<Axis>());
			var lines = ImmutableArray.CreateBuilder<ControlLine>();
			foreach (var axis in axes)
			{
				lines.Add(Line(group, new DeviceAxisSourceDto { Device = alias, Axis = axis }));
			}

			foreach (var button in Buttons(group, identity?.ButtonCount, device.Buttons?.Keys)
				         .Union(reported.Select(static control => control.Button).OfType<int>()).Order())
			{
				lines.Add(Line(group, new DeviceButtonSourceDto { Device = alias, Button = button }));
			}

			// Neither system says how many hats a device has, so only the ones the profile knows are here.
			foreach (var hat in Numbers(device.Hats?.Keys).Union(UsedNumbers(group, "Hat ")).Order())
			{
				foreach (var direction in Enum.GetValues<HatDirection>())
				{
					lines.Add(Line(group, new HatSourceDto { Device = alias, Hat = hat, Direction = direction }));
				}
			}

			//TODO: color and "not found" in the hint, once the host tells which devices are connected.
			groups.Add(new(group, device.Name ?? alias, identity?.ProductName ?? "Not assigned to a device", lines.ToImmutable()));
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

		//TODO: a place for "while a program runs" as an input. It belongs to no device, and the prototype has none for it.
		return groups.ToImmutable();
	}

	private ImmutableArray<ControlGroup> OutputGroups()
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
			groups.Add(new(group, output.Name ?? id, null,
			[
				..axes.Select(axis => new AxisTargetDto { Output = id, Axis = axis })
					.Select(target => Line(new(group, Label(target.Axis)), _Text.Target(target)) with { Control = target }),
				..Buttons(group, output.ButtonCount, output.ButtonNames?.Keys)
					.Select(button => LineOf(new OutputButtonTargetDto { Output = id, Button = button })),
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
		return groups.ToImmutable();

		ControlLine LineOf(ButtonTargetDto target) => Line(Id(target)!.Value, _Text.Target(target)) with { Control = target };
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

	private ControlLine Line(ControlId id, Endpoint end) => _Usages.TryGetValue(id, out var usage)
		? new()
		{
			Origin = id.Origin,
			End = end,
			Use = string.Join(", ", usage.Texts),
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
			}

			//TODO: inputs in the values of a custom modifier, once the page knows what each value means.
		}
	}

	private IEnumerable<ControlId> Targets(RouteDto route)
	{
		IEnumerable<ControlId?> ids = route switch
		{
			ButtonRouteDto button => [Id(button.Target)],
			AxisRouteDto axis => [Id(axis.Target)],
			ZonesRouteDto zones => zones.Zones.OrEmpty().Select(zone => Id(zone.Target)),
			AxisToMouseRouteDto mouse => [Id(mouse.Direction)],
			AxisToScrollRouteDto scroll => [Id(scroll.Axis)],
			MacroRouteDto macro => Steps(macro.OnPress).Concat(Steps(macro.OnRelease)).Select(static id => (ControlId?)id),
			MergedAxisRouteDto merged => [Id(merged.Target)],
			FineAxisRouteDto fine => [Id(fine.Coarse), Id(fine.Fine)],
			AbsoluteRelativeRouteDto relative => [Id(relative.Increase), Id(relative.Decrease)],
			_ => [],
		};
		return ids.OfType<ControlId>().Distinct();
	}

	private IEnumerable<ControlId> Steps(ImmutableArray<MacroActionDto>? actions) =>
		actions.OrEmpty().SelectMany(Outputs).Distinct();

	private IEnumerable<ControlId> Outputs(MacroActionDto action)
	{
		IEnumerable<ControlId?> ids = action switch
		{
			PressDto press => [Id(new OutputButtonTargetDto { Output = press.Output, Button = press.Button })],
			ReleaseDto release => [Id(new OutputButtonTargetDto { Output = release.Output, Button = release.Button })],
			PressKeyDto key => [Id(new KeyTargetDto { Key = key.Key })],
			ReleaseKeyDto key => [Id(new KeyTargetDto { Key = key.Key })],
			PressMouseButtonDto mouse => [Id(new MouseButtonTargetDto { Button = mouse.Button })],
			ReleaseMouseButtonDto mouse => [Id(new MouseButtonTargetDto { Button = mouse.Button })],
			ScrollDto scroll => [Id(new ScrollTargetDto { Direction = scroll.Direction })],
			MoveMouseDto move =>
			[
				move.Dx != 0 ? Id(MouseDirection.X) : null,
				move.Dy != 0 ? Id(MouseDirection.Y) : null,
			],
			MoveMouseToDto => [Id(MouseDirection.X), Id(MouseDirection.Y)],
			_ => [],
		};
		return ids.OfType<ControlId>();
	}

	private static ControlId? Id(AxisSourceDto source) => source switch
	{
		DeviceAxisSourceDto axis => new(DeviceGroup(axis.Device), Label(axis.Axis)),
		MouseAxisSourceDto mouse => new(MouseGroup, mouse.Axis == MouseAxis.Wheel ? "Scroll" : $"Move {mouse.Axis}"),
		_ => null,
	};

	private ControlId? Id(ButtonSourceDto source) => source switch
	{
		DeviceButtonSourceDto button => new(DeviceGroup(button.Device), ButtonLabel(button.Button)),
		HatSourceDto hat => new(DeviceGroup(hat.Device), $"Hat {hat.Hat} {Label(hat.Direction)}"),
		KeySourceDto key => Id(key.Key),
		MouseButtonSourceDto mouse => new(MouseGroup, MouseButtonLabel(mouse.Button.Index)),
		_ => null,
	};

	private static ControlId Id(AxisTargetDto target) => new(DeviceGroup(target.Output), Label(target.Axis));

	private ControlId? Id(ButtonTargetDto target) => target switch
	{
		OutputButtonTargetDto button => new(DeviceGroup(button.Output), $"Button {button.Button}"),
		KeyTargetDto key => Id(key.Key),
		MouseButtonTargetDto mouse => new(MouseGroup, MouseButtonLabel((int)mouse.Button)),
		ScrollTargetDto scroll => new(MouseGroup, $"Wheel {scroll.Direction.ToString().ToLowerInvariant()}"),
		_ => null,
	};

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

	private static string Label(HatDirection direction) => direction switch
	{
		HatDirection.UpRight => "up right",
		HatDirection.DownRight => "down right",
		HatDirection.DownLeft => "down left",
		HatDirection.UpLeft => "up left",
		_ => direction.ToString().ToLowerInvariant(),
	};

	// The digits are called D0 to D9 in code only.
	internal static string Label(Key key) =>
		key.ToString() is ['D', >= '0' and <= '9' and var digit] ? $"Key {digit}" : $"Key {key}";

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
