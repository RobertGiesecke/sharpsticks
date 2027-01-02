using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The questions that ask for an input, an output, a mode, a curve or a duration.</summary>
public static class PickerControls
{
	/// <summary>The line of a control that a device reports. The default if it is no answer.</summary>
	private delegate (ControlGroup Group, ControlLine Line) Finder(LiveControls live, LiveControl control);

	/// <summary>The line of a control that the app has heard, on any connected device. Null if it is no answer.</summary>
	private delegate HeardLine? Hearer(DeviceList list, HeardControl heard);

	/// <param name="Group">The device, as the Inputs list has it or would have it.</param>
	/// <param name="Line">The control.</param>
	/// <param name="Outside">Set for a device that the profile doesn't have: the same for the same device.</param>
	/// <param name="Prepare">Adds that device to the profile.</param>
	private sealed record HeardLine(ControlGroup Group, ControlLine Line, string? Outside = null, Func<ProfileDocument, ProfileDocument>? Prepare = null);

	/// <summary>What a line says of a connected device that the profile doesn't have.</summary>
	public const string NotInProfile = "not in this profile";

	internal const string Free = "Not used yet";

	// The profile allows a day at most.
	private const double LongestMs = 24 * 60 * 60 * 1000;

	public static bool IsButton(object control) => control is ButtonSourceDto or ButtonTargetDto;
	public static bool IsAxis(object control) => control is AxisSourceDto or AxisTargetDto or MouseDirection or ScrollAxis;

	/// <summary>An axis that says where it is. The mouse only says how far it moves.</summary>
	public static bool IsPosition(object control) => control is DeviceAxisSourceDto or ComputedAxisSourceDto;

	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="accepts">Whether a control is a possible answer.</param>
	/// <param name="done">Gets the answer. Returns the next question or null.</param>
	public static PickerPage Input(Workspace work, string title, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done) =>
		Input(work, title, accepts, done, asksName: false);

	/// <summary>Asks for the input of a route or a macro. Those that may only choose something are listed, but can't be the answer.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="accepts">Whether a control is a possible answer.</param>
	/// <param name="done">Gets the answer. Returns the next question or null.</param>
	public static PickerPage InputOfRoute(Workspace work, string title, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done) =>
		InputBut(work, title, accepts, done, control => OutsideInputs.WhyNotChoosing(work, control), OutsideInputs.WhyNotNew) with
		{
			// A route is listed by its input, so the expression gets a place in the States tab.
			Above = !accepts(new ComputedButtonSourceDto { Source = string.Empty }) ? null : PickerExpressions.Custom(typed => PickerExpressions.Begin(work, typed, isOfRoute: true, (tree, prepare) =>
			{
				var id = States.NewExpressionId(work.Document);
				return done(new(new ComputedButtonSourceDto { Source = id }, document => States.AddExpression(prepare?.Invoke(document) ?? document, tree, id).Document));
			})),
		};

	/// <summary>Asks for an input. Some are listed, but can't be the answer.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="accepts">Whether a control is a possible answer.</param>
	/// <param name="done">Gets the answer. Returns the next question or null.</param>
	/// <param name="refuse">Says why an input can't be the answer. Null if it can.</param>
	/// <param name="refuseNew">The same for an input that an extension offers and the profile doesn't have yet.</param>
	/// <param name="isDirect">See <see cref="InputOfCondition"/>.</param>
	/// <param name="numbers">Whether axes, values or both are possible answers, where <paramref name="accepts"/> takes an axis.</param>
	internal static PickerPage InputBut(Workspace work, string title, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done, Func<object, PickerRefusal?> refuse, Func<CustomSchema, PickerRefusal?> refuseNew, bool isDirect = false, NumberKinds numbers = NumberKinds.Axes) =>
		Input(work, title, accepts, done, asksName: false, refuse: refuse, refuseNew: refuseNew, isDirect: isDirect, numbers: numbers);

	/// <summary>Asks for what a condition waits for or follows. What an extension offers is read there at once, and gets no entry of its own.</summary>
	/// <inheritdoc cref="Input(Workspace, string, Func{object, bool}, Func{Picked{object}, PickerPage?})"/>
	internal static PickerPage InputOfCondition(Workspace work, string title, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done, NumberKinds numbers = NumberKinds.Axes) =>
		Input(work, title, accepts, done, asksName: false, isDirect: true, numbers: numbers);

	/// <summary>Asks for a value, and not for an axis.</summary>
	/// <inheritdoc cref="Input(Workspace, string, Func{object, bool}, Func{Picked{object}, PickerPage?})"/>
	internal static PickerPage Value(Workspace work, string title, Func<Picked<object>, PickerPage?> done) =>
		InputBut(work, title, static control => control is ComputedAxisSourceDto, done, static _ => null, static _ => null, numbers: NumberKinds.Values);

	/// <summary>Asks for a control of one device, as a picture of it does.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="device">The device. Controls of others are no answer.</param>
	/// <param name="accepts">Whether a control of the device is a possible answer.</param>
	/// <param name="done">Gets the answer. Returns the next question or null.</param>
	public static PickerPage InputOf(Workspace work, string title, string device, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done) =>
		Input(work, title, accepts, done, asksName: false, device);

	/// <summary>
	/// Asks for any control, to go to it: the header's Listen. One without a name gets one first, because a control
	/// that nothing uses and nobody has named has no place to go to.
	/// </summary>
	public static PickerPage Find(Workspace work, Func<Picked<object>, PickerPage?> done) =>
		Input(work, "Find a control: press it or type its name", static control => control is not (ComputedAxisSourceDto or ComputedButtonSourceDto), done, asksName: true) with
		{
			Note = "Nothing changes by pressing: you choose. The game gets the press too.",
		};

	// With every direction of a hat: the diagonals have no row in the Inputs list until something uses them, and this is where they are chosen.
	private static PickerPage Input(Workspace work, string title, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done, bool asksName, string device = "",
		Func<object, PickerRefusal?>? refuse = null, Func<CustomSchema, PickerRefusal?>? refuseNew = null, bool isDirect = false, NumberKinds numbers = NumberKinds.Axes)
	{
		var inputs = new KnownInputs(work, allDirections: true);
		// Where only an axis will do, choosing a value makes one from it.
		var makesAxes = numbers == NumberKinds.Axes;
		var listed = makesAxes ? NumberKinds.Both : numbers;
		return Controls(work, "input", title, [..Lines(inputs.Groups, accepts, listed), ..Lines(inputs.Groups, accepts, listed, static group => group.Zones)], done, PickerCustom.NamedInputs(work, accepts, done, refuseNew, isDirect, listed, makesAxes), typed => PickerCustom.NewInputs(work, typed, accepts, done, refuseNew, numbers),
			(live, control) => inputs.Find(live, control, accepts), (list, heard) => Heard(work, list, heard, accepts, inputs), Hears(accepts, device), asksName,
			refuse: refuse, makesAxes: makesAxes);
	}

	/// <summary>
	/// The inputs as they were when a question was asked. Finding them all takes longer the more routes there are, and what is
	/// pressed or moved while the question is open has to be in its list at once, also when several controls react together.
	/// </summary>
	private sealed class KnownInputs
	{
		private readonly Workspace _Work;
		private readonly bool _AllDirections;
		private readonly ProfileDocument _Document;

		// With what the devices have and the profile doesn't know, and what that follows from.
		private (ProfileDocument Document, int Version, ImmutableArray<ControlGroup> Groups)? _Reported;

		public KnownInputs(Workspace work, bool allDirections)
		{
			(_Work, _AllDirections, _Document) = (work, allDirections, work.Document);
			Groups = ControlsModel.Inputs(work, allDirections: allDirections);
		}

		public ImmutableArray<ControlGroup> Groups { get; }

		/// <summary>The profile is still the one that <see cref="Groups"/> is about.</summary>
		private bool IsCurrent => ReferenceEquals(_Document, _Work.Document);

		/// <summary>The line of a control that is reported. The default if it is no answer.</summary>
		public (ControlGroup Group, ControlLine Line) Find(LiveControls live, LiveControl control, Func<object, bool> accepts)
		{
			if (!IsCurrent || In(Groups) is not { Line: { } line } found)
			{
				if (_Reported is not var (document, version, _) || !ReferenceEquals(document, _Work.Document) || version != live.Version)
				{
					_Reported = (_Work.Document, live.Version, ControlsModel.Inputs(_Work, live, _AllDirections));
				}

				found = In(_Reported!.Value.Groups);
				line = found.Line;
			}

			// A number changes all the time without anybody doing anything.
			return line is { Control: { } input, Number: null } && accepts(input) ? found : default;

			(ControlGroup Group, ControlLine Line) In(ImmutableArray<ControlGroup> groups) =>
				groups.FirstOrDefault(group => group.Id == control.Group) is { } group && group.Lines.FirstOrDefault(line => line.Is(control.Origin)) is { } line ? (group, line) : default;
		}

		/// <summary>The line of an input of one of the profile's devices. Null if the list has none that is only this input.</summary>
		public (ControlGroup Group, ControlLine Line)? Find(string alias, object source)
		{
			var id = ControlsModel.DeviceGroup(alias);
			return IsCurrent && Groups.FirstOrDefault(group => group.Id == id) is { } group && group.Lines.FirstOrDefault(line => source.Equals(line.Control)) is { } line ? (group, line) : null;
		}
	}

	/// <summary>The kinds of controls that the app listens for when a question takes these answers.</summary>
	/// <param name="accepts">Asked with one control of each kind.</param>
	/// <param name="device">The device of those controls, for a question that takes only the controls of one.</param>
	private static ImmutableArray<string> Hears(Func<object, bool> accepts, string device = "") =>
	[
		..accepts(new DeviceButtonSourceDto { Device = device, Button = 1 }) ? [ListenMessages.NameOf(RuntimeControlKind.Button)] : Array.Empty<string>(),

		// Each direction by itself, also a diagonal (vote 18).
		..accepts(new HatSourceDto { Device = device, Hat = 1, Direction = HatDirection.Up }) ? [ListenMessages.NameOf(RuntimeControlKind.Hat)] : Array.Empty<string>(),
		..accepts(new DeviceAxisSourceDto { Device = device, Axis = Axis.X }) ? [ListenMessages.NameOf(RuntimeControlKind.Axis)] : Array.Empty<string>(),

		// Also those that the page gets itself, except for what it uses, and never the way to another window (ListenRule).
		..accepts(new KeySourceDto { Key = (Key)NamedKey.A }) ? [ListenMessages.NameOf(RuntimeControlKind.Key)] : Array.Empty<string>(),
		..accepts(new MouseButtonSourceDto { Button = new((int)NamedMouseButton.Left) }) ? [ListenMessages.NameOf(RuntimeControlKind.MouseButton)] : Array.Empty<string>(),
	];

	private static HeardLine? Heard(Workspace work, DeviceList list, HeardControl heard, Func<object, bool> accepts, KnownInputs inputs)
	{
		if (heard.Control.Kind is RuntimeControlKind.Key or RuntimeControlKind.MouseButton)
		{
			// These are in every profile, each with a line of its own.
			object pressed = heard.Control.Kind == RuntimeControlKind.Key
				? new KeySourceDto { Key = Key.FromKeyboard(heard.Control.Number) }
				: new MouseButtonSourceDto { Button = new(heard.Control.Number) };
			return accepts(pressed) && ControlsModel.InputLine(work, pressed) is var (keys, key) ? new(keys, key) : null;
		}

		if (heard.Device is not { } device)
		{
			return null;
		}

		// The devices of the library are in the document too (SharedDevices), so they are found by their hardware as the
		// profile's own are, whether the profile runs or not.
		var match = DevicesModel.Match(work.Document, list).FirstOrDefault(match => match.Current is { } current && ListenClient.IsSame(current, device));
		var alias = match?.Alias;
		var (whole, outside, prepare) = (work, (string?)null, (Func<ProfileDocument, ProfileDocument>?)null);
		if (alias is null)
		{
			if (device.VirtualOutput || match?.Ignored is not null || !OtherDevices.CanAdd(work.Document))
			{
				return null;
			}

			// Hole 8: it comes into the profile in the step that uses its control.
			(alias, prepare) = OtherDevices.Adding(work.Document, list.System, device, match?.Library);
			outside = DevicesChoices.HardwareKey(device);
			whole = new(work.ProfileId, work.Revision, prepare(work.Document), work.Branch);
		}

		object source = heard.Control.Kind switch
		{
			RuntimeControlKind.Axis => new DeviceAxisSourceDto { Device = alias, Axis = (Axis)heard.Control.Number },
			RuntimeControlKind.Hat when ListenMessages.HatOf(heard.Control) is var (hat, direction) => new HatSourceDto { Device = alias, Hat = hat, Direction = direction },
			_ => new DeviceButtonSourceDto { Device = alias, Button = heard.Control.Number },
		};
		return accepts(source) && ((prepare is null ? inputs.Find(alias, source) : null) ?? ControlsModel.InputLine(whole, alias, source)) is var (group, line)
			? new(group, line, outside, prepare)
			: null;
	}

	/// <summary>Not a question, only what its answers would be: what is used on a connected device that the profile doesn't have, see <see cref="OtherDevices"/>.</summary>
	internal static PickerPage OnOtherDevices(Workspace work) => new()
	{
		Title = string.Empty,
		Hears = Hears(static control => control is DeviceButtonSourceDto or HatSourceDto or DeviceAxisSourceDto),
		Hear = (list, heard) => heard.Device is { } device && DevicesModel.Match(work.Document, list).Any(match => OtherDevices.IsOther(match) && ListenClient.IsSame(match.Current!, device))
			? new() { Text = $"{heard.Control.Kind} {heard.Control.Number}", Outside = OtherDevices.Key(device), Choose = static () => null } : null,
	};

	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="accepts">Whether a control is a possible answer.</param>
	/// <param name="done">Gets the answer. Returns the next question or null.</param>
	/// <param name="others">Answers that are no output.</param>
	public static PickerPage Output(Workspace work, string title, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done,
		params ImmutableArray<PickerItem> others) =>
		Outputs(work, title, accepts, done, others, null);

	/// <inheritdoc cref="Output"/>
	/// <param name="warn">What choosing an output would break, to say so in its row before it is chosen. Null if nothing.</param>
	public static PickerPage OutputWarned(Workspace work, string title, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done, Func<object, string?> warn,
		params ImmutableArray<PickerItem> others) =>
		Outputs(work, title, accepts, done, others, warn);

	private static PickerPage Outputs(Workspace work, string title, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done, ImmutableArray<PickerItem> others, Func<object, string?>? warn)
	{
		// Those of extensions that nothing uses yet are few, and nobody would think of searching for them. So they always have their lines.
		var ofExtensions = accepts(new CustomButtonTargetDto { Type = string.Empty, Values = [] })
			? PickerCustom.Items(work, CustomCategories.Output, offer => done(new(PickerCustom.NewOutput(work.Document, offer))))
			: [];
		return Controls(work, "output", title, [..Lines(ControlsModel.Outputs(work, allDirections: true), accepts).Where(static entry => !entry.Line.IsNewOfType)], picked =>
		{
			work.Chose(picked.Value);
			return done(picked);
		}, [..others, ..ofExtensions], warn: warn);
	}

	/// <summary>Asks for a mode. A new one is a child of the mode being edited.</summary>
	public static PickerPage Mode(Workspace work, string title, Func<Picked<string>, PickerPage?> done)
	{
		var parentId = work.Layer.Id;
		return new()
		{
			Title = title,
			Items =
			[
				..work.Layers.Select(layer => new PickerItem
				{
					Text = ModeTree.Name(layer),
					Sub = ModeTree.ParentId(layer) is { } parent ? $"child of {ModeTree.Name(work.Layers, parent)}" : string.Empty,
					Of = new CardSubject.Mode(layer.Id),
					Choose = () => done(new(layer.Id)),
				}),
			],
			Create = typed =>
			[
				new()
				{
					Text = $"New mode{Quoted(typed)}",
					IsNew = true,
					Choose = () =>
					{
						var id = ModeEdits.NewId(work.Document, "m");
						return done(new(id, document => ModeEdits.AddChild(document, parentId, id, typed)));
					},
				},
			],
		};
	}

	/// <summary>Asks for one of the shared curves.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="start">What a new curve starts as.</param>
	/// <param name="about">Says that in words.</param>
	/// <param name="done">Gets the answer. Returns the next question or null.</param>
	public static PickerPage Curve(Workspace work, string title, CurveDto start, string about, Func<Picked<ModifierDto>, PickerPage?> done) => new()
	{
		Title = title,
		Items =
		[
			..(work.Document.Curves ?? ImmutableSortedDictionary<string, ModifierDto>.Empty)
				.Where(static entry => entry.Value is CurveDto)
				.Select(entry => (Id: entry.Key, Name: RouteModifier.Shape(work.Document, entry.Value), Curve: (CurveDto)entry.Value))
				.OrderBy(static entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
				.Select(entry => new PickerItem
				{
					Text = entry.Name,
					Sub = $"max {Number(entry.Curve.Max ?? 1.0)}, exponent {Number(entry.Curve.Exponent ?? 1.0)}",
					Category = "Curve",
					Of = new CardSubject.Modifier(entry.Id),
					Choose = () => done(new(new CurveReferenceDto { Curve = entry.Id })),
				}),
		],
		Create = typed =>
		[
			new()
			{
				Text = $"New curve{Quoted(typed)}",
				Sub = about,
				IsNew = true,
				Choose = () =>
				{
					// Without a name nobody could find it in a list, so it belongs to the route alone.
					if (typed.Length == 0)
					{
						return done(new(start with { Name = null, AutoName = null }));
					}

					var id = ModeEdits.NewId(work.Document, "c");
					return done(new(new CurveReferenceDto { Curve = id }, document => document with
					{
						Curves = (document.Curves ?? ImmutableSortedDictionary<string, ModifierDto>.Empty)
							.SetItem(id, start with { Name = SharedModifiers.FreeName(document, typed), AutoName = null }),
					}));
				},
			},
		],
	};

	/// <summary>Asks for a duration in milliseconds.</summary>
	public static PickerPage Duration(double usual, Func<double, PickerPage?> done) => new()
	{
		Title = "How long, in milliseconds?",
		IsText = true,
		Hint = "Type a number, such as 250.",
		Create = typed =>
		{
			var chosen = usual;
			if (typed.Length > 0
			    && (!double.TryParse(typed.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out chosen) || chosen > LongestMs))
			{
				return [];
			}

			return [new() { Text = $"Wait {Number(chosen)} ms", IsNew = true, Choose = () => done(chosen) }];
		},
	};

	/// <summary>The heading above values where an axis is needed. Choosing one makes an axis that follows it.</summary>
	internal const string AxisFrom = "Make an axis from…";

	internal static string Quoted(string typed) => typed.Length > 0 ? $" “{typed}”" : string.Empty;
	private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

	private static ImmutableArray<(ControlGroup Group, ControlLine Line)> Lines(ImmutableArray<ControlGroup> groups, Func<object, bool> accepts, NumberKinds numbers = NumberKinds.Axes, Func<ControlGroup, ImmutableArray<ControlLine>>? of = null) =>
	[
		..groups.SelectMany(group => (of?.Invoke(group) ?? group.Lines).Select(line => (group, line)))
			.Where(entry => entry.line.Control is { } control && accepts(control) && (numbers == NumberKinds.Both || control is not AxisSourceDto || entry.line.Number is not null == (numbers == NumberKinds.Values))),
	];

	// Keys and the mouse always have a name, so there only being used counts.
	private static bool IsKnown(ControlLine line) => line.InProfile || line.IsUnlisted || line.End is { IsNamed: true, Rename: not null };

	private static PickerPage Controls(Workspace work, string what, string title, ImmutableArray<(ControlGroup Group, ControlLine Line)> lines,
		Func<Picked<object>, PickerPage?> done, ImmutableArray<PickerItem> others, Func<string, ImmutableArray<PickerItem>>? create = null, Finder? find = null, Hearer? hear = null, ImmutableArray<string> hears = default, bool asksName = false,
		Func<object, string?>? warn = null, Func<object, PickerRefusal?>? refuse = null, bool makesAxes = false)
	{
		var known = lines.Where(static entry => IsKnown(entry.Line)).ToLookup(entry => makesAxes && entry.Line.Number is not null);
		var free = lines.Where(static entry => !IsKnown(entry.Line)).ToImmutableArray();
		var next = what == "output" ? NextFree(work, lines, static (line, done) => done(new(line.Control!)), done, warn) : [];
		return new()
		{
			Title = title,
			Items =
			[
				..next,
				..known[false].Select(Known),
				// Below all that is an axis already.
				..known[true].Select(Known).Select(item => item with { Group = AxisFrom, KeepsHeading = true }),
				..others,
				..free.Where(entry => !IsIn(next, entry.Line)).Select(Unused),
			],
			Listen = find is null ? null : (live, control) => find(live, control) is not { Line: { } line, Group: var group } ? null
				: (IsKnown(line) ? Known((group, line)) : Unused((group, line))) with { Live = (group.Id, line) },
			Hear = hear is null ? null : (list, heard) => hear(list, heard) is not { } found ? null
				: found.Prepare is { } prepare ? Outside(found, prepare)
				: (IsKnown(found.Line) ? Known((found.Group, found.Line)) : Unused((found.Group, found.Line))) with { Live = (found.Group.Id, found.Line) },
			Hears = hears.IsDefault ? [] : hears,
			Create = typed =>
			[
				..free.IsEmpty ? [] : new[] { new PickerItem { Text = $"New {what}{Quoted(typed)}", IsNew = true, Choose = () => New(work, what, typed, lines, done, find, hear, hears) } },
				..create?.Invoke(typed) ?? [],
			],
		};

		static string? InHeading(ControlGroup group, string where) =>
			ComputedInputs.IsGroup(group.Id) && where.StartsWith($"{group.Name}, ", StringComparison.Ordinal) ? where[(group.Name.Length + 2)..] : null;

		PickerItem Known((ControlGroup Group, ControlLine Line) entry) => PickerCustom.PlaceOf(work, entry.Line.Control) is { } place
			? OfProfile(entry) with { Sub = place, SaysGroup = false, Group = "Inputs", Category = entry.Line.Number is not null ? "Value" : IsAxis(entry.Line.Control!) ? "Axis" : "State" }
			: OfProfile(entry);

		PickerItem OfProfile((ControlGroup Group, ControlLine Line) entry) => new()
		{
			Text = entry.Line.End.Name,
			// Only without the heading, which says "States" too.
			Sub = InHeading(entry.Group, entry.Line.End.Where) ?? entry.Line.End.Where,
			SaysGroup = InHeading(entry.Group, entry.Line.End.Where) is not null,
			Origin = entry.Line.End.Origin,
			Words = entry.Line.Words,
			Hardware = entry.Line.Hardware,
			IsPartInSub = !entry.Line.IsCalledByLabel,
			Category = Category(entry.Line),
			IsTaken = IsTaken(entry.Line),
			Warning = warn?.Invoke(entry.Line.Control!),
			Refusal = refuse?.Invoke(entry.Line.Control!),
			Group = ComputedInputs.IsGroup(entry.Group.Id) && !entry.Line.IsUnlisted ? entry.Group.Name : what == "input" ? "Inputs" : "Outputs",
			// Only for who looks for it.
			OnlyFiltered = entry.Line.IsUnlisted || makesAxes && entry.Line.Number is not null && refuse?.Invoke(entry.Line.Control!) is not null,
			Mark = MarkOf(entry),
			Of = entry.Line.End,
			Choose = () => done(makesAxes && entry.Line.Number is not null ? ValueAxes.New(work, new(entry.Line.Control!)) : new(entry.Line.Control!)),
		};

		PickerItem Unused((ControlGroup Group, ControlLine Line) entry) => new()
		{
			Text = entry.Line.Label,
			Sub = entry.Group.Name,
			Words = entry.Line.Words,
			Hardware = entry.Line.Hardware,
			Category = Category(entry.Line),
			IsTaken = IsTaken(entry.Line),
			Warning = warn?.Invoke(entry.Line.Control!),
			Refusal = refuse?.Invoke(entry.Line.Control!),
			Group = Free,
			OnlyFiltered = true,
			Mark = MarkOf(entry),
			Of = entry.Line.End,
			Choose = () => asksName && entry.Line.End.Rename is { } rename ? Name(entry.Group.Name, entry.Line, rename, done) : done(new(entry.Line.Control!)),
		};

		PickerItem Outside(HeardLine found, Func<ProfileDocument, ProfileDocument> prepare) => new()
		{
			Text = IsKnown(found.Line) ? found.Line.End.Name : found.Line.Label,
			Sub = $"{(IsKnown(found.Line) ? found.Line.End.Where : found.Group.Name)}, {NotInProfile}",
			Category = Category(found.Line),
			IsTaken = IsTaken(found.Line),
			Warning = warn?.Invoke(found.Line.Control!),
			Mark = MarkOf((found.Group, found.Line)),
			Outside = found.Outside,
			Choose = () => asksName && !IsKnown(found.Line) && found.Line.End.Rename is { } rename
				? Name(found.Group.Name, found.Line, rename, picked => done(After(prepare, picked)))
				: done(new(found.Line.Control!, prepare)),
		};
	}

	/// <summary>The lines of <see cref="PickerFree"/>. Where an axis can be chosen, buttons are only there for who types.</summary>
	private static ImmutableArray<PickerItem> NextFree(Workspace work, ImmutableArray<(ControlGroup Group, ControlLine Line)> lines,
		Func<ControlLine, Func<Picked<object>, PickerPage?>, PickerPage?> choose, Func<Picked<object>, PickerPage?> done, Func<object, string?>? warn, bool isForBoth = false)
	{
		var axes = PickerFree.Of(work, lines, FreeKind.Axis);
		// What Enter takes is the first line.
		PickerItem[] all = [..axes.Select(Item), ..PickerFree.Of(work, lines, FreeKind.Button).Concat(PickerFree.Of(work, lines, FreeKind.Hat)).Select(Item).Select(item => item with { OnlyFiltered = axes.Length > 0 && !isForBoth })];
		return [..all.OrderBy(static item => item.Refusal is not null)];

		PickerItem Item(FreeOutput free)
		{
			if (free.Line is not { } line)
			{
				return new()
				{
					Text = $"No free {(free.Kind switch { FreeKind.Axis => "axis", FreeKind.Hat => "direction of a hat", _ => "button" })} left on {free.Group.Name}", Group = PickerFree.Heading, KeepsHeading = true,
					Refusal = new("everything is used or has a name"), Choose = static () => null,
				};
			}

			return new()
			{
				Text = line.Label, Sub = free.Group.Name, Reason = free.Reason, Words = line.Words, Hardware = line.Hardware, Category = Category(line), Group = PickerFree.Heading, KeepsHeading = true,
				Warning = warn?.Invoke(line.Control!), Mark = MarkOf((free.Group, line)), Of = line.End, Choose = () => choose(line, done),
			};
		}
	}

	private static bool IsIn(ImmutableArray<PickerItem> items, ControlLine line) => items.Any(item => item.Mark is { Line: var its } && ReferenceEquals(its, line));

	/// <summary>Gives a name to a control that has none and isn't used yet.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="isOutput">Otherwise an input.</param>
	/// <param name="name">Empty: it is asked for.</param>
	/// <param name="done">Gets the group and the origin of the control, as the lists name them.</param>
	public static PickerPage NewControl(Workspace work, bool isOutput, string name, Action<string, string> done)
	{
		var inputs = isOutput ? null : new KnownInputs(work, allDirections: false);
		return New(work, isOutput ? "output" : "input", name, Lines(inputs?.Groups ?? ControlsModel.Outputs(work), static _ => true), picked =>
		{
			work.Chose(picked.Value);
			if (picked.Prepare is not null)
			{
				work.Edit(picked.Apply);
			}

			// One that was pressed can be more than the profile knows, but then it is known by now.
			var lines = Lines(isOutput ? ControlsModel.Outputs(work) : ControlsModel.Inputs(work), static _ => true);
			if (lines.FirstOrDefault(entry => Equals(entry.Line.Control, picked.Value)) is { Line: { } line, Group: var group })
			{
				done(group.Id, line.Origin);
			}

			return null;
		}, inputs is null ? null : (live, control) => inputs.Find(live, control, static _ => true),
			inputs is null ? null : (list, heard) => Heard(work, list, heard, static _ => true, inputs), isOutput ? default : Hears(static _ => true), isForBoth: true);
	}

	/// <summary>Asks which control gets the name the user typed, or asks for the name afterwards.</summary>
	private static PickerPage New(Workspace work, string what, string name, ImmutableArray<(ControlGroup Group, ControlLine Line)> lines, Func<Picked<object>, PickerPage?> done, Finder? find,
		Hearer? hear = null, ImmutableArray<string> hears = default, bool isForBoth = false)
	{
		var subject = name.Length > 0 ? $"“{name}”" : $"the new {what}";
		var next = what == "output" ? NextFree(work, lines, (line, then) => Choose(line, string.Empty, then), done, null, isForBoth) : [];
		return new()
		{
			Title = what == "input" ? $"Which control is {subject}? Type to search" : $"Where should {subject} go?",
			Items = [..next, ..lines.Where(entry => !IsKnown(entry.Line) && !IsIn(next, entry.Line)).Select(entry => Item(entry) with { Group = next.IsEmpty ? string.Empty : Free })],

			// One that is used already isn't in this list, because it would get another name.
			Listen = find is null ? null : (live, control) => find(live, control) is { Line: { } line, Group: var group } && !IsKnown(line)
				? Item((group, line)) with { Live = (group.Id, line) }
				: null,
			Hear = hear is null ? null : (list, heard) => hear(list, heard) is not { } found || IsKnown(found.Line) ? null
				: found.Prepare is { } prepare
					? Item((found.Group, found.Line), picked => done(After(prepare, picked))) with { Sub = $"{found.Group.Name}, {NotInProfile}", Of = null, Outside = found.Outside }
					: Item((found.Group, found.Line)) with { Live = (found.Group.Id, found.Line) },
			Hears = hears.IsDefault ? [] : hears,
		};

		PickerItem Item((ControlGroup Group, ControlLine Line) entry, Func<Picked<object>, PickerPage?>? then = null) => new()
		{
			Text = entry.Line.Label,
			Sub = name.Length > 0 && entry.Line.End.Rename is null ? $"{entry.Group.Name}, keeps its own name" : entry.Group.Name,
			Words = entry.Line.Words,
			Hardware = entry.Line.Hardware,
			Category = Category(entry.Line),
			IsTaken = IsTaken(entry.Line),
			Mark = MarkOf(entry),
			Of = entry.Line.End,
			Choose = () => Choose(entry.Line, entry.Group.Name, then ?? done),
		};

		PickerPage? Choose(ControlLine line, string device, Func<Picked<object>, PickerPage?> then) => line.End.Rename is not { } rename ? then(new(line.Control!))
			: name.Length > 0 ? then(new(line.Control!, document => rename(document, name)))
			: Name(device, line, rename, then);
	}

	private static PickerPage Name(string device, ControlLine line, Func<ProfileDocument, string?, ProfileDocument> rename, Func<Picked<object>, PickerPage?> done) => new()
	{
		Title = $"Name for {device}, {line.Label}",
		IsText = true,
		Create = typed =>
		[
			new()
			{
				Text = typed.Length > 0 ? $"Save as “{typed}”" : $"Keep the name “{line.Label}”",
				IsNew = true,
				Choose = () => done(new(line.Control!, typed.Length > 0 ? document => rename(document, typed) : null)),
			},
		],
	};

	/// <summary>The device first, then what the answer needs.</summary>
	private static Picked<object> After(Func<ProfileDocument, ProfileDocument> first, Picked<object> picked) =>
		picked with { Prepare = document => picked.Apply(first(document)) };

	private static MarkedControl MarkOf((ControlGroup Group, ControlLine Line) entry) => new(entry.Group.Id, entry.Line, entry.Line.Control is AxisTargetDto or ButtonTargetDto);

	// Two routes of one mode can't move the same output axis, so the list says which ones are taken.
	private static string Category(ControlLine line) => IsTaken(line) ? "in use here" : line.Number is not null ? "Value" : IsAxis(line.Control!) ? "Axis" : line.IsZone ? "Zone" : line.IsState ? "State" : line.Control is OutputHatTargetDto ? "Hat" : "Button";

	private static bool IsTaken(ControlLine line) => line is { Control: AxisTargetDto, IsOwn: true };
}
