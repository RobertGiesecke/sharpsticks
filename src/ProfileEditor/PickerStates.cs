using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What makes a new state: the buttons of the States tab, those of an axis or a button, and the search.</summary>
public static class PickerStates
{
	/// <summary>How far the mouse has moved is no position, so no zone of it can be shown.</summary>
	public static bool IsAxis(object control) => control is AxisSourceDto and not MouseAxisSourceDto;

	/// <summary>Whether the control can have a state of its own.</summary>
	public static bool CanHave(object? control) => control is not null && (IsAxis(control) || control is ButtonSourceDto);

	private const string KindsGroup = "Kinds", FoundGroup = "Add at once", ProgramIs = "it runs, or it is in front";

	/// <summary>
	/// Asks what makes a new state true: first the kinds, and while somebody types or uses a control, also the state itself. Each kind then
	/// asks for the rest in the same window.
	/// </summary>
	/// <param name="work">The profile.</param>
	/// <param name="commands">Knows the programs that run. Null: only those of the profile are offered.</param>
	/// <param name="done">Gets the id of the state.</param>
	/// <param name="go">Shows everything that an extension reports.</param>
	public static PickerPage New(Workspace work, StartCommands? commands, Action<string> done, Action<Place> go)
	{
		string? id = null;
		void added(string made) => done(id = made);

		ImmutableArray<ListedProgram> programs = [];
		_ = LoadAsync();
		var (zone, button) = (AddZone(work, added), AddButton(work, added));
		var value = HasValues(work) ? AddValueZone(work, added) : null;
		var extensions = PickerCustom.StateExtensions(work);
		return new()
		{
			Title = "What makes it true?",
			IsReturnedTo = true, Heading = KindsGroup,
			Next = () => PickerCustom.FirstDevice(work, id),
			Items =
			[
				Kind("Axis zone…", "an axis is inside a range", () => zone),
				..value is null ? [] : new[] { Kind("Value zone…", "a number is between two others", () => value) },
				Kind("Button…", "switched by each press, or true while it is held", () => button),
				Kind("Program…", ProgramIs, () => Program(work, commands, added)),
				Kind("Custom expression…", "states, buttons, values and axes together", () => AddExpression(work, added)),
				..extensions.Select(extension => Kind($"{extension.Name}…", "what it reports", () => PickerCustom.AddState(work, added, extension.Package, go))),
				..PickerCustom.CanCreate(work)
					? new[] { Kind(PickerCustom.NewText(CustomCategories.Source), "worked out by your own C# code", () => PickerCustom.NewState(work)) with { IsNew = true } }
					: [],
				..extensions.SelectMany(extension => PickerCustom.StateItems(work, added, extension.Package)
					.Select(state => state.Item with { Sub = string.Join(", ", ((string?[])[state.Offer.Device is null ? null : state.Offer.Group, extension.Name, state.Item.Sub]).Where(static part => part is { Length: > 0 })), Group = FoundGroup, OnlyFiltered = true, SaysGroup = false })),
				..zone.Items.Where(static item => item.Refusal is null).Select(OfAxis),
				..(value?.Items ?? []).Where(static item => item.Refusal is null).Select(OfAxis),
				..button.Items.Select(OfButton).OfType<PickerItem>(),
			],
			Listen = (live, control) => zone.Listen!(live, control) is { } axis ? OfAxis(axis) : button.Listen!(live, control) is { } pressed ? OfButton(pressed) : null,
			Hear = (list, heard) => zone.Hear!(list, heard) is { } axis ? OfAxis(axis) : button.Hear!(list, heard) is { } pressed ? OfButton(pressed) : null,
			Hears = [..zone.Hears, ..button.Hears],
			Create = typed => typed.Length < 2 ? [] :
			[
				..Programs(work, programs).Where(name => name.Contains(typed, StringComparison.OrdinalIgnoreCase)).Take(8)
					.Concat(typed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? [typed] : [])
					.Distinct(StringComparer.OrdinalIgnoreCase)
					.Select(name => OfProgram(work, name, added) with { Text = $"Program {name}", Sub = ProgramIs, IsNew = true, IsTyped = true }),
			],
		};

		async Task LoadAsync() => programs = commands is null ? [] : await commands.Programs();

		static PickerItem Kind(string name, string about, Func<PickerPage?> next) => new() { Text = name, Sub = about, Group = KindsGroup, Choose = next };

		static PickerItem OfAxis(PickerItem item) => item with { Text = $"Zone on {item.Text}", Category = string.Empty, Group = FoundGroup, OnlyFiltered = true, SaysGroup = false };

		// What another state or extension works out has its own line, or is in the list already.
		static PickerItem? OfButton(PickerItem item) => item.Mark is not { } mark || mark.Line.Control is ComputedButtonSourceDto
			? null
			: item with { Text = $"{item.Text} as a state", Category = string.Empty, Group = FoundGroup, OnlyFiltered = true, SaysGroup = false };
	}

	/// <summary>Those of the profile first, then those that run or that other profiles name.</summary>
	private static IEnumerable<string> Programs(Workspace work, ImmutableArray<ListedProgram> listed) =>
		[..(work.Document.Activation?.Programs).OrEmpty().Concat(listed.Select(static program => program.Name)).Distinct(StringComparer.OrdinalIgnoreCase)];

	private static PickerItem OfProgram(Workspace work, string name, Action<string> added) => new()
	{
		Text = name,
		Sub = (work.Document.Activation?.Programs).OrEmpty().Contains(name, StringComparer.OrdinalIgnoreCase) ? "this profile is for it" : string.Empty,
		Choose = () =>
		{
			added(Add(work, document => States.AddProgram(document, name)));
			return null;
		},
	};

	/// <summary>Asks for the program of a new state.</summary>
	private static PickerPage Program(Workspace work, StartCommands? commands, Action<string> added)
	{
		ImmutableArray<string> own = (work.Document.Activation?.Programs).OrEmpty();
		return new()
		{
			Title = "Which program? Choose one or type its file name",
			Hint = "Type the file name of the program, such as Game.exe",
			Items = [..own.Select(name => OfProgram(work, name, added))],
			SearchName = "Running or used before",
			Search = async typed =>
			{
				var listed = commands is null ? [] : await commands.Programs();
				return new([..listed.Where(program => !own.Contains(program.Name, StringComparer.OrdinalIgnoreCase) && program.Name.Contains(typed, StringComparison.OrdinalIgnoreCase))
					.Select(program => OfProgram(work, program.Name, added) with { Sub = program.IsRunning ? "running" : "used before" })]);
			},
			Create = typed => StartText.Program(typed) is { Length: > 0 } name && !own.Contains(name, StringComparer.OrdinalIgnoreCase)
				? [OfProgram(work, name, added) with { Text = $"Use {name}", IsNew = true, IsTyped = true }]
				: [],
		};
	}

	/// <summary>Asks for the axis of a new zone.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="added">Gets the id of the state.</param>
	public static PickerPage AddZone(Workspace work, Action<string> added) => PickerControls.Input(work, "Axis for the zone", IsAxis, picked =>
	{
		added(Add(work, document => States.AddZone(picked.Apply(document), (AxisSourceDto)picked.Value)));
		return null;
	});

	/// <summary>There are values in the profile, or an extension has some.</summary>
	public static bool HasValues(Workspace work) => PickerCustom.Schemas(work, CustomCategories.Source).Any(static schema => schema.Output == CustomOutputs.Value);

	/// <summary>Asks for the value of a new zone.</summary>
	/// <inheritdoc cref="AddZone"/>
	public static PickerPage AddValueZone(Workspace work, Action<string> added) => Value(work, picked =>
	{
		added(Add(work, document =>
		{
			document = picked.Apply(document);
			return States.AddZone(document, (AxisSourceDto)picked.Value, ComputedInputs.NumberOf(document, work.Kinds, picked.Value) ?? new());
		}));
		return null;
	});

	private static PickerPage Value(Workspace work, Func<Picked<object>, PickerPage?> done) =>
		PickerControls.InputBut(work, "Value for the zone", static control => control is ComputedAxisSourceDto, done, static _ => null, static _ => null, numbers: NumberKinds.Values);

	/// <summary>Asks for the button that switches a new state.</summary>
	/// <inheritdoc cref="AddZone"/>
	public static PickerPage AddButton(Workspace work, Action<string> added) => PickerControls.Input(work, "Button for the state", PickerControls.IsButton, picked =>
	{
		added(Add(work, document => States.AddButton(picked.Apply(document), (ButtonSourceDto)picked.Value)));
		return null;
	});

	/// <summary>Asks for the first part of a new expression.</summary>
	/// <inheritdoc cref="AddZone"/>
	public static PickerPage AddExpression(Workspace work, Action<string> added) => PickerExpressions.Part(work, "Choose the first part. You can add more afterwards.", self: null, (input, prepare) =>
		added(Add(work, document => States.AddExpression(prepare?.Invoke(document) ?? document, ExpressionTree.Around(ExpressionTree.PartOf(input, ComputedInputs.NumberOf(work, input)))))));

	public static string AddProgram(Workspace work) => Add(work, States.AddProgram);

	/// <summary>A zone on this axis or value, or a state of this button, or the one that is there already. Nobody asked for the zone to be listed.</summary>
	public static string AddFor(Workspace work, object control) =>
		Add(work, document => control is AxisSourceDto axis ? States.AddZone(document, axis, ComputedInputs.NumberOf(work, axis), isListed: false) : States.AddButton(document, (ButtonSourceDto)control));

	/// <summary>Another axis, value or button for a state that is there.</summary>
	public static PickerPage ChangeInput(Workspace work, string id)
	{
		if (States.Find(work.Document, id)?.Type == BuiltInSources.ValueZone)
		{
			return Value(work, picked =>
			{
				work.Edit(document => States.WithInput(picked.Apply(document), id, picked.Value, work.Kinds));
				return null;
			}) with { InUse = InUse() };
		}

		var isZone = States.Find(work.Document, id)?.Type == BuiltInSources.AxisZone;
		return PickerControls.Input(work, isZone ? "Axis for the zone" : "Button for the state",
			control => (isZone ? IsAxis(control) : PickerControls.IsButton(control)) && !ProfileIds.Comparer.Equals(ComputedInputs.IdIn(control), id),
			picked =>
			{
				work.Edit(document => States.WithInput(picked.Apply(document), id, picked.Value, work.Kinds));
				return null;
			}) with { InUse = InUse() };

		Func<PickerItem, bool>? InUse() => States.Find(work.Document, id) is { } state ? PickerExpressions.InUse(work.Document, (object?)BuiltInSources.AxisIn(state) ?? BuiltInSources.ButtonIn(state)) : null;
	}

	/// <summary>Where the page shows a state: in the States tab, or on the bar of its axis or value if it is a zone that isn't listed.</summary>
	public static Place PlaceOf(Workspace work, string id)
	{
		var place = new Place { Profile = work.ProfileId, Mode = work.Layer.Id, Tab = EditorTab.Inputs, Group = States.Group, Origin = ComputedInputs.Origin(id) };
		// What is read directly has no details that could show the bar.
		return States.Find(work.Document, id) is { IsListed: false } zone && BuiltInSources.AxisIn(zone) is { } axis && !DirectSources.IsDirect(ComputedInputs.IdIn(axis))
		       && ControlsModel.Find(work, new RouteText(work.Document).Source(axis)) is { } spot
			? place with { Group = spot.Group, Origin = spot.Origin, Zone = place.Origin }
			: place;
	}

	internal static string Add(Workspace work, Func<ProfileDocument, (ProfileDocument Document, string Id)> add)
	{
		var id = string.Empty;
		work.EndStep();
		work.Edit(document =>
		{
			(document, id) = add(document);
			return document;
		});
		return id;
	}
}
