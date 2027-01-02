using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Something that has a card. It only names the thing: what the card says is worked out when it opens.</summary>
public abstract record CardSubject
{
	/// <summary>An input or output, or each part of a name that is made of several.</summary>
	public sealed record Control(Endpoint End) : CardSubject;

	/// <summary>A control that the device reports as several inputs.</summary>
	/// <param name="Alias">The device in the profile.</param>
	/// <param name="Id">A key of its groups.</param>
	public sealed record Group(string Alias, string Id) : CardSubject;

	/// <summary>A light on the picture of a device, or another output there. The profile needn't have it.</summary>
	/// <param name="Alias">The device in the profile.</param>
	public sealed record Light(string Alias, PictureLight Shown) : CardSubject;

	/// <param name="Key">Its line in the Devices tab.</param>
	public sealed record Device(string Key) : CardSubject;

	/// <summary>The device that an input or output belongs to.</summary>
	public sealed record DeviceOf(Endpoint End) : CardSubject;

	/// <summary>The modifier of a route or of one side of its blend, or a shared one.</summary>
	/// <param name="SharedId">The entry of the profile's shared modifiers. Null for one that belongs to the route.</param>
	/// <param name="RouteId">Null if it isn't about a route.</param>
	public sealed record Modifier(string? SharedId, string? RouteId = null, ModifierPart Part = ModifierPart.Whole) : CardSubject
	{
		/// <summary>Which of the modifiers of the route, see <see cref="ModifierSlots"/>.</summary>
		public string Slot { get; init; } = string.Empty;
	}

	public sealed record Mode(string Id) : CardSubject;

	/// <summary>A type of the user's own code or of a package.</summary>
	public sealed record Custom(string Type, string? Package) : CardSubject;

	/// <summary>What such a type offers by name, see <see cref="CustomOffer"/>.</summary>
	public sealed record Offer(string Type, string? Package, string Name, string? Heading) : CardSubject;

	/// <summary>A package with such types, also one that the profile doesn't use.</summary>
	public sealed record PackageOf(string Id) : CardSubject;

	/// <summary>An extension that could be added.</summary>
	/// <param name="Version">What the row says of its version.</param>
	/// <param name="For">The devices and games that it is for. Empty if it says nothing about that.</param>
	public sealed record Found(SuggestedPackage Package, string Version, string For) : CardSubject;

	/// <summary>Null for what has no place in the lists, so that it stays plain text.</summary>
	public static implicit operator CardSubject?(Endpoint? end) => end?.Links.Any() == true ? new Control(end) : null;

	/// <summary>A branch in the list of them.</summary>
	/// <param name="Runs">It is the one that runs, or would.</param>
	public sealed record Branch(ListedBranch Listed, bool Runs, bool IsShown) : CardSubject;

	/// <summary>A program that profiles start with. It says what is known of it itself: no document has it.</summary>
	/// <param name="Profiles">The names of the profiles that start with it, as one text.</param>
	public sealed record Program(string Name, bool IsRunning, string Profiles) : CardSubject;

	/// <summary>Which of two profiles goes first, a setting of the app.</summary>
	/// <param name="First">The name of the profile that goes first.</param>
	/// <param name="Second">The name of the other one.</param>
	/// <param name="Programs">The programs that both start with, as one text. Empty if none now.</param>
	public sealed record Order(string First, string Second, string Programs) : CardSubject;

	/// <summary>A value that follows others: which there are, and which one counts.</summary>
	public sealed record Shared(SharedValue Value) : CardSubject;

	/// <summary>Who follows settings that are set once.</summary>
	/// <param name="NamedId">Only those that use these named settings.</param>
	public sealed record FollowersOf(CustomSchema Type, string? NamedId) : CardSubject;

	/// <summary>The device that a control belongs to. Computed inputs have none.</summary>
	public static CardSubject? OfDevice(Endpoint? end) => end is { Control: not null } ? new DeviceOf(end) : null;

	/// <summary>What is at a place: the selected thing, or else the mode. Null for a place in another profile.</summary>
	public static CardSubject? OfPlace(Workspace work, Place place)
	{
		if (!ProfileIds.Comparer.Equals(place.Profile, work.ProfileId))
		{
			return null;
		}

		switch (place.Tab)
		{
			case EditorTab.Routes when place.Route is { } id:
				return work.Document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route
					? Endpoint.Join(new RouteText(work.Document).Outputs(route), ", ")
					: null;
			case EditorTab.Routes:
				return new Mode(place.Mode);
			case EditorTab.Inputs or EditorTab.Outputs:
				return (place.Tab == EditorTab.Outputs ? ControlsModel.Outputs(work) : ReportedThings.WithInputs(work))
					.FirstOrDefault(group => group.Id == place.Group)?.Listed.FirstOrDefault(line => line.Is(place.Origin))?.End;
			case EditorTab.Modifiers:
				return place.Modifier is { } modifier ? new Modifier(modifier) : null;
			case EditorTab.Devices:
				return place.Device is { } key ? new Device(key) : null;
			default:
				return null;
		}
	}

	/// <summary>What a step of a macro or of a mode acts on.</summary>
	public static CardSubject? OfStep(RouteText text, MacroActionDto action) => action switch
	{
		ActivateLayerDto enter => new Mode(enter.Layer),
		DeactivateLayerDto leave => new Mode(leave.Layer),
		CustomActionDto custom => new Custom(custom.Type, custom.Package),
		_ => text.Target(action),
	};
}

/// <summary>Which field gets the cursor after a card has led somewhere.</summary>
public enum CardField
{
	None,
	ControlName,
	Modifier,
	SharedName,
	SideName,
	ModeName,
	RouteName,
}

/// <summary>Where a line of a card leads.</summary>
public sealed record CardStep(Place Place, CardField Field = CardField.None)
{
	/// <summary>Everything in the list that the profile uses, so that all the uses are there.</summary>
	public bool ShowsUsed { get; init; }

	/// <summary>Settings there that are set once, which are opened.</summary>
	public DefaultsStep? Defaults { get; init; }
}

/// <summary>One fact, such as "Device: Left stick".</summary>
public sealed record CardLine(string Label, string Text)
{
	/// <summary>A CSS class for the text.</summary>
	public string? Tone { get; init; }

	public CardStep? Go { get; init; }

	/// <summary>Shown beside the card while the line is pointed at.</summary>
	public CardSubject? More { get; init; }

	/// <summary><see cref="Text"/> in pieces, if there are links in it. Otherwise empty.</summary>
	public ImmutableArray<CardWord> Words { get; init; } = [];
}

/// <summary>A piece of a line. One with a place is a link to it.</summary>
public sealed record CardWord(string Text, CardStep? Go = null, CardSubject? More = null)
{
	/// <summary>In gray, for what is only said beside the rest.</summary>
	public bool IsAside { get; init; }
}

/// <summary>A place where the thing is used.</summary>
public sealed record CardUse(string Id, string Text, CardStep Go, CardSubject? More)
{
	/// <summary>The text with what it leaves out, such as the other outputs behind "+1". Null if it leaves nothing out.</summary>
	public string? Tip { get; init; }

	/// <inheritdoc cref="ControlUse.Way"/>
	public NameWay? Way { get; init; }
}

/// <summary>One part of the control that an input belongs to.</summary>
/// <param name="Hardware">What the device calls it.</param>
/// <param name="IsHere">The card is about this one.</param>
/// <param name="Go">To its line in the list of inputs.</param>
public sealed record CardPiece(GroupPart Part, string Hardware, bool IsHere, CardStep Go);

/// <summary>All of the control that an input belongs to.</summary>
/// <param name="Alias">Its device in the profile.</param>
/// <param name="Id">A key of the device's groups.</param>
public sealed record CardWhole(string Alias, string Id, string Name, ImmutableArray<CardPiece> Pieces);

/// <summary>Where the value of a thing comes from.</summary>
/// <param name="Control">An input, a state or a mode, as an expression has it.</param>
/// <param name="Thing">What an extension offers and the profile doesn't read.</param>
/// <param name="Output">An output with a value, which its rules decide.</param>
public sealed record CardNowOf(object? Control, ReportedThing? Thing = null, ValueOutputDto? Output = null);

/// <summary>Something that a card does.</summary>
/// <param name="Do">Returns where the page goes afterwards.</param>
public sealed record CardAction(string Text, Func<CardStep> Do);

/// <summary>What a card says about one thing, whatever kind it is.</summary>
public sealed record CardFacts
{
	/// <summary>More of the uses than these are behind "N more".</summary>
	public const int ShownUses = 5;

	public required string Name { get; init; }

	/// <summary>To the thing itself. Null if the page has no place for it.</summary>
	public CardStep? Go { get; init; }

	public ImmutableArray<CardLine> Lines { get; init; } = [];

	/// <summary>The lines are places with names of any length, so they share a column that is as wide as the longest needs.</summary>
	public bool HasLongLabels { get; init; }

	/// <summary>What says its value of now. Null for what has none.</summary>
	public CardNowOf? Now { get; init; }

	/// <summary>Null for what is no part of a control with several.</summary>
	public CardWhole? Whole { get; init; }

	/// <summary>A sentence or more about it, from the doc comment of a custom type.</summary>
	public string? About { get; init; }

	/// <summary>The line above the uses. Null if it has none to speak of.</summary>
	public string? UsesTitle { get; init; }

	public ImmutableArray<CardUse> Uses { get; init; } = [];

	/// <summary>Where all the uses are listed. Null if nowhere.</summary>
	public CardStep? AllUses { get; init; }

	public CardStep? Rename { get; init; }

	/// <summary>What makes this thing out of one that the profile doesn't have.</summary>
	public CardAction? Add { get; init; }

	/// <summary>One for each part. Empty if there is nothing to say.</summary>
	public static ImmutableArray<CardFacts> Of(Workspace work, CardSubject subject) => subject switch
	{
		CardSubject.Control control => OncePerWhole([..control.End.Links.Select(end => end.Control is RouteDto route ? OfRoute(work, route.Id) : OfControl(work, end)).OfType<CardFacts>()]),
		CardSubject.Group group => One(OfGroup(work, group)),
		CardSubject.Light light => One(OfLight(work, light)),
		CardSubject.DeviceOf { End: var end } => ControlsModel.Find(work, end) is { } spot && KeyOf(spot) is { } key ? One(OfDevice(work, key)) : [],
		CardSubject.Device device => One(OfDevice(work, device.Key)),
		CardSubject.Modifier modifier => One(OfModifier(work, modifier)),
		CardSubject.Mode mode => One(OfMode(work, mode.Id)),
		CardSubject.Custom custom => One(OfCustom(work, custom.Type, custom.Package)),
		CardSubject.Offer offer => One(OfOffer(work, offer)),
		CardSubject.PackageOf package => One(OfPackage(work, package.Id)),
		CardSubject.Found found => One(OfFound(found)),
		CardSubject.Branch branch => One(OfBranch(branch)),
		CardSubject.Program program => One(OfProgram(program)),
		CardSubject.Order order => One(OfOrder(order)),
		CardSubject.Shared shared => [SharedSettingCards.Of(work, shared.Value)],
		CardSubject.FollowersOf followers => [SharedSettingCards.Of(work, followers.Type, followers.NamedId)],
		_ => [],
	};

	private static CardFacts? OfPackage(Workspace work, string id)
	{
		if (work.Code?.Extensions.Find(id) is not { } row)
		{
			return null;
		}

		var uses = ExtensionUses.Of(work.Document, row);
		return new()
		{
			Name = row.Id,
			Go = ToExtension(work, row.Id),
			Lines =
			[
				new("Kind", "Extension"),
				new("Version", row.VersionText),
				..row.OriginText.Length > 0 ? [new CardLine("From", row.OriginText)] : Array.Empty<CardLine>(),
				..row.StateText.Length > 0 ? [new CardLine("State", row.StateText) { Tone = row.StateTone }] : Array.Empty<CardLine>(),
			],
			UsesTitle = uses.IsEmpty ? "Not used in this profile." : $"In this profile, {ExtensionUses.Text(uses)}",
			Uses = ToUses(work, uses),
		};
	}

	private static CardFacts OfFound(CardSubject.Found found)
	{
		var package = found.Package;
		return new()
		{
			Name = package.Id,
			About = package.About,
			Lines =
			[
				new("Kind", "Extension"),
				..package.IsOwnCode ? [] : new[] { new CardLine("Made by", package.By.Length > 0 ? package.By : "It doesn’t say") },
				new("From", package.IsOwnCode ? "your own code" : package.IsLocal ? "a file on this PC" : "nuget.org"),
				new("Version", package.IsPreview ? $"{found.Version}, a preview" : found.Version),
				..found.For.Length > 0 ? [new CardLine("For", found.For)] : Array.Empty<CardLine>(),
			],
		};
	}

	private static ImmutableArray<CardUse> ToUses(Workspace work, ImmutableArray<CustomUse> uses) =>
	[
		..PlaceText.OfUses(work, uses).Where(static use => use.Place is not null).Select(static use => new CardUse(use.Text, use.Text, new(use.Place!), null)),
	];

	private static CardFacts OfProgram(CardSubject.Program program) => new()
	{
		Name = program.Name,
		Lines =
		[
			new("Kind", "Program"),
			new("Now", program.IsRunning ? "Running" : "Not running") { Tone = program.IsRunning ? "live" : null },
			..program.Profiles.Length > 0 ? [new CardLine("Starts", program.Profiles)] : Array.Empty<CardLine>(),
		],
	};

	private static CardFacts OfOrder(CardSubject.Order order) => new()
	{
		Name = $"{order.First} before {order.Second}",
		Lines =
		[
			new("Kind", "Which profile goes first"),
			new("Runs", order.First),
			new("Waits", order.Second),
			..order.Programs.Length > 0 ? [new CardLine("Both start with", order.Programs)] : Array.Empty<CardLine>(),
			new("Kept", "In the settings of SharpSticks, on this PC"),
		],
	};

	private static CardFacts OfBranch(CardSubject.Branch branch) => new()
	{
		Name = branch.Listed.Name,
		Lines =
		[
			new("Kind", "Branch"),
			..branch.Listed.StartedAt is { } started ? [new CardLine("Started", ProfileVersions.When(started.ToLocalTime(), DateTime.Now))] : Array.Empty<CardLine>(),
			new("Runs", branch.Runs ? "Yes, with Start or Apply" : "No"),
			..branch.IsShown ? [new CardLine("Shown", "In this window")] : Array.Empty<CardLine>(),
		],
	};

	/// <summary>Where a card's own link leads, without working out the rest of the card. Null if the page has no place for it.</summary>
	public static Place? PlaceOf(Workspace work, CardSubject subject) => subject switch
	{
		CardSubject.Control { End: var end } => end.Links.Select(link => link.Control is RouteDto route ? ToRoute(work, route) : ControlsModel.Find(work, link)?.In(work)).FirstOrDefault(),
		CardSubject.DeviceOf { End: var end } => ControlsModel.Find(work, end) is { } spot && KeyOf(spot) is { } key ? ToDevice(work, key).Place : null,
		CardSubject.Group group => ToDevice(work, PlaceText.DeviceKey(group.Alias)).Place,
		CardSubject.Light light => PictureLights.Find(work.Document, light.Alias, light.Shown, work.Kinds) is { } output ? PictureLights.PlaceOf(work, output.Id) : null,
		CardSubject.Device device => ToDevice(work, device.Key).Place,
		CardSubject.Modifier { RouteId: { } route } => new() { Profile = work.ProfileId, Mode = work.Layer.Id, Route = route },
		CardSubject.Modifier { SharedId: { } shared } => PlaceText.OfModifier(work, shared),
		CardSubject.Mode mode => ToMode(work, mode.Id).Place,
		CardSubject.PackageOf package => ToExtension(work, package.Id)?.Place,
		_ => null,
	};

	private static ImmutableArray<CardFacts> One(CardFacts? facts) => facts is null ? [] : [facts];

	/// <summary>The line of a control's device in the Devices tab.</summary>
	private static string? KeyOf(ControlSpot spot)
	{
		switch (spot.Group)
		{
			case ControlsModel.MouseGroup:
				return DevicesModel.MouseKey;
			case ControlsModel.KeyboardGroup:
				return DevicesModel.KeyboardKey;
			case ComputedInputs.Group or States.Group or ControlsModel.ExtensionsGroup:
				return null;
		}

		var id = spot.Group[(spot.Group.IndexOf('/') + 1)..];
		return spot.IsOutput ? PlaceText.OutputKey(id) : PlaceText.DeviceKey(id);
	}

	private static CardFacts? OfGroup(Workspace work, CardSubject.Group group)
	{
		if (DeviceOf(work, group.Alias) is not { } device || device.Groups?.ContainsKey(group.Id) != true)
		{
			return null;
		}

		var key = PlaceText.DeviceKey(group.Alias);
		var step = ToDevice(work, key);
		return new()
		{
			Name = InputNames.OfGroup(device, group.Id),
			Go = step,
			Lines = [new("Device", device.Name ?? group.Alias) { Go = step, More = new CardSubject.Device(key) }, ..LightsAt(work, group.Alias, null, group.Id)],
			Whole = WholeOf(work, group.Alias, device, group.Id, null),
		};
	}

	/// <summary>A light that the profile has is an output like the others.</summary>
	private static CardFacts? OfLight(Workspace work, CardSubject.Light light)
	{
		if (PictureLights.Find(work.Document, light.Alias, light.Shown, work.Kinds) is { } output)
		{
			return OfControl(work, ValueOutputEdits.End(work.Document, output));
		}

		var schema = work.Kinds.Find(light.Shown.Type, light.Shown.Package)?.Schema;
		return new()
		{
			Name = PictureLights.Name(work.Document, light.Shown, null),
			Lines = [From(work, light.Shown.Type, light.Shown.Package, schema), ..LinesOf(work, light.Alias, light.Shown, isNamed: false)],
			About = schema?.Description,
			UsesTitle = $"{ZoneLight.NotInProfile}.",
			Add = !PictureLights.CanAdd(light.Shown, work.Kinds) ? null : new(ZoneLight.AddIt, () => new(PictureLights.PlaceOf(work, PictureLights.AddTo(work, light.Alias, light.Shown)))),
		};
	}

	/// <summary>Which one it is, and where.</summary>
	/// <param name="isNamed">The title is a name of the user's. Without one it says already which light it is.</param>
	private static IEnumerable<CardLine> LinesOf(Workspace work, string alias, PictureLight light, bool isNamed)
	{
		var key = PlaceText.DeviceKey(alias);
		yield return new("Device", DeviceOf(work, alias)?.Name ?? alias) { Go = ToDevice(work, key), More = new CardSubject.Device(key) };
		if (isNamed)
		{
			yield return new("Output", PictureLights.Kind(work.Document, light));
		}

		if (PictureLights.PlaceOf(work.Document, alias, light) is { Names: { Length: > 0 } names } at)
		{
			yield return new(at.IsControl ? "At" : "On", names);
		}
	}

	/// <summary>The lights that are where an input is.</summary>
	/// <param name="device">Its id, in whatever case the list has it.</param>
	private static IEnumerable<CardLine> LightsAt(Workspace work, string device, DeviceInput? input, string? groupId) =>
		from alias in work.Document.Devices?.Keys.Where(key => ProfileIds.Comparer.Equals(key, device)) ?? []
		from light in PictureLights.LightsAt(work.Document, alias, input, groupId)
		let output = PictureLights.Find(work.Document, alias, light, work.Kinds)
		let name = PictureLights.Name(work.Document, light, output)
		select new CardLine("Light", output is null ? $"{name}, not in this profile" : name)
		{
			Go = output is null ? null : new(PictureLights.PlaceOf(work, output.Id)), More = new CardSubject.Light(alias, light),
		};

	private static DeviceDto? DeviceOf(Workspace work, string alias) => work.Document.Devices?.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, alias)).Value;

	private static CardWhole WholeOf(Workspace work, string alias, DeviceDto device, string id, string? here) => new(alias, id, InputNames.OfGroup(device, id),
	[
		..GroupParts.InOrder(device.Groups![id]).Where(static part => !part.Part.Inputs.IsEmpty).Select(part => new CardPiece(part.Kind, string.Join(", ", part.Part.Inputs.Select(InputNames.Hardware)), part.Kind.Key == here,
			new(new ControlSpot(false, ControlsModel.DeviceGroup(alias), InputNames.Word(part.Part.Inputs[0])).In(work)))),
	]);

	/// <summary>Several parts of one control in one card: the list of them stands below the last one, with each of them marked.</summary>
	private static ImmutableArray<CardFacts> OncePerWhole(ImmutableArray<CardFacts> facts) =>
	[
		..facts.Select(fact =>
		{
			if (fact.Whole is not { } whole)
			{
				return fact;
			}

			var same = facts.Where(other => other.Whole is { } its && its.Id == whole.Id && its.Alias == whole.Alias).ToList();
			return !ReferenceEquals(same[^1], fact) ? fact with { Whole = null }
				: fact with { Whole = whole with { Pieces = [..whole.Pieces.Select((piece, at) => piece with { IsHere = same.Exists(other => other.Whole!.Pieces[at].IsHere) })] } };
		}),
	];

	private static string ExtensionOf(Workspace work, CustomSchema schema) => schema.Package is { } package ? ReportedThings.NameOf(work.Kinds, package) : CustomText.Origin(schema);

	private static CardLine From(Workspace work, string type, string? package, CustomSchema? schema) =>
		schema is null ? new("From", CustomText.Needs(work, type, package)) { Tone = "bad" } : new("From", ExtensionOf(work, schema)) { Go = ToExtension(work, schema.Package) };

	private static CardFacts? OfControl(Workspace work, Endpoint end)
	{
		if (ControlsModel.Find(work, end) is not { } spot)
		{
			return null;
		}

		var document = work.Document;
		var key = KeyOf(spot);
		var id = key is null ? null : spot.Group[(spot.Group.IndexOf('/') + 1)..];
		var hardware = spot.Origin;
		var (name, device) = (end.Name, end.Group);
		string? about = null;
		CardLine? from = null, ofZone = null;
		ImmutableArray<CardLine> ofLight = [], lights = [];
		if (end.Control is ICustomDto custom and (CustomButtonTargetDto or ValueOutputDto))
		{
			var schema = work.Kinds.Find(custom.Type, custom.Package)?.Schema;
			from = From(work, custom.Type, custom.Package, schema);
			about = schema?.Description;
			hardware = string.Empty;
			if (custom is ValueOutputDto shows && document.Devices?.Keys.Select(alias => (Alias: alias, Light: PictureLights.Of(shows, alias, work.Kinds))).FirstOrDefault(static pair => pair.Light is not null) is { Light: { } light } of)
			{
				var isNamed = shows.Name is { Length: > 0 };
				ofLight = [..LinesOf(work, of.Alias, light, isNamed)];
				name = isNamed ? name : PictureLights.Name(document, light, shows);
			}
		}
		if (spot.Group == ComputedInputs.Group)
		{
			var source = ComputedInputs.Find(document, spot.Origin);
			hardware = source is null ? "Missing" : $"Worked out by {CustomNames.OfType(source)}";
			var schema = source is null ? null : ComputedInputs.Schema(work.Kinds, source);
			about = schema?.Description;
			if (schema is not null && OfferedEntries.DeviceOf(schema) is { } setting && source!.Settings[setting.Name]?.ToString() is { } alias && document.Devices?.ContainsKey(alias) == true)
			{
				// It is the device that says it.
				(key, device) = (KeyOf(spot with { Group = ControlsModel.DeviceGroup(alias) }), document.Devices[alias].Name ?? alias);
				hardware = CustomOffer.Find(schema, source.Settings)?.Text is { } text ? $"{text}, {CustomNames.OfType(source)}" : CustomNames.OfType(source);
			}
		}
		else if (spot.Group == States.Group && States.Find(document, spot.Origin) is { } state)
		{
			hardware = $"{States.Label(document, spot.Origin)}, {States.Describe(document, state)}";
			if (!States.IsListed(state) && BuiltInSources.AxisIn(state) is { } read)
			{
				// It is a part of that, and not one of the states.
				ofZone = new(ComputedInputs.NumberOf(work, read) is null ? "Axis" : "Value", state.Name is { Length: > 0 } ? States.Describe(document, state) : new RouteText(document).SourceOf(read).Full);
			}
		}
		else if (id is not null && spot.IsOutput)
		{
			if (document.Outputs?.FirstOrDefault(output => ProfileIds.Comparer.Equals(output.Key, id)).Value is { } output)
			{
				hardware = $"{spot.Origin}, {DevicesModel.SlotName(DevicesView.Of(work).Report.System, output.DeviceId)}";
			}
		}
		else if (id is not null && document.DeviceFile is not null)
		{
			// The names are in the shared file, which only the Devices tab has read.
			device = DevicesView.Of(work).Model.Devices.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, id)).Value?.Name ?? id;
		}

		var reported = string.Empty;
		CardWhole? whole = null;
		if (id is not null && !spot.IsOutput && DeviceInput.Of(end.Control) is { } input)
		{
			var hasIt = DeviceOf(work, id);
			hardware = InputNames.Shown(hasIt, input);
			lights = [..LightsAt(work, id, input, hasIt is null ? null : InputNames.GroupOf(hasIt, input)?.Id)];
			if (hasIt is not null && InputNames.GroupOf(hasIt, input) is { } grouped)
			{
				// Also if the group is shown as its inputs: then the card is where the part is named.
				hardware = InputNames.PartName(hasIt, grouped);
				reported = $"reported as {InputNames.ReportedAs(hasIt, input)}";
				whole = WholeOf(work, id, hasIt, grouped.Id, grouped.Kind.Key);
			}
		}

		if (hardware == end.Name)
		{
			hardware = string.Empty;
		}

		hardware = hardware.Length > 0 && reported.Length > 0 ? $"{hardware}, {reported}" : hardware + reported;

		var place = spot.In(work);
		var uses = spot.IsOutput ? ControlsModel.OutputUses(work, spot.Group, spot.Origin) : ControlsModel.Uses(work, spot.Group, spot.Origin);
		var routes = new RouteText(work.Document);
		return new()
		{
			Name = name,
			Go = new(place),
			Lines =
			[
				..from is not null ? [from, ..ofLight] : spot.Group == States.Group ? [ofZone ?? new CardLine("State", hardware)] : new CardLine[]
				{
					new("Device", device) { Go = key is null ? null : ToDevice(work, key), More = key is null ? null : new CardSubject.Device(key) },
				},
				// Without a name of its own, the title is the control already. A part of a group still says what the device reports.
				..spot.Group == States.Group || hardware.Length == 0 ? [] : new CardLine[] { new(spot.IsOutput ? "Output" : "Input", hardware) },
				..lights,
			],
			Now = end.Control is AxisSourceDto or ButtonSourceDto ? new(end.Control) : end.Control is ValueOutputDto { Rules.IsDefaultOrEmpty: false } ruled ? new(null, Output: ruled) : null,
			About = about,
			Whole = whole,
			UsesTitle = end.Control is ValueOutputDto ? uses.Count > 0 ? "Rules" : "No rule." : uses.Count > 0 ? "Used by" : spot.Group == States.Group ? ZoneLinks.NotUsed(work.Document, spot.Origin) : ControlUses.NotUsed,
			Uses = [..uses.Select(use => new CardUse(use.Id, use.Text, new(use.Place), use.Place.Tab == EditorTab.Routes ? new CardSubject.Mode(use.Place.Mode) : null) { Tip = use.Route is null ? null : routes.WithAll(use.Text, use.Route), Way = use.Way })],
			AllUses = new(place) { ShowsUsed = true },
			Rename = end.Rename is null ? null : new(place, CardField.ControlName),
		};
	}

	private static Place ToRoute(Workspace work, RouteDto route) => new() { Profile = work.ProfileId, Mode = route.Layer, Route = route.Id };

	/// <summary>A macro with a name: what it does is in no name of an output then.</summary>
	private static CardFacts? OfRoute(Workspace work, string id)
	{
		// The subject can be older than the document.
		if (work.Document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is not MacroRouteDto { Name: { } name } macro)
		{
			return null;
		}

		var place = ToRoute(work, macro);
		return new()
		{
			Name = name,
			Go = new(place),
			Lines = [..new[] { ToSteps(work, macro, "On press", macro.OnPress), ToSteps(work, macro, "On release", macro.OnRelease) }.OfType<CardLine>()],
			Rename = new(place, CardField.RouteName),
		};
	}

	/// <summary>Steps in one line, each with a link to what it acts on. Null if there are none.</summary>
	private static CardLine? ToSteps(Workspace work, MacroRouteDto macro, string label, ImmutableArray<MacroActionDto>? actions)
	{
		var steps = MacroStepNames.WithTimes(ModeSteps.Read(work.Document, actions), work.Document, work.DefaultsOfThisPc, macro.Layer);
		if (steps.IsEmpty)
		{
			return null;
		}

		var text = new RouteText(work.Document);
		var words = ImmutableArray.CreateBuilder<CardWord>();
		foreach (var step in steps)
		{
			var said = ModeSteps.Say(work.Document, step);
			var before = words.Count > 0 ? ", " : string.Empty;
			if (step.What.Length > 0 && said.EndsWith(step.What, StringComparison.Ordinal) && CardSubject.OfStep(text, step.Actions[0]) is { } subject && PlaceOf(work, subject) is { } place)
			{
				words.Add(new(before + said[..^step.What.Length]));
				words.Add(new(step.What, new(place), subject));
			}
			else if (step.Time is { } time)
			{
				words.Add(new(before + ModeSteps.Say(work.Document, step with { Time = null })));
				words.Add(new($" ({time})") { IsAside = true });
			}
			else
			{
				words.Add(new(before + said));
			}
		}

		return new(label, string.Concat(words.Select(static word => word.Text))) { Words = words.ToImmutable() };
	}

	private static CardStep ToDevice(Workspace work, string key) =>
		new(new() { Profile = work.ProfileId, Mode = work.Layer.Id, Tab = EditorTab.Devices, Device = key });

	private static CardFacts? OfDevice(Workspace work, string key)
	{
		var model = DevicesView.Of(work).Model;
		if (model.Rows.FirstOrDefault(row => ProfileIds.Comparer.Equals(row.Key, key)) is not { } row)
		{
			return null;
		}

		var isOutput = row.Section == DevicesSection.Outputs;
		(string Label, string? Value)[] lines;
		if (isOutput)
		{
			var output = model.Outputs[row.Id!];
			lines = [("Device", row.Note), ("Has", $"{output.Axes.OrEmpty().Length} axes, {output.ButtonCount} buttons{(output.HatCount switch { null or 0 => null, 1 => ", 1 hat", var hats => $", {hats} hats" })}")];
		}
		else if (row.Section is DevicesSection.Inputs or DevicesSection.OtherInputs)
		{
			var identity = row.Current?.ToIdentity(default) ?? model.Identity(row.Id!, model.System);
			lines =
			[
				("Device", row.Note),
				("Vendor : product", DevicesModel.VendorProduct(identity?.ProductGuid)),
				("Instance ID", identity?.InstanceGuid?.ToString().ToUpperInvariant()),
				("Event file", identity?.EventPath),
				(row.Current is null ? "Not found" : "Found by", row.FoundBy),
				("Device number", row.Current?.Number.ToString(CultureInfo.InvariantCulture)),
			];
		}
		else
		{
			lines = [("Device", row.Note)];
		}

		return new()
		{
			Name = row.Name,
			Go = ToDevice(work, key),
			Lines =
			[
				new("Kind", row.Section switch
				{
					DevicesSection.Outputs or DevicesSection.OtherOutputs => "Virtual output device",
					DevicesSection.Inputs or DevicesSection.OtherInputs => "Input device",
					_ => "Of this PC",
				}),
				..row.Status.Length == 0 ? [] : new[] { new CardLine("State", row.Status) { Tone = row.Tone } },
				..lines.Where(static line => !string.IsNullOrEmpty(line.Value)).Select(static line => new CardLine(line.Label, line.Value!) { Tone = "card-long" }),
			],
		};
	}

	private static CardFacts? OfMode(Workspace work, string id)
	{
		if (ModeTree.Find(work.Layers, id) is not { } mode)
		{
			return null;
		}

		var document = work.Document;
		var isMain = ProfileIds.IsMain(mode.Id);
		var text = new RouteText(document);
		var lines = new List<CardLine>();
		if (ModeTree.ParentId(mode) is { } parent)
		{
			lines.Add(new("Parent", ModeTree.Name(work.Layers, parent)) { Go = ToMode(work, parent) });
		}

		if (mode.TakesOverNothing == true)
		{
			lines.Add(new("Routes of its parent", "Uses none"));
		}

		var controls = ModeTree.Controls(document, mode.Id);
		lines.Add(new("Active", isMain ? "While no other mode is." : controls.IsEmpty ? "Nothing switches to it." : string.Join(", ", controls.Select(How))));
		var routes = document.Routes.OrEmpty().Count(route => ProfileIds.Comparer.Equals(route.Layer, mode.Id));
		lines.Add(new("Routes", isMain ? Count(routes, "route") : routes == 0 ? "None of its own" : $"{Count(routes, "route")} of its own"));
		var steps = ModeSteps.Count(mode.OnActivated) + ModeSteps.Count(mode.OnDeactivated);
		if (steps > 0)
		{
			lines.Add(new("Steps", $"{Count(steps, "step")} on entering or leaving"));
		}

		return new()
		{
			Name = ModeTree.Name(mode),
			Go = ToMode(work, mode.Id),
			Lines = [new("Kind", "Mode"), ..lines],
			Now = new(new LayerSourceDto { Layer = mode.Id }),
			Rename = isMain ? null : ToMode(work, mode.Id) with { Field = CardField.ModeName },
		};

		string How(LayerControlDto control)
		{
			var button = text.Source(control.Source).Full;
			return control switch
			{
				HoldLayerDto { Source: ExpressionSourceDto, Inverted: true } => $"unless {button}",
				HoldLayerDto { Source: ExpressionSourceDto } => $"while {button}",
				HoldLayerDto { Source: PressSourceDto, Inverted: true } => $"unless {button}",
				HoldLayerDto { Source: PressSourceDto } => $"while {button}",
				CycleLayersDto { Source: PressSourceDto } => $"next with {button}",
				HoldLayerDto { Inverted: true } => $"unless {button} is held",
				HoldLayerDto => $"while {button} is held",
				_ => $"next with each press of {button}",
			};
		}
	}

	private static CardStep ToMode(Workspace work, string id) => new(new() { Profile = work.ProfileId, Mode = id });

	private static string Count(int number, string what) => $"{number.ToString(CultureInfo.InvariantCulture)} {what}{(number == 1 ? null : "s")}";

	private static CardStep? ToExtension(Workspace work, string? package) => work.Code?.Extensions.Find(package) is { } row
		? new(new() { Profile = work.ProfileId, Mode = work.Layer.Id, Tab = EditorTab.Profile, Extension = row.Id })
		: null;

	private static CardFacts? OfOffer(Workspace work, CardSubject.Offer subject) => work.Kinds.Find(subject.Type, subject.Package)?.Schema is { } schema
		? new()
		{
			Name = subject.Name,
			About = CustomOffer.Named(schema).FirstOrDefault(offer => offer.Name == subject.Name && offer.Group == subject.Heading)?.Description,
			Lines =
			[
				new("Kind", schema switch
				{
					{ Category: not CustomCategories.Source } => CustomText.Name(schema),
					{ Output: CustomOutputs.Value } => "Value",
					{ Output: CustomOutputs.Axis } => "Axis",
					_ => "State",
				}) { More = new CardSubject.Custom(schema.Type, schema.Package) },
				..CustomOffer.Named(schema).FirstOrDefault(offer => offer.Name == subject.Name && offer.Group == subject.Heading) is { } known && ComputedInputs.NumberOf(schema, known.Values) is { } number && ValueNumbers.Usual(number) is { } usual
					? [new("Usually", usual)] : Array.Empty<CardLine>(),
				From(work, subject.Type, subject.Package, schema),
			],
			Now = ReportedThings.Values(work)[(subject.Type, schema.Package, null, subject.Heading, subject.Name)].FirstOrDefault() is { } thing ? new(null, thing) : null,
		}
		: null;

	private static CardFacts? OfCustom(Workspace work, string type, string? package)
	{
		// The list of extensions knows the types of those too that aren't loaded.
		var schema = work.Kinds.Find(type, package)?.Schema ?? work.Code?.Extensions.FindType(type, package);
		var uses = work.Code?.Extensions.Find(schema?.Package) is { } row ? ExtensionUses.Of(work.Document, row, type) : [];
		return new()
		{
			UsesTitle = schema?.Category == CustomCategories.Importer ? "For “Import…”. No profile uses it." : uses.IsEmpty ? "Not used in this profile." : $"In this profile, {ExtensionUses.Text(uses)}",
			Uses = ToUses(work, uses),
			Name = schema is null ? CustomText.Name(type) : CustomText.Name(schema),
			About = schema?.Description,
			Lines =
			[
				new("Kind", schema?.Category switch
				{
					CustomCategories.Source => "Custom input",
					CustomCategories.Modifier => "Custom modifier",
					CustomCategories.MacroAction => "Custom step",
					CustomCategories.Output => "Custom output",
					CustomCategories.ValueOutput => "Custom output with a value",
					CustomCategories.Connection => "Connection",
					CustomCategories.Importer => "Reads files of another program",
					CustomCategories.Companion => "Runs with the profile",
					CustomCategories.SharedSettings => "Settings that are set once",
					_ => "Custom type",
				}),
				From(work, type, package, schema),
				..schema?.Files is { IsDefaultOrEmpty: false } files ? [new CardLine("Files", string.Join(", ", files.Select(static file => $"{file.Name} ({string.Join(", ", file.Extensions)})")))] : Array.Empty<CardLine>(),
				..schema?.Switch is { Length: > 0 } says ? [new CardLine("Switch", says)] : Array.Empty<CardLine>(),
				..schema?.Properties.OrEmpty() is { IsEmpty: false } settings ? [new CardLine("Settings", string.Join(", ", settings.Select(CustomText.Label)))] : Array.Empty<CardLine>(),
			],
		};
	}

	private static CardFacts? OfModifier(Workspace work, CardSubject.Modifier subject)
	{
		var document = work.Document;
		var route = subject.RouteId is { } routeId ? document.Routes.OrEmpty().FirstOrDefault(route => route.Id == routeId) : null;
		var modifier = subject.SharedId is { } sharedId ? document.Curves?.GetValueOrDefault(sharedId)
			: route is null ? null
			: Side(route);
		if (subject.SharedId is not null && modifier is null || subject.SharedId is null && route is null)
		{
			return null;
		}

		var text = new RouteText(document);
		var users = subject.SharedId is { } id ? document.Routes.OrEmpty().Where(user => DetailsCurves.IsUsedBy(document, user, id)).ToImmutableArray() : [];

		// The route it is shown at, or the list of the shared ones.
		var home = route is not null ? new Place { Profile = work.ProfileId, Mode = work.Layer.Id, Route = route.Id } : PlaceText.OfModifier(work, subject.SharedId!);
		var used = subject.SharedId is { } sharedOne ? SharedReferences.Of(document, sharedOne) : SharedUses.None;
		var custom = modifier as CustomModifierDto;
		return new()
		{
			Name = modifier is null ? "Linear" : SharedModifiers.Name(document, modifier),
			Go = new(home, route is null ? CardField.None : CardField.Modifier),
			Lines = [..Describe(work, text, modifier)],
			About = custom is null ? null : work.Kinds.Find(custom.Type, custom.Package)?.Schema.Description,
			UsesTitle = subject.SharedId is null ? null
				: users.Length switch { 0 when !used.Modifiers.IsEmpty => "Shared, used by other modifiers only.", 0 when !used.IsNone => "Shared, used by settings of extensions only.", 0 => "Shared, not used.", 1 => "Shared, used by 1 route", var count => $"Shared, used by {count.ToString(CultureInfo.InvariantCulture)} routes" },
			Uses =
			[
				..users.Select(user =>
				{
					var line = $"{ModeTree.Name(work.Layers, user.Layer)}: {text.Name(user)}";
					return new CardUse(user.Id, line, new(RoutePlace(user)), new CardSubject.Mode(user.Layer)) { Tip = text.WithAll(line, user) };
				}),
			],
			Rename = subject.SharedId is null ? null : new(PlaceText.OfModifier(work, subject.SharedId), CardField.SharedName),
		};

		Place RoutePlace(RouteDto of) => new() { Profile = work.ProfileId, Mode = of.Layer, Route = of.Id };

		ModifierDto? Side(RouteDto of)
		{
			var whole = ModifierStages.Get(of, subject.Slot);
			var blend = subject.Part == ModifierPart.Whole ? null : SharedModifiers.Resolve(document, whole) as BlendedCurveDto;
			return subject.Part switch
			{
				ModifierPart.Normal => blend?.Normal,
				ModifierPart.Precision => blend?.Precision,
				_ => whole,
			};
		}
	}

	private static IEnumerable<CardLine> Describe(Workspace work, RouteText text, ModifierDto? modifier)
	{
		var document = work.Document;
		switch (modifier)
		{
			case null:
				yield return new("Kind", "No modifier: the output follows the input.");
				break;
			case CurveDto curve:
				yield return new("Kind", "Curve");
				yield return new("Values", Numbers(curve));
				break;
			case BlendedCurveDto blend:
				yield return new("Kind", "Blend of two curves");
				yield return Side("Normal", blend.Normal);
				yield return Side("Precision", blend.Precision);
				var levers = blend.Factors.OrEmpty().OfType<AxisValueDto>().Select(axis => text.Source(axis.Source).Full).ToList();
				if (levers.Count > 0)
				{
					yield return new("Lever", string.Join(" / ", levers));
				}

				break;
			case SmoothingDto smoothing:
				yield return new("Kind", SmoothingFields.Name);
				yield return new("Settings", SmoothingFields.Say(smoothing));
				break;
			case PointCurveDto points:
				yield return new("Kind", AxisModifierFields.PointsName);
				yield return new("Values", AxisModifierFields.Say(points));
				break;
			case RoundDeadzoneDto deadzone:
				yield return new("Kind", AxisModifierFields.RoundName);
				yield return new("Settings", AxisModifierFields.Say(deadzone, text));
				break;
			case TrimDto trim:
				yield return new("Kind", AxisModifierFields.TrimName);
				yield return new("Buttons", AxisModifierFields.Say(trim, text));
				break;
			case WhenPressedDto pressed:
				yield return new("Kind", "Changes while a button is held");
				yield return new("Button", string.Join(", ", pressed.Buttons.OrEmpty().Select(button => text.Source(button).Full)));
				yield return Side("Held", ModifierStages.WhenHeld(pressed));
				yield return Side("Released", pressed.NotPressed);
				break;
			case AxisValueDto other:
				yield return new("Kind", "Sends another axis instead");
				yield return new("Axis", text.Source(other.Source).Full);
				break;
			case ModifierChainDto chain:
				yield return new("Kind", "Several modifiers one after the other");
				var steps = chain.Steps.OrEmpty();
				for (var index = 0; index < steps.Length; index++)
				{
					yield return Side(string.Create(CultureInfo.InvariantCulture, $"Step {index + 1}"), steps[index]);
				}

				break;
			case CustomModifierDto custom:
				var schema = work.Kinds.Find(custom.Type, custom.Package)?.Schema;
				yield return new("Kind", $"Custom modifier, {(schema is null ? CustomText.Name(custom.Type) : CustomText.Name(schema))}") { More = new CardSubject.Custom(custom.Type, custom.Package) };
				yield return schema is null ? new("From", CustomText.Needs(work, custom.Type, custom.Package)) { Tone = "bad" } : new("From", ExtensionOf(work, schema));
				if (schema is not null)
				{
					yield return new("Settings", CustomText.Summary(work, schema, custom.Values));
				}

				break;
			case CurveReferenceDto reference:
				yield return document.Curves?.GetValueOrDefault(reference.Curve) is { } shared
					? new("Same as", SharedModifiers.Name(document, shared))
					: new("Kind", "The curve it uses is missing.") { Tone = "bad" };
				break;
			case IUnsupportedDto:
				yield return new("Kind", "Not supported. It is kept as it is.");
				break;
		}

		CardLine Side(string label, ModifierDto? side) => new(label, side switch
		{
			null => "Linear",
			CurveDto { Name: null } own => Numbers(own),
			CurveReferenceDto reference when document.Curves?.GetValueOrDefault(reference.Curve) is { } shared =>
				shared is CurveDto curve && curve.Name is not null ? $"{curve.Name}: {Numbers(curve)}" : SharedModifiers.Name(document, shared),
			_ => SharedModifiers.Name(document, side),
		});
	}

	/// <summary>Only what differs from a straight line.</summary>
	internal static string Numbers(CurveDto curve) => Differences(curve) is { Count: > 0 } values ? string.Join(", ", values) : "Linear";

	/// <summary>What differs from a straight line, such as "exponent 1.8".</summary>
	internal static List<string> Differences(CurveDto curve)
	{
		var values = new List<string>();
		Add("max", curve.Max, 1.0);
		Add("exponent", curve.Exponent, 1.0);
		Add("linear share", curve.LinearShare, 0.0);
		Add("saturation", curve.Saturation, 1.0);
		return values;

		void Add(string name, double? value, double usual)
		{
			if (value is { } set && set != usual)
			{
				values.Add($"{name} {set.ToString("0.###", CultureInfo.InvariantCulture)}");
			}
		}
	}
}
