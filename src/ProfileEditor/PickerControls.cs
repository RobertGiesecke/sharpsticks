using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The questions that ask for an input, an output, a mode, a curve or a duration.</summary>
public static class PickerControls
{
	/// <summary>The line of a control that a device reports. The default if it is no answer.</summary>
	private delegate (ControlGroup Group, ControlLine Line) Finder(LiveControls live, LiveControl control);

	private const string Free = "Not used yet";

	// The profile allows a day at most.
	private const double LongestMs = 24 * 60 * 60 * 1000;

	public static bool IsButton(object control) => control is ButtonSourceDto or ButtonTargetDto;
	public static bool IsAxis(object control) => control is AxisSourceDto or AxisTargetDto or MouseDirection or ScrollAxis;

	/// <summary>A blend can only read the axis of a device.</summary>
	public static bool IsLever(object control) => control is DeviceAxisSourceDto;

	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="accepts">Whether a control is a possible answer.</param>
	/// <param name="done">Gets the answer. Returns the next question or null.</param>
	public static PickerPage Input(Workspace work, string title, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done) =>
		Controls("input", title, Lines(ControlsModel.Inputs(work), accepts), done, [], typed => PickerCustom.NewInputs(work, typed, accepts, done),
			// The device can have more than the profile knows.
			(live, control) => Lines(ControlsModel.Inputs(work, live), accepts).FirstOrDefault(entry => entry.Group.Id == control.Group && entry.Line.Origin == control.Origin));

	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="accepts">Whether a control is a possible answer.</param>
	/// <param name="done">Gets the answer. Returns the next question or null.</param>
	/// <param name="others">Answers that are no output.</param>
	public static PickerPage Output(Workspace work, string title, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done,
		params ImmutableArray<PickerItem> others) =>
		Controls("output", title, Lines(ControlsModel.Outputs(work), accepts), done, others);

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

	internal static string Quoted(string typed) => typed.Length > 0 ? $" “{typed}”" : string.Empty;
	private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

	private static ImmutableArray<(ControlGroup Group, ControlLine Line)> Lines(ImmutableArray<ControlGroup> groups, Func<object, bool> accepts) =>
	[
		//TODO: hat directions, once the runtime can read them. Until then the validator refuses every profile with one.
		..groups.SelectMany(static group => group.Lines.Select(line => (group, line)))
			.Where(entry => entry.line.Control is { } control and not HatSourceDto && accepts(control)),
	];

	// Keys and the mouse always have a name, so there only being used counts.
	private static bool IsKnown(ControlLine line) => line.InProfile || line.End is { IsNamed: true, Rename: not null };

	private static PickerPage Controls(string what, string title, ImmutableArray<(ControlGroup Group, ControlLine Line)> lines,
		Func<Picked<object>, PickerPage?> done, ImmutableArray<PickerItem> others, Func<string, ImmutableArray<PickerItem>>? create = null, Finder? find = null)
	{
		var free = lines.Where(static entry => !IsKnown(entry.Line)).ToImmutableArray();
		return new()
		{
			Title = title,
			Items =
			[
				..lines.Where(static entry => IsKnown(entry.Line)).Select(Known),
				..others,
				..free.Select(Unused),
			],
			Listen = find is null ? null : (live, control) => find(live, control) is not { Line: { } line, Group: var group } ? null
				: (IsKnown(line) ? Known((group, line)) : Unused((group, line))) with { Live = (group.Id, line) },
			Create = typed =>
			[
				..free.IsEmpty ? [] : new[] { new PickerItem { Text = $"New {what}{Quoted(typed)}", IsNew = true, Choose = () => New(what, typed, free, done, find) } },
				..create?.Invoke(typed) ?? [],
			],
		};

		PickerItem Known((ControlGroup Group, ControlLine Line) entry) => new()
		{
			Text = entry.Line.End.Name,
			Sub = entry.Line.End.Origin,
			Category = Category(entry.Line),
			Group = entry.Group.Id == ComputedInputs.Group ? entry.Group.Name : what == "input" ? "Inputs" : "Outputs",
			Of = entry.Line.End,
			Choose = () => done(new(entry.Line.Control!)),
		};

		PickerItem Unused((ControlGroup Group, ControlLine Line) entry) => new()
		{
			Text = entry.Line.Origin,
			Sub = entry.Group.Name,
			Category = Category(entry.Line),
			Group = Free,
			OnlyFiltered = true,
			Of = entry.Line.End,
			Choose = () => done(new(entry.Line.Control!)),
		};
	}

	/// <summary>Asks which control gets the name the user typed, or asks for the name afterwards.</summary>
	private static PickerPage New(string what, string name, ImmutableArray<(ControlGroup Group, ControlLine Line)> free, Func<Picked<object>, PickerPage?> done, Finder? find)
	{
		var subject = name.Length > 0 ? $"“{name}”" : $"the new {what}";
		return new()
		{
			Title = what == "input" ? $"Which control is {subject}? Type to search" : $"Where should {subject} go?",
			Items = [..free.Select(Item)],

			// One that is used already isn't in this list, because it would get another name.
			Listen = find is null ? null : (live, control) => find(live, control) is { Line: { } line, Group: var group } && !IsKnown(line)
				? Item((group, line)) with { Live = (group.Id, line) }
				: null,
		};

		PickerItem Item((ControlGroup Group, ControlLine Line) entry) => new()
		{
			Text = entry.Line.Origin,
			Sub = name.Length > 0 && entry.Line.End.Rename is null ? $"{entry.Group.Name}, keeps its own name" : entry.Group.Name,
			Category = Category(entry.Line),
			Of = entry.Line.End,
			Choose = () => entry.Line.End.Rename is not { } rename ? done(new(entry.Line.Control!))
				: name.Length > 0 ? done(new(entry.Line.Control!, document => rename(document, name)))
				: Name(entry.Group.Name, entry.Line, rename, done),
		};
	}

	private static PickerPage Name(string device, ControlLine line, Func<ProfileDocument, string?, ProfileDocument> rename, Func<Picked<object>, PickerPage?> done) => new()
	{
		Title = $"Name for {device}, {line.Origin}",
		IsText = true,
		Create = typed =>
		[
			new()
			{
				Text = typed.Length > 0 ? $"Save as “{typed}”" : $"Keep the name “{line.Origin}”",
				IsNew = true,
				Choose = () => done(new(line.Control!, typed.Length > 0 ? document => rename(document, typed) : null)),
			},
		],
	};

	// Two routes of one mode can't move the same output axis, so the list says which ones are taken.
	private static string Category(ControlLine line) =>
		line is { Control: AxisTargetDto, IsOwn: true } ? "in use here" : IsAxis(line.Control!) ? "Axis" : "Button";
}
