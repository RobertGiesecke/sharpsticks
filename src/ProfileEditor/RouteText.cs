using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One end of a route: what the user calls it and where it physically is.</summary>
/// <param name="Name">The user's name, or the control's own if it has none.</param>
/// <param name="Group">The device, output or kind it belongs to, such as "Right stick".</param>
/// <param name="Origin">The physical control, such as "Right stick, Z".</param>
/// <param name="Rename">Gives the control another name everywhere. Null if it can't have one.</param>
public sealed record Endpoint(
	string Name,
	string Group,
	string Origin,
	bool IsNamed = false,
	Func<ProfileDocument, string?, ProfileDocument>? Rename = null)
{
	/// <summary>The name, with the device if the user has given none: "X" alone could be of any of them.</summary>
	public string Full => Group.Length > 0 && !IsNamed ? $"{Group} · {Name}" : Name;

	/// <summary>How much of <see cref="Origin"/> is the device before the control: "Right stick, " in "Right stick, Z". 0 if there is none.</summary>
	public int DeviceLength => Group.Length > 0 && Origin.Length > Group.Length + 2 && Origin.StartsWith(Group, StringComparison.Ordinal) && Origin.AsSpan(Group.Length).StartsWith(", ") ? Group.Length + 2 : 0;

	/// <summary>
	/// What says where it is beside its <see cref="Name"/>: <see cref="Origin"/> for a name of the user's, and only the device
	/// for the control's own name, which would stand there twice.
	/// </summary>
	public string Where => Pressed is { } button ? button.Where : Group.Length > 0 && (Rename is null || Origin.AsSpan(DeviceLength).SequenceEqual(Name)) ? Group : Origin;

	/// <summary>
	/// The source or target itself, for the link to it. Null if the page has no place for it: several
	/// controls in one, a program, or a control of a device that isn't there.
	/// </summary>
	public object? Control { get; init; }

	/// <summary>The button alone, if this one only counts when it is pressed in a certain way: "Trigger" of "Trigger, tapped". The name belongs to that.</summary>
	public Endpoint? Pressed { get; init; }

	/// <summary>How the button counts, as the name says it at its end: "tapped". Null for the usual way.</summary>
	public string? Way { get; init; }

	/// <summary>The same with the buttons alone, for a text that has the way in another place.</summary>
	public Endpoint WithoutWay => Pressed ?? (!Parts.IsEmpty ? this with { Parts = [..Parts.Select(static end => end.WithoutWay)] }
		// A state without a name of the user's.
		: NameWay.Of(Name, Way) is { } split ? this with { Name = split.Name, Way = null } : this);

	/// <summary>It has no name of the user's, and what it is stands in place of that.</summary>
	public bool IsAutomatic { get; init; }

	/// <summary>Where it points if it is a direction of a hat, also of one that the device reports as buttons. Null for everything else.</summary>
	public HatDirection? Points { get; init; }

	/// <summary>Set if the name is made of the names of several controls.</summary>
	public ImmutableArray<Endpoint> Parts { get; init; } = [];

	/// <summary>What the name of several controls has for this one, if its own would be that of another one too: "Left stick X".</summary>
	public string? Told { get; init; }

	/// <summary>Everything in it that can be a link.</summary>
	public IEnumerable<Endpoint> Links => (Parts.IsEmpty ? [this] : Parts).Where(static end => end.Control is not null);

	/// <summary>The pieces of a text that has this name in it, each with the control it names. The others have none.</summary>
	public List<(int From, int To, Endpoint? End)> PiecesOf(string text)
	{
		var pieces = new List<(int, int, Endpoint?)>();
		var (at, start) = (0, 0);
		if (Parts.IsEmpty)
		{
			Add(this);
		}
		else
		{
			// A device can have the same word in its name as its control.
			start = text.StartsWith(Full, StringComparison.Ordinal) ? Full.Length - Name.Length : 0;
			foreach (var part in Parts)
			{
				Add(part);
			}
		}

		if (at < text.Length)
		{
			pieces.Add((at, text.Length, null));
		}

		return pieces;

		void Add(Endpoint end)
		{
			if (end.Control is null || end.Name.Length == 0)
			{
				return;
			}

			// With the device, where the text has it. The name alone could also be a part of the device's.
			var name = end.Full;
			var from = text.IndexOf(name, Math.Max(at, start), StringComparison.Ordinal);
			var alone = text.IndexOf(end.Name, Math.Max(at, start), StringComparison.Ordinal);
			if (from < 0 || alone < from)
			{
				(name, from) = (end.Name, alone);
			}

			if (end.Told is { } told && text.IndexOf(told, Math.Max(at, start), StringComparison.Ordinal) is >= 0 and var there)
			{
				(name, from) = (told, there);
			}

			if (from < 0)
			{
				return;
			}

			if (from > at)
			{
				pieces.Add((at, from, null));
			}

			at = from + name.Length;
			pieces.Add((from, at, end));
		}
	}

	public static Endpoint Plain(string name) => new(name, string.Empty, name);

	/// <summary>Several controls in one text.</summary>
	public static Endpoint Join(IEnumerable<Endpoint> parts, string between)
	{
		ImmutableArray<Endpoint> all = [..parts];
		return all is [var only] ? only : Plain(string.Join(between, all.Select(static end => end.Name))) with { Parts = all };
	}
}

/// <summary>One line of the route list.</summary>
public sealed record RouteLine(RouteDto Route, string Kind, Endpoint Input, Endpoint Output)
{
	public string Source => Input.Group.Length > 0 ? $"{Input.Group} · {Input.Name}" : Input.Name;
	public string Target => Output.Full;
}

/// <summary>Says what a route does with the user's names for devices and controls, never with ids.</summary>
public sealed class RouteText(ProfileDocument document)
{
	private readonly ImmutableSortedDictionary<string, DeviceDto> _Devices =
		document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;

	private readonly ImmutableSortedDictionary<string, OutputDto> _Outputs =
		document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty;

	// A shared device file that can't be read leaves the document without devices, and so without their names.
	private readonly bool _OwnDevices = document.Devices is not null;

	/// <summary>The name of settings that are set once under a name.</summary>
	/// <param name="id">As the place has it that uses them.</param>
	internal string Settings(string id) => SharedSettingLevels.NameOf(document, id);

	// What the zones press has its own place in the list.
	private string? Zones(ZonesRouteDto route) => !route.SendsNothing() ? null : ZoneLinks.Count(document, route) switch
	{
		0 => ", no output yet",
		1 => route.Zones.Length == 1 ? ", as a state" : ", 1 as a state",
		var states => string.Create(CultureInfo.InvariantCulture, $", {states} as states"),
	};

	public RouteLine Line(RouteDto route)
	{
		var (kind, input, output) = route switch
		{
			ButtonRouteDto button => ("Button", Source(button.Source), Target(button.Target)),
			AxisRouteDto axis => ("Axis", Source(axis.Source), Target(axis.Target)),
			ZonesRouteDto zones => ("Zones", Source(zones.Source), Endpoint.Plain(Count(zones.Zones.Length, "zone") + Zones(zones))),
			AxisToMouseRouteDto mouse => ("Axis to mouse", Source(mouse.Source), Mouse(mouse.Direction)),
			AxisToScrollRouteDto scroll => ("Axis to scroll", Source(scroll.Source),
				new Endpoint($"Scroll {scroll.Axis}", "Mouse", $"Mouse wheel, {scroll.Axis}", IsNamed: true) { Control = scroll.Axis }),
			MacroRouteDto macro => ("Macro", Source(macro.Source), Steps(macro)),
			MergedAxisRouteDto merged => ("Merged axes", Both(Source(merged.First.Source), Source(merged.Second.Source), " + "),
				Target(merged.Target)),
			FineAxisRouteDto fine => ("Fine axis", Source(fine.Source), Both(Target(fine.Coarse), Target(fine.Fine), ", ")),
			AbsoluteRelativeRouteDto relative => ("Absolute from relative", Source(relative.Source),
				Both(Target(relative.Increase), Target(relative.Decrease), ", ")),
			SplitAxisRouteDto split => ("Split axis", Source(split.Source), Halves(split)),
			StepsRouteDto steps => ("Steps", Source(steps.Source), steps switch
			{
				{ More: { } more, Less: { } less } => Both(Target(more), Target(less), ", "),
				{ More: { } more } => Target(more),
				{ Less: { } less } => Target(less),
				_ => Endpoint.Plain(NoOutput),
			}),
			IUnsupportedDto { Why: not null } unsupported => ("Not imported", Endpoint.Plain(unsupported.Description), Endpoint.Plain(string.Empty)),
			IUnsupportedDto unsupported => ("Not supported", Endpoint.Plain(unsupported.Description), Endpoint.Plain(string.Empty)),
			_ => (route.GetType().Name, Endpoint.Plain(string.Empty), Endpoint.Plain(string.Empty)),
		};
		return new(route, kind, input, output);
	}

	// Where the outputs of the halves stand, in the order of the halves.
	private Endpoint Halves(SplitAxisRouteDto split) => (split.Lower.Target, split.Upper.Target) switch
	{
		({ } lower, { } upper) => Both(Target(lower), Target(upper), BetweenHalves),
		(null, null) => Endpoint.Plain("no output yet"),
		var (lower, upper) => Target((lower ?? upper)!),
	};

	/// <summary>Stands between the outputs of the two halves of a split axis: "Left brake / Right brake".</summary>
	public const string BetweenHalves = " / ";

	/// <summary>Which half of a split axis has no output yet, while the other one has: "No output for the lower half". Null if none or both.</summary>
	public static string? MissingHalf(RouteDto route) => route switch
	{
		SplitAxisRouteDto { Lower.Target: null, Upper.Target: not null } => "No output for the lower half",
		SplitAxisRouteDto { Lower.Target: not null, Upper.Target: null } => "No output for the upper half",
		_ => null,
	};

	/// <summary>
	/// How many steps a macro has, called like the macro itself if the user has given it a name. With a name it has a place to
	/// go to, which is the route.
	/// </summary>
	private static Endpoint Steps(MacroRouteDto macro)
	{
		var steps = Count(ModeSteps.Count(macro.OnPress) + ModeSteps.Count(macro.OnRelease), "step");
		return new(macro.Name ?? steps, string.Empty, steps, macro.Name is not null, (document, to) => document with
		{
			Routes = [..document.Routes.OrEmpty().Select(route => route is MacroRouteDto named && ProfileIds.Comparer.Equals(route.Id, macro.Id) ? named with { Name = Clean(to) } : route)],
		}) { Control = macro.Name is null ? null : macro };
	}

	/// <summary>
	/// What a route is called where it stands alone: like its output, since it has no name of its own. Only a macro can have
	/// one, and without it is called like its input, because it can press many outputs or none.
	/// </summary>
	public string Name(RouteDto route)
	{
		var line = Line(route);
		return Name(line, Outputs(route, line));
	}

	/// <summary>The same for whoever has the line and the outputs of the route already.</summary>
	public static string Name(RouteLine line, ImmutableArray<Endpoint> outputs) => outputs switch
	{
		// Both of a split axis have a place in its name.
		[_, _] when line.Route is SplitAxisRouteDto => line.Output.Full,
		[var first] => first.Full,
		[var first, .. var more] => $"{first.Full} +{more.Length}",
		_ => line.Input.Full,
	};

	/// <summary>
	/// What a route is called among changes, where routes of all modes stand together: "Twist → Yaw, Main". The output
	/// alone would name two routes alike that write it in two modes.
	/// </summary>
	public string Title(RouteDto route) => $"{TitleWithoutMode(route)}, {Mode(route.Layer)}";

	/// <summary>The same for a text that says the mode in another place.</summary>
	public string TitleWithoutMode(RouteDto route)
	{
		var line = Line(route);
		var output = Outputs(route) switch
		{
			[_, _] when route is SplitAxisRouteDto => line.Output.Full,
			[var only] => only.Full,
			[var first, .. var more] => $"{first.Full} +{more.Length}",
			_ => line.Output.Full,
		};
		return output.Length > 0 ? $"{line.Input.Full} → {output}" : line.Input.Full;
	}

	/// <summary>
	/// What the "+1" after the first output of a route stands for, for a tooltip: "Also to Trim". Null for a route
	/// whose name has no such number.
	/// </summary>
	public string? Also(RouteDto route) => route is SplitAxisRouteDto ? null : Also(Outputs(route));

	/// <inheritdoc cref="Also(RouteDto)"/>
	/// <param name="outputs">Those of the route, see <see cref="Outputs(RouteDto)"/>.</param>
	public static string? Also(ImmutableArray<Endpoint> outputs) =>
		outputs is [_, _, ..] ? $"Also to {string.Join(", ", outputs.Skip(1).Select(static end => end.Full))}" : null;

	/// <summary>A text that has the name of the route in it, and after it what the "+1" in there stands for.</summary>
	public string WithAll(string text, RouteDto route) => Also(route) is { } also ? WithAll(text, also) : text;

	/// <param name="text">A text that has the name of the route in it.</param>
	/// <param name="also">See <see cref="Also(RouteDto)"/>.</param>
	public static string WithAll(string text, string also) => $"{text}, a{also[1..]}";

	/// <summary>
	/// Where a route sends its input, each output once. A macro with a name stands for its outputs itself. Empty for one
	/// without, and for what the script can't tell.
	/// </summary>
	public ImmutableArray<Endpoint> Outputs(RouteDto route) => Outputs(route, null);

	/// <inheritdoc cref="Outputs(RouteDto)"/>
	/// <param name="route">The route.</param>
	/// <param name="line">Its line, from whoever has that already. Null if nobody does.</param>
	public ImmutableArray<Endpoint> Outputs(RouteDto route, RouteLine? line)
	{
		IEnumerable<Endpoint> all = route switch
		{
			ZonesRouteDto zones => zones.Bound.Select(zone => Target(zone.Target!)),
			FineAxisRouteDto fine => [Target(fine.Coarse), Target(fine.Fine)],
			AbsoluteRelativeRouteDto relative => [Target(relative.Increase), Target(relative.Decrease)],
			SplitAxisRouteDto split => RouteSources.AxisOutputs(split).Select(Target),
			StepsRouteDto steps => ((ButtonTargetDto?[])[steps.More, steps.Less]).OfType<ButtonTargetDto>().Select(Target),
			MacroRouteDto { Name: null } or IUnsupportedDto => [],
			_ => [(line ?? Line(route)).Output],
		};
		return [..all.DistinctBy(static end => end.Origin)];
	}

	/// <param name="source">An axis or a button.</param>
	public Endpoint SourceOf(object source) => source is AxisSourceDto axis ? Source(axis) : Source((ButtonSourceDto)source);

	public Endpoint Source(AxisSourceDto source)
	{
		switch (source)
		{
			case DeviceAxisSourceDto axis:
				return Input(axis.Device, DeviceInput.Of(axis.Axis), axis);
			case MouseAxisSourceDto mouse:
				return new($"Mouse {mouse.Axis}", "Mouse", $"Mouse, {mouse.Axis}", IsNamed: true) { Control = mouse };
			case ComputedAxisSourceDto computed:
				return Computed(computed.Source, computed);
			case IUnsupportedDto unsupported:
				return Endpoint.Plain(unsupported.Description);
			default:
				return Endpoint.Plain(source.GetType().Name);
		}
	}

	public Endpoint Source(ButtonSourceDto source)
	{
		switch (source)
		{
			case DeviceButtonSourceDto button:
				return Input(button.Device, DeviceInput.OfButton(button.Button), button);
			case HatSourceDto hat:
				return Input(hat.Device, DeviceInput.OfHat(hat.Hat, hat.Direction), hat);
			case KeySourceDto pressed:
				return new(Label(pressed.Key), "Keyboard", $"Keyboard, {pressed.Key}", IsNamed: true) { Control = pressed };
			case MouseButtonSourceDto mouse:
				return new($"{mouse.Button} mouse button", "Mouse", $"Mouse, {mouse.Button} button", IsNamed: true) { Control = mouse };
			case ProcessSourceDto process:
				return new($"{process.Program} {process.Condition}", "Program", process.Program, IsNamed: true);
			case ComputedButtonSourceDto computed:
				return Computed(computed.Source, computed);
			case ExpressionSourceDto expression:
				return Endpoint.Plain(ExpressionText.Describe(document, expression));
			case PressSourceDto press:
				// The same control as the button alone: what leads to it, and what uses it, is the same.
				var end = Source(press.Source);
				var way = PressWays.Text(document, press);
				return new($"{end.Name}, {way}", end.Group, end.Origin, end.IsNamed) { Control = end.Control, Points = end.Points, Parts = end.Parts, Pressed = end, Way = way };
			case IUnsupportedDto unsupported:
				return Endpoint.Plain(unsupported.Description);
			default:
				return Endpoint.Plain(source.GetType().Name);
		}
	}

	/// <summary>An input of a device: the user's name for it, or else its part of a group, or else the device's word.</summary>
	private Endpoint Input(string alias, DeviceInput input, object source)
	{
		var (device, group) = (DeviceOf(alias), Device(alias));
		return new(InputNames.Name(device, input), group, InputNames.Place(group, device, input), InputNames.IsNamed(device, input),
			Rename(alias, (changed, to) => WithName(changed, InputNames.Named(changed, input), to)))
		{
			Control = Known(alias, source), Points = InputNames.PointsTo(device, input),
		};
	}

	private static DeviceDto WithName(DeviceDto device, DeviceInput input, string? to) => input switch
	{
		{ Axis: { } axis } => device with
		{
			Axes = Set(device.Axes, Key(axis), current => (current ?? new()) with { Name = to }, static axis => axis is { Neutral: null, Ends: null }),
		},
		{ Button: { } button } => device with { Buttons = Set(device.Buttons, Key(button), _ => new() { Name = to }, static _ => true) },
		{ Hat: { } hat, Direction: { } direction } => device with
		{
			Hats = Set(device.Hats, Key(hat), current => (current ?? new()) with
			{
				Directions = Set((current ?? new()).Directions, HatDto.Key(direction), _ => new() { Name = to }, static _ => true),
			}, static whole => whole.Directions is null),
		},
		_ => device,
	};

	/// <summary>A whole hat switch, for the Devices tab. No route reads it as a whole, so it is no link.</summary>
	/// <param name="alias">The device.</param>
	/// <param name="hat">From 1.</param>
	public Endpoint Hat(string alias, int hat)
	{
		var key = Key(hat);
		var name = DeviceOf(alias)?.Hats?.GetValueOrDefault(key)?.Name;
		return new(name ?? $"Hat {hat}", Device(alias), $"{Device(alias)}, Hat {hat}", name is not null,
			Rename(alias, (device, to) => device with
			{
				Hats = Set(device.Hats, key, current => (current ?? new()) with { Name = to }, static whole => whole.Directions is null),
			}));
	}

	/// <summary>A direction of a hat as the lists call it before it has a name: "Hat 1 up right".</summary>
	public static string HatName(int hat, HatDirection direction) => InputNames.Word(DeviceInput.OfHat(hat, direction));

	/// <summary>"up right", as the user reads it.</summary>
	public static string DirectionName(HatDirection direction) => InputNames.OfDirection(direction);

	/// <summary>A zone that isn't in the lists of states belongs to its axis or value, so that is where it is from. Null for every other state.</summary>
	private string? AxisOfUnlisted(ComputedSourceDto state) =>
		!States.IsListed(state) && BuiltInSources.IsZone(state) && BuiltInSources.AxisIn(state) is { } axis ? SourceOf(axis).Full : null;

	// Without a name of its own it is called like its type, so it always has one.
	private Endpoint Computed(string id, object control) => States.Find(document, id) is { } state
		? AxisOfUnlisted(state) is { } axis
			? new(States.Name(document, state), axis, axis, IsNamed: true, (changed, to) => States.Rename(changed, id, to)) { Control = control, IsAutomatic = state.Name is null or "" }
			: new(States.Name(document, state), States.GroupName, $"{States.GroupName}, {States.Label(document, id)}", IsNamed: true,
				(changed, to) => States.Rename(changed, id, to)) { Control = control, IsAutomatic = state.Name is null or "", Way = state.Name is null or "" ? States.WayOf(document, state) : null }
		: ComputedInputs.Find(document, id) is not { } source ? new("Missing input", ComputedInputs.GroupName, $"{ComputedInputs.GroupName}, missing")
		: DirectSources.IsDirect(id) ? CustomNames.Direct(document, source) with { Control = control }
		: new(ComputedInputs.Name(document, source), ComputedInputs.GroupName,
			(CustomNames.DevicesOf(document, source) is { } devices ? $"{devices}, " : null) + (CustomNames.HasLabel(source) ? null : $"{ComputedInputs.GroupName}, ")
				+ (CustomNames.Offered(document, source) is { } offered ? $"{offered}, " : null) + CustomNames.OfType(source), IsNamed: true,
			(changed, to) => ComputedInputs.Change(changed, id, before => before.Name == Clean(to) ? before : before with { Name = Clean(to) })) { Control = control };

	public Endpoint Target(AxisTargetDto target)
	{
		var key = Key(target.Axis);
		var name = OutputOf(target.Output)?.AxisNames?.GetValueOrDefault(key);
		return new(name ?? AxisName(target.Axis), Output(target.Output), $"{Output(target.Output)}, {AxisName(target.Axis)}", name is not null,
			Rename(target.Output, (output, to) => output with { AxisNames = Set(output.AxisNames, key, to) }))
		{
			Control = OutputOf(target.Output) is null ? null : target,
		};
	}

	/// <summary>What a zone is called: its own name, or that of its output.</summary>
	public string Zone(ZoneDto zone) => zone.Name ?? (zone.Target is { } target ? Target(target).Name : NoOutput);

	public const string NoOutput = "No output";

	/// <summary>Where an output comes from that is in no package.</summary>
	public const string OwnCode = "Your own code";

	public Endpoint Target(ButtonTargetDto target)
	{
		switch (target)
		{
			case OutputButtonTargetDto button:
				var key = Key(button.Button);
				var name = OutputOf(button.Output)?.ButtonNames?.GetValueOrDefault(key);
				return new(name ?? $"Button {button.Button}", Output(button.Output), $"{Output(button.Output)}, Button {button.Button}",
					name is not null,
					Rename(button.Output, (output, to) => output with { ButtonNames = Set(output.ButtonNames, key, to) }))
				{
					Control = OutputOf(button.Output) is null ? null : button,
				};
			case KeyTargetDto sent:
				return new(Label(sent.Key), "Keyboard", $"Keyboard, {sent.Key}", IsNamed: true) { Control = sent };
			case MouseButtonTargetDto mouse:
				return new($"{mouse.Button} mouse button", "Mouse", $"Mouse, {mouse.Button} button", IsNamed: true) { Control = mouse };
			case ScrollTargetDto scroll:
				return new($"Scroll {scroll.Direction}", "Mouse", $"Mouse wheel, {scroll.Direction}", IsNamed: true) { Control = scroll };
			case OutputHatTargetDto hat:
				var word = HatName(hat.Hat, hat.Direction);
				var given = OutputOf(hat.Output)?.HatNames?.GetValueOrDefault(Key(hat.Hat))?.Directions?.GetValueOrDefault(HatDto.Key(hat.Direction))?.Name;
				return new(given ?? word, Output(hat.Output), $"{Output(hat.Output)}, {word}", given is not null,
					Rename(hat.Output, (output, to) => output with
					{
						HatNames = Set(output.HatNames, Key(hat.Hat), current => (current ?? new()) with
						{
							Directions = Set((current ?? new()).Directions, HatDto.Key(hat.Direction), _ => new() { Name = to }, static _ => true),
						}, static whole => whole.Directions is null),
					}))
				{
					Control = OutputOf(hat.Output) is null ? null : hat, Points = hat.Direction,
				};
			case MouseMoveTargetDto move:
				var towards = $"Move mouse {MouseMoves.Way(move.Direction)}";
				return new(towards, "Mouse", $"Mouse, {towards}", IsNamed: true);
			case CustomButtonTargetDto custom:
				return new(CustomNames.OfOutput(document, custom), custom.Package ?? OwnCode, CustomNames.OfOutput(document, custom), IsNamed: true) { Control = custom };
			case IUnsupportedDto unsupported:
				return Endpoint.Plain(unsupported.Description);
			default:
				return Endpoint.Plain(target.GetType().Name);
		}
	}

	/// <summary>The name of a key, the same everywhere: "F9 key". The digits are called D0 to D9 in code only.</summary>
	public static string Label(Key key) =>
		key.ToString() is ['D', >= '0' and <= '9' and var digit] ? $"{digit} key" : $"{key} key";

	/// <summary>A step of a macro or of entering and leaving a mode, as two words and a name.</summary>
	public (string Action, string What) Step(MacroActionDto action) => action switch
	{
		PressDto press => ("Press", Target(new OutputButtonTargetDto { Output = press.Output, Button = press.Button }).Name),
		ReleaseDto release => ("Release", Target(new OutputButtonTargetDto { Output = release.Output, Button = release.Button }).Name),
		PressHatDto hat => ("Press", Target(new OutputHatTargetDto { Output = hat.Output, Hat = hat.Hat, Direction = hat.Direction }).Name),
		ReleaseHatDto hat => ("Release", Target(new OutputHatTargetDto { Output = hat.Output, Hat = hat.Hat, Direction = hat.Direction }).Name),
		WaitDto wait => ("Wait", $"{wait.DurationMs.ToString("0.##", CultureInfo.InvariantCulture)} ms"),
		PressKeyDto key => ("Press", Label(key.Key)),
		ReleaseKeyDto key => ("Release", Label(key.Key)),
		PressMouseButtonDto mouse => ("Press", $"{mouse.Button} mouse button"),
		ReleaseMouseButtonDto mouse => ("Release", $"{mouse.Button} mouse button"),
		MoveMouseDto move => ("Move mouse", $"{move.Dx}, {move.Dy}"),
		MoveMouseToDto move => ("Move mouse to", $"{move.X:0.##}, {move.Y:0.##}"),
		ScrollDto scroll => ("Scroll", $"{scroll.Direction}"),
		ActivateLayerDto layer => ("Enter mode", Mode(layer.Layer)),
		DeactivateLayerDto layer => ("Leave mode", Mode(layer.Layer)),
		CycleLayersActionDto cycle => ("Next mode of", string.Join(", ", cycle.Layers.Select(Mode))),
		PreviousLayerActionDto => ("Back to", "the mode before"),
		IUnsupportedDto unsupported => ("Script", unsupported.Description),
		PressCustomDto press => ("Press", Target(press.Target).Name),
		ReleaseCustomDto release => ("Release", Target(release.Target).Name),
		CustomActionDto custom => (CustomText.Name(custom.Type), string.Empty),
		_ => MacroStepNames.Of(action, this) ?? (action.GetType().Name, string.Empty),
	};

	/// <summary>Everything that a macro can hold down could be taken for one of these: the named buttons of the outputs, and what the steps of the macros press.</summary>
	public IEnumerable<string> HeldNames() =>
		(document.Outputs?.Values.SelectMany(static output => (output.ButtonNames?.Values ?? [])
				.Concat((output.HatNames?.Values ?? []).SelectMany(static hat => hat.Directions?.Values ?? []).Select(static way => way.Name).OfType<string>())) ?? [])
			.Concat(document.Routes.OrEmpty().OfType<MacroRouteDto>().SelectMany(static macro => macro.OnPress.OrEmpty().Concat(macro.OnRelease.OrEmpty()))
				.Select(Target).OfType<Endpoint>().Select(static target => target.Name))
			.Distinct().Order(StringComparer.Ordinal);

	/// <summary>The output that a step presses, releases, scrolls or moves. Null for the others.</summary>
	public Endpoint? Target(MacroActionDto action) => action switch
	{
		PressDto press => Target(new OutputButtonTargetDto { Output = press.Output, Button = press.Button }),
		ReleaseDto release => Target(new OutputButtonTargetDto { Output = release.Output, Button = release.Button }),
		PressKeyDto key => Target(new KeyTargetDto { Key = key.Key }),
		ReleaseKeyDto key => Target(new KeyTargetDto { Key = key.Key }),
		PressMouseButtonDto mouse => Target(new MouseButtonTargetDto { Button = mouse.Button }),
		ReleaseMouseButtonDto mouse => Target(new MouseButtonTargetDto { Button = mouse.Button }),
		PressCustomDto press => Target(press.Target),
		ReleaseCustomDto release => Target(release.Target),
		ScrollDto scroll => Target(new ScrollTargetDto { Direction = scroll.Direction }),
		PressHatDto hat => Target(new OutputHatTargetDto { Output = hat.Output, Hat = hat.Hat, Direction = hat.Direction }),
		ReleaseHatDto hat => Target(new OutputHatTargetDto { Output = hat.Output, Hat = hat.Hat, Direction = hat.Direction }),
		MoveAxisDto move => Target(new AxisTargetDto { Output = move.Output, Axis = move.Axis }),
		MoveMouseDto or MoveMouseToDto => Both(Mouse(MouseDirection.X), Mouse(MouseDirection.Y), " / "),
		_ => null,
	};

	/// <summary>The movement of the mouse along one direction, as an output.</summary>
	public static Endpoint Mouse(MouseDirection direction) =>
		new($"Mouse {direction}", "Mouse", $"Mouse, {direction}", IsNamed: true) { Control = direction };

	private static Endpoint Both(Endpoint first, Endpoint second, string between)
	{
		if (first.Name == second.Name && first.Group != second.Group)
		{
			(first, second) = (Tell(first), Tell(second));
		}

		return new($"{first.Told ?? first.Name}{between}{second.Told ?? second.Name}", first.Group == second.Group ? first.Group : string.Empty,
			$"{first.Origin}{between}{second.Origin}", first.IsNamed && second.IsNamed) { Parts = [first, second] };

		static Endpoint Tell(Endpoint end) => end.Group.Length == 0 ? end : end with { Told = $"{end.Group} {end.Name}" };
	}

	// Without the devices of a shared file, nobody can say that one is missing.
	private object? Known(string alias, object control) => _OwnDevices && DeviceOf(alias) is null ? null : control;

	private static string Count(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";

	private Func<ProfileDocument, string?, ProfileDocument>? Rename(string alias, Func<DeviceDto, string?, DeviceDto> change) =>
		_OwnDevices && _Devices.ContainsKey(alias)
			? (document, to) => document with { Devices = document.Devices!.SetItem(alias, change(document.Devices[alias], Clean(to))) }
			: null;

	private Func<ProfileDocument, string?, ProfileDocument>? Rename(string id, Func<OutputDto, string?, OutputDto> change) =>
		_Outputs.ContainsKey(id)
			? (document, to) => document with { Outputs = document.Outputs!.SetItem(id, change(document.Outputs[id], Clean(to))) }
			: null;

	private static string? Clean(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();

	// An entry that says nothing anymore leaves the file.
	private static ImmutableSortedDictionary<string, string>? Set(ImmutableSortedDictionary<string, string>? names, string key, string? to)
	{
		names ??= ImmutableSortedDictionary<string, string>.Empty;
		names = to is null ? names.Remove(key) : names.SetItem(key, to);
		return names.IsEmpty ? null : names;
	}

	private static ImmutableSortedDictionary<string, T>? Set<T>(
		ImmutableSortedDictionary<string, T>? controls, string key, Func<T?, T> change, Func<T, bool> hasOnlyName)
		where T : class
	{
		controls ??= ImmutableSortedDictionary<string, T>.Empty;
		var changed = change(controls.GetValueOrDefault(key));
		var name = changed switch
		{
			DeviceAxisDto axis => axis.Name,
			NamedControlDto control => control.Name,
			HatDto hat => hat.Name,
			_ => string.Empty,
		};
		controls = name is null && hasOnlyName(changed) ? controls.Remove(key) : controls.SetItem(key, changed);
		return controls.IsEmpty ? null : controls;
	}

	/// <summary>The name of a mode by its id.</summary>
	public string Mode(string id) =>
		(document.Layers ?? []).FirstOrDefault(layer => string.Equals(layer.Id, id, StringComparison.OrdinalIgnoreCase)) is { } layer
			? layer.Name ?? (string.Equals(layer.Id, LayerDto.MainId, StringComparison.OrdinalIgnoreCase) ? "Main" : layer.Id)
			: "Missing mode";

	// The runtime compares aliases and ids without regard to case, so the names are found the same way.
	private DeviceDto? DeviceOf(string alias) =>
		_Devices.GetValueOrDefault(alias) ?? _Devices.FirstOrDefault(device => string.Equals(device.Key, alias, StringComparison.OrdinalIgnoreCase)).Value;

	private OutputDto? OutputOf(string id) =>
		_Outputs.GetValueOrDefault(id) ?? _Outputs.FirstOrDefault(output => string.Equals(output.Key, id, StringComparison.OrdinalIgnoreCase)).Value;

	private string Device(string alias) => DeviceOf(alias)?.Name ?? "Unknown device";
	private string Output(string id) => OutputOf(id)?.ShownName ?? "Unknown output";

	/// <summary>The name of an input that a device doesn't have, such as "Button 18". Null if it has it, or if nobody knows.</summary>
	/// <param name="control">What a route or a state reads.</param>
	/// <param name="axes">The axes of the device. Null if nobody knows.</param>
	/// <param name="buttons">How many buttons it has. Null if nobody knows.</param>
	/// <param name="hats">How many hats it has. Null if nobody knows.</param>
	public static string? Lacking(object? control, ImmutableArray<Axis>? axes, int? buttons, int? hats) => control switch
	{
		DeviceAxisSourceDto { Axis: var axis } when axes?.Contains(axis) == false => AxisName(axis),
		DeviceButtonSourceDto { Button: var button } when button > buttons => $"Button {button}",
		// Not the direction: a device lacks the whole hat.
		HatSourceDto { Hat: var hat } when hat > hats => $"Hat {hat}",
		_ => null,
	};

	/// <summary>An axis as the user reads it: "Slider 1", not the code name "Slider1".</summary>
	public static string AxisName(Axis axis) => InputNames.OfAxis(axis);

	// The keys of the name maps are written like the values in the file.
	private static string Key(Axis axis) => axis.ToString() is var name ? char.ToLowerInvariant(name[0]) + name[1..] : string.Empty;
	private static string Key(int number) => number.ToString(CultureInfo.InvariantCulture);
}
