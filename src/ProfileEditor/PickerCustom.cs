using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Lists the modifiers and steps from the user's own code and packages, and starts a new one.</summary>
public static class PickerCustom
{
	/// <summary>The types of one category, by name.</summary>
	public static IEnumerable<CustomSchema> Schemas(Workspace work, string category) => work.Kinds
		.Select(static kind => kind.Schema)
		.Where(schema => schema.Category == category)
		.OrderBy(CustomText.Name, StringComparer.CurrentCultureIgnoreCase);

	/// <param name="work">The profile.</param>
	/// <param name="category">One of <see cref="CustomCategories"/>.</param>
	/// <param name="done">Gets what was picked. Returns the next question or null.</param>
	public static IEnumerable<PickerItem> Items(Workspace work, string category, Func<CustomOffer, PickerPage?> done)
	{
		var group = category switch { CustomCategories.Modifier => "Custom modifiers", CustomCategories.Output => OutputsGroup, _ => "Custom actions" };
		foreach (var offer in CustomOffer.Of(Schemas(work, category)))
		{
			yield return new()
			{
				Text = offer.Text,
				Sub = offer.AboutInGroup,
				Category = category == CustomCategories.Output ? "Button" : "Custom",
				Group = group,
				Of = offer.Card,
				Choose = () => done(offer),
			};
		}

		if (CanCreate(work))
		{
			yield return new() { Text = NewText(category), IsNew = true, Group = group, Choose = () => New(work, category) };
		}
	}

	public static bool CanCreate(Workspace work) => work.Code is { Extensions: { Rows: not null, IsUnavailable: false } };

	private static string What(string category) => category switch
	{
		CustomCategories.Modifier => "modifier",
		CustomCategories.Source => "source",
		CustomCategories.Output or CustomCategories.ValueOutput => "output",
		_ => "action",
	};

	private const string OutputsGroup = "New, from extensions";

	public static string NewText(string category) => $"New custom {What(category)}…";

	/// <summary>The lines below the inputs of a picker: a new computed one, and new code for one.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="typed">The name for it, or empty.</param>
	/// <param name="accepts">Whether a control is a possible answer.</param>
	/// <param name="done">Gets the answer. Returns the next question or null.</param>
	/// <param name="refuse">Says why one of this type is no answer, see <see cref="PickerControls.InputOfRoute"/>.</param>
	public static ImmutableArray<PickerItem> NewInputs(Workspace work, string typed, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done, Func<CustomSchema, PickerRefusal?>? refuse = null)
	{
		// Some places can only read a real device.
		var takesAxis = accepts(new ComputedAxisSourceDto { Source = string.Empty });
		var takesButton = accepts(new ComputedButtonSourceDto { Source = string.Empty });
		if (!takesAxis && !takesButton)
		{
			return [];
		}

		var schemas = Schemas(work, CustomCategories.Source)
			.Where(schema => schema.Output switch { CustomOutputs.Axis => takesAxis, CustomOutputs.Button => takesButton, _ => false })
			.ToImmutableArray();
		return
		[
			..schemas.IsEmpty ? [] : new[]
			{
				new PickerItem
				{
					Text = $"New computed input{(typed.Length > 0 ? PickerControls.Quoted(typed) : "…")}", Sub = "worked out from other inputs", IsNew = true,
					Choose = () => NewInput(work, typed, schemas, done, refuse),
				},
			},
			..CanCreate(work) ? new[] { new PickerItem { Text = NewText(CustomCategories.Source), IsNew = true, Choose = () => New(work, CustomCategories.Source) } } : [],
		];
	}

	/// <summary>
	/// What extensions offer by name and the profile doesn't have yet, for a question about an input. There can be a hundred of these, so
	/// they only come up while somebody types.
	/// </summary>
	/// <param name="isDirect">The question is about a condition, which can read them without an entry in the profile.</param>
	/// <inheritdoc cref="NewInputs"/>
	public static ImmutableArray<PickerItem> NamedInputs(Workspace work, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done, Func<CustomSchema, PickerRefusal?>? refuse, bool isDirect = false)
	{
		var takesAxis = accepts(new ComputedAxisSourceDto { Source = string.Empty });
		var takesButton = accepts(new ComputedButtonSourceDto { Source = string.Empty });
		return
		[
			..CustomOffer.Of(Schemas(work, CustomCategories.Source).Where(schema => schema.Output switch { CustomOutputs.Axis => takesAxis, CustomOutputs.Button => takesButton, _ => false }), work.Document)
				.Where(offer => offer.Name is not null && ComputedInputs.IdOf(work.Document, offer) is null)
				.Select(offer => Directly(offer, InputItem(work, string.Empty, offer, done, refuse) with { Sub = offer.AboutInType, Group = "From extensions", OnlyFiltered = true, SaysGroup = false })),
		];

		PickerItem Directly(CustomOffer offer, PickerItem item) => !isDirect || DirectOffers.IdOf(work.Document, offer) is not { } id ? item : item with
		{
			// Those that the profile reads somewhere are listed like all its other inputs.
			Direct = id, OnlyFiltered = ComputedInputs.Find(work.Document, id) is null, Choose = () => done(DirectOffers.Pick(work.Document, offer)!),
		};
	}

	private static PickerItem InputItem(Workspace work, string name, CustomOffer offer, Func<Picked<object>, PickerPage?> done, Func<CustomSchema, PickerRefusal?>? refuse) => new()
	{
		Text = offer.Text,
		Sub = ComputedInputs.IdOf(work.Document, offer) is null ? offer.About : "in this profile already",
		// Whoever types "flight" or "virpil" means all of them.
		Words = offer is { Name: not null, Group: { } heading } ? [heading] : [],
		SaysGroup = offer.Name is not null,
		Category = offer.Schema.Output == CustomOutputs.Button ? "Button" : "Axis",
		Group = offer.Group ?? string.Empty,
		Refusal = refuse?.Invoke(offer.Schema),
		Of = offer.Card,
		Choose = () => done(ComputedInputs.New(work.Document, offer, name)),
	};

	private static PickerPage NewInput(Workspace work, string name, ImmutableArray<CustomSchema> schemas, Func<Picked<object>, PickerPage?> done, Func<CustomSchema, PickerRefusal?>? refuse = null) => new()
	{
		Title = name.Length > 0 ? $"What works out “{name}”?" : "What works out the new input?",
		Items =
		[
			..CustomOffer.Of(schemas, work.Document).Select(offer => InputItem(work, name, offer, done, refuse)),
		],
	};

	public static bool CanAddInput(Workspace work) => CanCreate(work) || Schemas(work, CustomCategories.Source).Any();

	/// <summary>A new computed input without a route, from the Inputs list.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="added">Gets its id.</param>
	public static PickerPage AddInput(Workspace work, Action<string> added)
	{
		string? id = null;
		var page = NewInput(work, string.Empty, [..Schemas(work, CustomCategories.Source)], picked =>
		{
			work.Edit(picked.Apply);
			added(id = ComputedInputs.IdIn(picked.Value)!);
			return null;
		});
		return page with { Next = () => FirstDevice(work, id), Items = [..page.Items, ..CanCreate(work) ? new[] { new PickerItem { Text = NewText(CustomCategories.Source), IsNew = true, Choose = () => New(work, CustomCategories.Source) } } : []] };
	}

	private static ImmutableArray<CustomSchema> StateSchemas(Workspace work) => [..Schemas(work, CustomCategories.Source).Where(static schema => schema.Output == CustomOutputs.Button)];

	public static bool CanAddState(Workspace work) => !StateSchemas(work).IsEmpty;

	/// <summary>A new button of an extension, from the States tab.</summary>
	/// <inheritdoc cref="AddInput"/>
	public static PickerPage AddState(Workspace work, Action<string> added) => AddState(work, added, StateSchemas(work), "Which state?", []);

	/// <summary>The same for one extension, with a last line for everything that it reports.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="added">Gets the id of the state.</param>
	/// <param name="package">The extension. Null for own code of the profile.</param>
	/// <param name="go">Goes to that list.</param>
	public static PickerPage AddState(Workspace work, Action<string> added, string? package, Action<Place> go) => AddState(work, added, StateSchemas(work, package),
		package is null ? "Which state of your own code?" : $"Which state of {ReportedThings.NameOf(work.Kinds, package)}?",
	[
		..ReportedThings.Names(work).Where(entry => package is not null && ProfileIds.Comparer.Equals(entry.Package, package)).Select(entry => new PickerItem
		{
			Text = $"Show everything {entry.Name} reports now…", IsNew = true, IsPinned = true,
			Choose = () =>
			{
				go(ReportedThings.PlaceOf(work, entry.Group));
				return null;
			},
		}),
	]);

	private static PickerPage AddState(Workspace work, Action<string> added, ImmutableArray<CustomSchema> schemas, string title, ImmutableArray<PickerItem> others)
	{
		string? id = null;
		return new()
		{
			Title = title,
			Items = [..StateItems(work, made => added(id = made), schemas).Select(static state => state.Item), ..others],
			Next = () => FirstDevice(work, id),
		};
	}

	/// <summary>A line for each state that an extension offers.</summary>
	/// <inheritdoc cref="AddState(Workspace, Action{string}, string, Action{Place})"/>
	public static IEnumerable<(CustomOffer Offer, PickerItem Item)> StateItems(Workspace work, Action<string> added, string? package) => StateItems(work, added, StateSchemas(work, package));

	private static IEnumerable<(CustomOffer Offer, PickerItem Item)> StateItems(Workspace work, Action<string> added, ImmutableArray<CustomSchema> schemas) => CustomOffer.Of(schemas, work.Document).Select(offer => (offer, InputItem(work, string.Empty, offer, picked =>
	{
		work.Edit(picked.Apply);
		added(ComputedInputs.IdIn(picked.Value)!);
		return null;
	}, refuse: null) with { Category = string.Empty }));

	private static ImmutableArray<CustomSchema> StateSchemas(Workspace work, string? package) =>
		[..StateSchemas(work).Where(schema => package is null ? schema.Package is null : schema.Package is { } own && ProfileIds.Comparer.Equals(own, package))];

	/// <summary>The extensions that offer states, each with its name. Own code of the profile has no package and comes last.</summary>
	public static ImmutableArray<(string? Package, string Name)> StateExtensions(Workspace work) =>
	[
		..StateSchemas(work).GroupBy(static schema => schema.Package, ProfileIds.Comparer)
			.Select(group => (Package: group.Key, Name: group.Key is { } package ? ReportedThings.NameOf(work.Kinds, package) : "Your own code"))
			.OrderBy(static entry => entry.Package is null).ThenBy(static entry => entry.Name, StringComparer.CurrentCultureIgnoreCase),
	];

	/// <summary>The field of the device that a new computed input still needs. Null if it needs none.</summary>
	internal static string? FirstDevice(Workspace work, string? id) => ComputedInputs.Find(work.Document, id) is { } source
		? FirstDevice(ComputedInputs.Schema(work.Kinds, source), source.Settings, $"{ComputedInputs.Path(id!)}.settings")
		: null;

	private static string? FirstDevice(CustomSchema? schema, JsonObject values, string path) =>
		schema?.Properties.OrEmpty().FirstOrDefault(setting => setting is { Value: CustomValueKinds.InputDevice, Required: true, List: false } && !values.ContainsKey(setting.Name)) is { } device
			? CustomText.FieldId($"{path}.{device.Name}")
			: null;

	/// <summary>Whether there is a type of output that shows a value, such as a light.</summary>
	public static bool CanAddOutput(Workspace work) => CanCreate(work) || Schemas(work, CustomCategories.ValueOutput).Any();

	/// <summary>A new output that shows a value, from the Outputs tab.</summary>
	/// <inheritdoc cref="AddInput"/>
	public static PickerPage AddOutput(Workspace work, Action<string> added)
	{
		string? made = null;
		return AddOutput(work, added, id => { made = id; }) with
		{
			Next = () => work.Document.ValueOutputs?.FirstOrDefault(output => output.Id == made) is { } output
				? FirstDevice(work.Kinds.Find(output.Type, output.Package)?.Schema, output.Values, $"{ValueOutputEdits.Path(work.Document, output.Id)}.values")
				: null,
		};
	}

	private static PickerPage AddOutput(Workspace work, Action<string> added, Action<string> made) => new()
	{
		Title = "Which output?",
		Items =
		[
			..CustomOffer.Of(Schemas(work, CustomCategories.ValueOutput)).Select(offer => new PickerItem
			{
				Text = offer.Text, Sub = offer.About, SaysGroup = offer.Name is not null, Group = offer.Group ?? string.Empty, Of = offer.Card,
				Choose = () =>
				{
					var id = ModeEdits.NewId(work.Document, "vo");
					work.EndStep();
					work.Edit(document => ValueOutputEdits.Add(document, offer, id));
					made(id);
					added(id);
					return null;
				},
			}),
			..CanCreate(work) ? new[] { new PickerItem { Text = NewText(CustomCategories.ValueOutput), IsNew = true, Choose = () => New(work, CustomCategories.ValueOutput) } } : [],
		],
	};

	/// <summary>Asks which code the new one goes into, or for the id of a new extension, and then for its name.</summary>
	public static PickerPage New(Workspace work, string category) => ExtensionPages.NewType(work, What(category), category);

	/// <summary>The same for a state, which is always a button.</summary>
	public static PickerPage NewState(Workspace work) => ExtensionPages.NewType(work, What(CustomCategories.Source), CustomCategories.Source, CustomOutputs.Button);

	/// <summary>Asks for a modifier as the setting of a custom type.</summary>
	public static PickerPage Modifier(Workspace work, string title, Func<ModifierDto, bool> accepts, Action<ModifierDto> done)
	{
		var document = work.Document;
		var own = new CurveDto();
		return new()
		{
			Title = title,
			Items =
			[
				..accepts(own) ? new[] { new PickerItem { Text = "Own curve", Sub = "only for this setting", Category = "Curve", Group = "Curves", Choose = () => Done(own) } } : [],
				..(document.Curves ?? ImmutableSortedDictionary<string, ModifierDto>.Empty)
					// A shared entry fits if what it leads to fits.
					.Where(entry => accepts(entry.Value))
					.Select(entry => new PickerItem
					{
						Text = SharedModifiers.Name(document, entry.Value), Sub = "shared", Category = "Curve", Group = "Curves",
						Of = new CardSubject.Modifier(entry.Key),
						Choose = () => Done(new CurveReferenceDto { Curve = entry.Key }),
					})
					.OrderBy(static item => item.Text, StringComparer.CurrentCultureIgnoreCase),
				..Items(work, CustomCategories.Modifier, offer => Done(NewModifier(document, offer))).Where(item => item.IsNew || accepts(new CustomModifierDto { Type = string.Empty, Values = [] })),
			],
		};

		PickerPage? Done(ModifierDto modifier)
		{
			done(modifier);
			return null;
		}
	}

	/// <summary>With nothing set. The form then says what it needs.</summary>
	public static CustomModifierDto NewModifier(CustomSchema schema) => new() { Type = schema.Type, Package = schema.Package, Values = new JsonObject() };

	private static CustomModifierDto NewModifier(ProfileDocument document, CustomOffer offer) => new() { Type = offer.Schema.Type, Package = offer.Schema.Package, Values = offer.NewValues(document) };

	public static CustomButtonTargetDto NewOutput(ProfileDocument document, CustomOffer offer) => new() { Type = offer.Schema.Type, Package = offer.Schema.Package, Values = offer.NewValues(document) };

	public static CustomButtonTargetDto NewOutput(CustomSchema schema) => new() { Type = schema.Type, Package = schema.Package, Values = new JsonObject() };

	public static CustomActionDto NewAction(ProfileDocument document, CustomOffer offer) => new() { Type = offer.Schema.Type, Package = offer.Schema.Package, Values = offer.NewValues(document) };
}
