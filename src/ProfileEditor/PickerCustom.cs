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
	/// <param name="done">Gets the type. Returns the next question or null.</param>
	public static IEnumerable<PickerItem> Items(Workspace work, string category, Func<CustomSchema, PickerPage?> done)
	{
		var group = category switch { CustomCategories.Modifier => "Custom modifiers", CustomCategories.Output => OutputsGroup, _ => "Custom actions" };
		foreach (var schema in Schemas(work, category))
		{
			yield return new()
			{
				Text = CustomText.Name(schema),
				Sub = About(schema),
				Category = category == CustomCategories.Output ? "Button" : "Custom",
				Group = group,
				Of = new CardSubject.Custom(schema.Type, schema.Package),
				Choose = () => done(schema),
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
		CustomCategories.Output => "output",
		_ => "action",
	};

	private const string OutputsGroup = "New, from extensions";

	public static string NewText(string category) => $"New custom {What(category)}…";

	/// <summary>The lines below the inputs of a picker: a new computed one, and new code for one.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="typed">The name for it, or empty.</param>
	/// <param name="accepts">Whether a control is a possible answer.</param>
	/// <param name="done">Gets the answer. Returns the next question or null.</param>
	/// <param name="isOfRoute">It is for a route or a macro, see <see cref="CustomSchema.ChoosesOnly"/>.</param>
	public static ImmutableArray<PickerItem> NewInputs(Workspace work, string typed, Func<object, bool> accepts, Func<Picked<object>, PickerPage?> done, bool isOfRoute = false)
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
					Choose = () => NewInput(work, typed, schemas, done, isOfRoute),
				},
			},
			..CanCreate(work) ? new[] { new PickerItem { Text = NewText(CustomCategories.Source), IsNew = true, Choose = () => New(work, CustomCategories.Source) } } : [],
		];
	}

	private static PickerPage NewInput(Workspace work, string name, ImmutableArray<CustomSchema> schemas, Func<Picked<object>, PickerPage?> done, bool isOfRoute = false) => new()
	{
		Title = name.Length > 0 ? $"What works out “{name}”?" : "What works out the new input?",
		Items =
		[
			..schemas.Select(schema => new PickerItem
			{
				Text = CustomText.Name(schema),
				Sub = About(schema),
				Category = schema.Output == CustomOutputs.Button ? "Button" : "Axis",
				Refusal = isOfRoute && schema.ChoosesOnly ? OutsideInputs.MayOnlyChoose : null,
				Of = new CardSubject.Custom(schema.Type, schema.Package),
				Choose = () => done(ComputedInputs.New(work.Document, schema, name)),
			}),
		],
	};

	public static bool CanAddInput(Workspace work) => CanCreate(work) || Schemas(work, CustomCategories.Source).Any();

	/// <summary>A new computed input without a route, from the Inputs list.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="added">Gets its id.</param>
	public static PickerPage AddInput(Workspace work, Action<string> added)
	{
		var page = NewInput(work, string.Empty, [..Schemas(work, CustomCategories.Source)], picked =>
		{
			work.Edit(picked.Apply);
			added(ComputedInputs.IdIn(picked.Value)!);
			return null;
		});
		return page with { Items = [..page.Items, ..CanCreate(work) ? new[] { new PickerItem { Text = NewText(CustomCategories.Source), IsNew = true, Choose = () => New(work, CustomCategories.Source) } } : []] };
	}

	private static ImmutableArray<CustomSchema> StateSchemas(Workspace work) => [..Schemas(work, CustomCategories.Source).Where(static schema => schema.Output == CustomOutputs.Button)];

	public static bool CanAddState(Workspace work) => !StateSchemas(work).IsEmpty;

	/// <summary>A new button of an extension, from the States tab.</summary>
	/// <inheritdoc cref="AddInput"/>
	public static PickerPage AddState(Workspace work, Action<string> added) => NewInput(work, string.Empty, StateSchemas(work), picked =>
	{
		work.Edit(picked.Apply);
		added(ComputedInputs.IdIn(picked.Value)!);
		return null;
	}) with { Title = "Which state?" };

	private static string About(CustomSchema schema) =>
		schema.Description is { Length: > 0 } description ? $"{CustomText.Origin(schema)}. {description}" : CustomText.Origin(schema);

	/// <summary>Asks which code the new one goes into, or for the id of a new extension, and then for its name.</summary>
	public static PickerPage New(Workspace work, string category) => ExtensionPages.NewType(work, What(category), category);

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
				..Items(work, CustomCategories.Modifier, schema => Done(NewModifier(schema))).Where(item => item.IsNew || accepts(new CustomModifierDto { Type = string.Empty, Values = [] })),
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

	public static CustomButtonTargetDto NewOutput(CustomSchema schema) => new() { Type = schema.Type, Package = schema.Package, Values = new JsonObject() };

	public static CustomActionDto NewAction(CustomSchema schema) => new() { Type = schema.Type, Package = schema.Package, Values = new JsonObject() };
}
