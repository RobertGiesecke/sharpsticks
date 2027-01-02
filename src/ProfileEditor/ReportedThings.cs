using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One value that a thing can have, or its number: an entry that an extension offers.</summary>
/// <param name="Offer">What is added to the profile for it.</param>
/// <param name="Index">Its place among the entries of its type.</param>
public sealed record ReportedValue(CustomOffer Offer, CustomEntry Entry, int Index)
{
	/// <summary>The <see cref="Index"/> of what the profile has without its extension saying anything about it now.</summary>
	internal const int Unlisted = int.MaxValue;

	/// <summary>It is a number and not on or off.</summary>
	public bool IsNumber => Offer.Schema.Output is CustomOutputs.Axis or CustomOutputs.Value;

	/// <summary>Expressions can compare it. An axis of an extension only has places.</summary>
	public bool IsValue => Offer.Schema.Output == CustomOutputs.Value;

	/// <summary>What its number is in. An entry can leave it to its type.</summary>
	public string? Unit => Entry.Number?.Unit ?? Offer.Schema.Number?.Unit ?? Entry.Unit;

	/// <summary>What the thing is while this is on.</summary>
	public string Name => Entry.ValueName is { Length: > 0 } name ? name : IsNumber ? "Number" : "yes";

	/// <summary>Under which <see cref="LiveValues"/> draws a part again when it says something else.</summary>
	public string Key { get; } = LiveOfferValues.KeyOf(Offer.Schema.Type, Offer.Schema.Package!, Offer.Device, Index);
}

/// <summary>Something that an extension reports, such as "Landing gear", with everything it can be.</summary>
public sealed record ReportedThing(string Package, string Group, string Name, ImmutableArray<ReportedValue> Values)
{
	/// <summary>The alias of the device that says it. Null if it is none.</summary>
	public string? Device => Values[0].Offer.Device;

	/// <summary>For what is only known from the profile, see <see cref="ReportedValue.Unlisted"/>: what the profile has it as.</summary>
	public string? Id { get; init; }

	/// <summary>The heading that the extension has given it. Null for the usual one.</summary>
	public string? Section { get; } = OfferedKind.SectionOf(Values[0].Offer.Schema, Values[0].Entry);

	/// <summary>Its id in the list. The same name can be in two groups.</summary>
	public string Origin => Device is null ? $"{Group}/{Name}" : $"{Device}/{OriginOnDevice}";

	/// <summary>The same without the device.</summary>
	public string OriginOnDevice => Id is not null ? $"profile/{Id}" : Section is null ? Name : $"{Section}/{Name}";

	public ImmutableArray<string> Keys { get; } = [..Values.Select(static value => value.Key)];

	/// <summary>Null if it has no number.</summary>
	public ReportedValue? Number { get; } = Values.FirstOrDefault(static value => value.IsNumber);

	/// <summary>It is one thing that is so or not, such as "Landed".</summary>
	public bool IsYesOrNo => Values is [{ IsNumber: false, Entry.ValueName: null or "" }];
}

/// <summary>
/// Something that an extension can make and that has no value to read: an output, or a kind of state whose device isn't chosen yet.
/// </summary>
/// <param name="Device">The alias of the device that it is for. Null for all of them, or if it needs none.</param>
/// <param name="Entry">One that the extension offers by name. Null for the type.</param>
public sealed record OfferedKind(CustomSchema Schema, string? Device, CustomEntry? Entry)
{
	public string Name => Entry?.Name ?? CustomText.Name(Schema);
	public string? Description => Entry?.Description is { Length: > 0 } own ? own : Schema.Description;
	public bool IsOutput => Schema.Category != CustomCategories.Source;

	/// <inheritdoc cref="ReportedThing.Origin"/>
	public string Origin => $"{Device}/type/{Schema.Type}{(Entry is null ? null : $"/{SectionOf(Schema, Entry)}/{Entry.Name}")}";

	internal static string? SectionOf(CustomSchema schema, CustomEntry? entry) => entry?.Group is { Length: > 0 } group && group != CustomText.Name(schema) ? group : null;
}

/// <summary>What the list says of a thing now.</summary>
/// <param name="Text">Its value.</param>
/// <param name="Share">How far a bar is filled. Null for no bar.</param>
/// <param name="IsLit">It is on, and has a dot for that.</param>
/// <param name="HasData">False while nobody knows its value.</param>
internal readonly record struct ReportedNow(string Text, double? Share, bool IsLit, bool HasData)
{
	/// <summary>The text is none of its values.</summary>
	public bool IsDim => !HasData || Text == Another;

	private const string NoData = "–";

	/// <summary>None of the values it can have. The game knows more than the extension then.</summary>
	private const string Another = "something else";

	public static ReportedNow Of(LiveOfferValues? values, ReportedThing thing)
	{
		if (thing.Number is { } number && values?.Of(number) is { HasData: true } read)
		{
			return read.State == OfferedState.Number
				? new(ReportedThings.Text(read.Number, number.Unit), null, false, true)
				: new(ReportedThings.Share(read.Number), Math.Clamp(read.Number, 0.0, 1.0), false, true);
		}

		string? on = null, combined = null;
		var hasData = false;
		foreach (var value in thing.Values)
		{
			if (value.IsNumber || values?.Of(value) is not { HasData: true } state)
			{
				continue;
			}

			hasData = true;
			if (state.State != OfferedState.On)
			{
				continue;
			}

			// "down or going down" says less than "going down".
			if (value.Entry.IsCombination)
			{
				combined ??= value.Name;
			}
			else
			{
				on = on is null ? value.Name : $"{on}, {value.Name}";
			}
		}

		return !hasData ? new(NoData, null, false, false)
			: (on ?? combined) is { } text ? new(text, null, thing.IsYesOrNo, true)
			: new(thing.IsYesOrNo ? "no" : Another, null, false, true);
	}
}

/// <summary>
/// The lists of what extensions report, one for each extension that offers inputs by name. They stand beside the devices in the
/// Inputs tab. What nothing in the profile uses is in them too, as it is with the controls of a device.
/// </summary>
public static class ReportedThings
{
	private const string Prefix = "reported/";

	/// <param name="Failures">What the code of the extension threw when it was asked about a device, by alias.</param>
	/// <param name="Unanswered">The devices that it says nothing about because it doesn't run. Empty while it only hasn't answered yet.</param>
	private sealed record Listed(string Package, string Name, ImmutableArray<ReportedThing> Things, ImmutableArray<OfferedKind> Kinds, ImmutableSortedDictionary<string, string> Failures, ImmutableArray<string> Unanswered)
	{
		/// <summary>The devices with a heading, whether or not there is anything below it.</summary>
		public bool IsAbout(string device) => Failures.ContainsKey(device) || Unanswered.Contains(device, ProfileIds.Comparer);
	}

	private sealed record KnownLists(ImmutableSortedDictionary<string, DeviceDto>? Devices, ImmutableSortedDictionary<string, ComputedSourceDto>? Computed, bool IsRunning, ImmutableArray<Listed> Listed);

	/// <summary>The heading above what isn't tied to one device.</summary>
	private const string General = "In general";

	/// <summary>What there is follows from the extensions and the devices, and the lists are asked for all the time.</summary>
	private static readonly ConditionalWeakTable<CustomKinds, StrongBox<KnownLists>> Known = [];

	public static string GroupOf(string package) => Prefix + ProfileIds.Normalize(package);
	public static bool IsGroup(string? group) => group?.StartsWith(Prefix, StringComparison.Ordinal) == true;

	/// <summary>The name of the extension, such as "Star Citizen". Null if the profile hasn't got it.</summary>
	public static string? NameOf(Workspace work, string? group) => All(work).FirstOrDefault(listed => GroupOf(listed.Package) == group)?.Name;

	/// <summary>Everything in one of the groups.</summary>
	public static ImmutableArray<ReportedThing> Of(Workspace work, string? group) => All(work).FirstOrDefault(listed => GroupOf(listed.Package) == group)?.Things ?? [];

	public static ReportedThing? Find(Workspace work, string? group, string origin) => Of(work, group).FirstOrDefault(thing => thing.Origin == origin);

	/// <summary>What it is called, if a place is one of the lines that an extension adds to the lists. Null if it is a control.</summary>
	public static string? NameAt(Workspace work, string? group, string origin) => All(work).SelectMany(listed => GroupOf(listed.Package) == group
		? listed.Things.Where(thing => thing.Origin == origin).Select(static thing => thing.Name).Concat(listed.Kinds.Where(kind => kind.Origin == origin).Select(static kind => kind.Name))
		: listed.Things.Where(thing => thing.Device is { } device && ControlsModel.DeviceGroup(device) == group && OriginOn(listed, thing) == origin).Select(static thing => thing.Name)).FirstOrDefault();

	private static string OriginOn(Listed listed, ReportedThing thing) => $"{ProfileIds.Normalize(listed.Package)}/{thing.OriginOnDevice}";

	/// <summary>The value that an offer is, for its mark in a picker. Null if nobody reads it.</summary>
	public static ILookup<(string Type, string? Package, string? Device, string? Group, string? Name), ReportedThing> Values(Workspace work) =>
		All(work).SelectMany(static listed => listed.Things).SelectMany(static thing => thing.Values.Select(value => (Thing: thing, Value: value)))
			.ToLookup(static pair => KeyOf(pair.Value.Offer), static pair => pair.Thing with { Values = [pair.Value] });

	public static (string Type, string? Package, string? Device, string? Group, string? Name) KeyOf(CustomOffer offer) => (offer.Schema.Type, offer.Schema.Package, offer.Device, offer.Group, offer.Name);

	/// <summary>The ids of the groups with their names.</summary>
	public static IEnumerable<(string Group, string Name, string Package)> Names(Workspace work) => All(work).Select(static listed => (GroupOf(listed.Package), listed.Name, listed.Package));

	public static Place PlaceOf(Workspace work, string group) => new() { Profile = work.ProfileId, Mode = work.Layer.Id, Tab = EditorTab.Inputs, Group = group };

	/// <summary>All groups of the Inputs tab: those of <see cref="ControlsModel.Inputs"/>, and one for each extension.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="live">What the devices report.</param>
	public static ImmutableArray<ControlGroup> WithInputs(Workspace work, LiveControls? live = null)
	{
		var inputs = ControlsModel.Inputs(work, live);
		if (All(work) is not { IsEmpty: false } all)
		{
			return inputs;
		}

		var lines = Lines(inputs);
		var outputs = new Lazy<ImmutableArray<ControlLine>>(() => OutputsOf(work));
		var pages = all.Select(listed => ToGroup(work, listed, lines, outputs, inputs)).ToImmutableArray();
		var known = all.SelectMany(listed => Guests(work, listed, lines)).ToImmutableArray();
		var guests = known.ToLookup(static guest => guest.Device, static guest => guest.Line, ProfileIds.Comparer);
		// A state that stands with its device isn't listed as computed as well. The States tab has all of them anyway.
		var moved = known.SelectMany(static guest => guest.States).ToHashSet();
		return
		[
			..inputs.Select(group => group switch
			{
				{ Id: ComputedInputs.Group } when moved.Count > 0 => group with { Lines = group.Lines.RemoveAll(line => moved.Contains(line.Origin)) },
				{ Device: { } device } when guests.Contains(device) || all.Any(listed => listed.IsAbout(device)) => group with
				{
					Guests = [..guests[device]],
					Notes = all.Where(listed => listed.IsAbout(device)).DistinctBy(static listed => listed.Name)
						.ToImmutableSortedDictionary(static listed => listed.Name, listed => NoteOf(work, listed, device, isPage: false)!),
				},
				_ => group,
			}),
			..pages,
		];
	}

	/// <summary>Why the list lacks what the extension would say of a device. Null if it has answered.</summary>
	private static HeadingNote? NoteOf(Workspace work, Listed listed, string device, bool isPage)
	{
		if (listed.Failures.TryGetValue(device, out var failure))
		{
			return new($"Error in the extension: {failure}", true);
		}

		if (!listed.Unanswered.Contains(device, ProfileIds.Comparer))
		{
			return null;
		}

		var why = work.Custom?.Status == CustomBuildStatus.Building ? "The extensions are being built" : "The extensions aren’t running";
		var hasAny = listed.Things.Any(thing => ProfileIds.Comparer.Equals(thing.Device, device));
		// The page also has the outputs, which are known without it.
		return new($"{why}, so {(isPage ? hasAny ? "only the states that this profile uses are listed" : "no states can be listed" : hasAny ? "only what this profile uses is listed" : "nothing can be listed")}.", false);
	}

	/// <summary>What an extension knows of the devices, as the tab of each device lists it, and the states that the profile has of it.</summary>
	private static IEnumerable<(string Device, ControlLine Line, ImmutableArray<string> States)> Guests(Workspace work, Listed listed, ImmutableArray<ControlLine> lines)
	{
		if (!listed.Things.Any(static thing => thing.Device is not null))
		{
			return [];
		}

		var added = Added(work, listed.Package);
		// Those without a heading of their own stand below the name of the extension.
		return listed.Things.Where(static thing => thing.Device is not null).OrderBy(static thing => thing.Section is not null).Select(thing =>
		{
			var own = LinesOf(thing.Values, added, lines);
			var line = ToLine(thing, own) with { Origin = OriginOn(listed, thing), Heading = listed.Name, Section = thing.Section };
			return (thing.Device!, line, ImmutableArray.CreateRange(own.Where(static input => input.Control is ComputedButtonSourceDto && !IsDirect(input)).Select(static input => input.Origin)));
		});
	}

	private static ControlGroup ToGroup(Workspace work, Listed listed, ImmutableArray<ControlLine> lines, Lazy<ImmutableArray<ControlLine>> outputs, ImmutableArray<ControlGroup> inputs)
	{
		var added = Added(work, listed.Package);
		var things = listed.Things.Select(thing => ToLine(thing, LinesOf(thing.Values, added, lines)) with { Heading = thing.Group }).ToImmutableArray();
		var kinds = listed.Kinds.Select(kind => ToLine(work, kind, LinesOf(work.Document, kind, lines, outputs.Value))).ToImmutableArray();
		string[] devices = [..listed.Things.Select(static thing => thing.Device).Concat(listed.Kinds.Select(static kind => kind.Device)).OfType<string>().Distinct(ProfileIds.Comparer).Order(StringComparer.Ordinal)];
		return new(GroupOf(listed.Package), listed.Name, "everything it reports, with the values of now",
		[
			..things.Where(static line => line.Thing!.Device is null),
			..kinds.Where(static line => line.Offered!.Device is null),
			// What has no heading of its own comes first.
			..devices.SelectMany(device => things.Concat(kinds).Where(line => ProfileIds.Comparer.Equals(line.Thing?.Device ?? line.Offered?.Device, device))
				.GroupBy(static line => line.Heading).OrderBy(lines => lines.Key != NameOf(work.Document, device)).SelectMany(static lines => lines)),
		])
		{
			Notes = devices.Concat(listed.Failures.Keys).Concat(listed.Unanswered).Distinct(ProfileIds.Comparer)
				.Select(device => (Name: NameOf(work.Document, device), Note: NoteOf(work, listed, device, isPage: true) ?? inputs.FirstOrDefault(group => ProfileIds.Comparer.Equals(group.Device, device))?.Wait?.State switch
				{
					DeviceState.Missing => new("Not connected.", false) { IsOnlyAbove = true },
					DeviceState.Unclear => new("Matches two devices.", false) { IsOnlyAbove = true },
					_ => null,
				}))
				.Where(static pair => pair.Note is not null).DistinctBy(static pair => pair.Name).ToImmutableSortedDictionary(static pair => pair.Name, static pair => pair.Note!),
		};
	}

	private static string NameOf(ProfileDocument document, string device) => document.Devices?.GetValueOrDefault(device)?.Name ?? device;

	private static ControlLine ToLine(Workspace work, OfferedKind kind, List<ControlLine> added)
	{
		var section = OfferedKind.SectionOf(kind.Schema, kind.Entry);
		var line = new ControlLine
		{
			Origin = kind.Origin,
			Label = kind.Name,
			End = Endpoint.Plain(kind.Name),
			Offered = kind,
			Heading = kind.Device is not { } device ? General : section is null ? NameOf(work.Document, device) : $"{NameOf(work.Document, device)}, {section}",
			ListName = kind.Device is null && kind.Description is { Length: > 0 } description ? description : kind.IsOutput ? "output" : "state",
		};
		// What the extension can do is no thing of its own. Its uses stand with the device.
		return line.IsGeneral ? line : Used(line, added);
	}

	/// <summary>What the profile has of it.</summary>
	public static List<ControlLine> LinesOf(Workspace work, OfferedKind kind) => LinesOf(work.Document, kind, kind.IsOutput ? [] : Lines(ControlsModel.Inputs(work)), kind.IsOutput ? OutputsOf(work) : []);

	private static ImmutableArray<ControlLine> OutputsOf(Workspace work) => [..ControlsModel.Outputs(work).FirstOrDefault(static group => group.Id == ControlsModel.ExtensionsGroup)?.Lines.Where(static line => !line.IsNewOfType) ?? []];

	private static List<ControlLine> LinesOf(ProfileDocument document, OfferedKind kind, ImmutableArray<ControlLine> inputs, ImmutableArray<ControlLine> outputs)
	{
		var device = OfferedEntries.DeviceOf(kind.Schema)?.Name;
		return !kind.IsOutput ? [..inputs.Where(line => ComputedInputs.Find(document, ComputedInputs.IdIn(line.Control)) is { } source && IsOf(source.Type, source.Package, source.Settings))]
			: [..outputs.Where(line => line.Control switch
			{
				ValueOutputDto output => IsOf(output.Type, output.Package, output.Values),
				CustomButtonTargetDto target => IsOf(target.Type, target.Package, target.Values),
				_ => false,
			})];

		bool IsOf(string type, string? package, JsonObject values) => type == kind.Schema.Type && ProfileIds.Comparer.Equals(package, kind.Schema.Package)
			&& (kind.Device is null || device is not null && ProfileIds.Comparer.Equals(values[device]?.ToString(), kind.Device))
			&& (kind.Entry is null || CustomOffer.Find(kind.Schema, values)?.Name == kind.Entry.Name);
	}

	private static ControlLine ToLine(ReportedThing thing, List<ControlLine> added)
	{
		// It has the name that the user has given it, as a button has.
		var name = thing.IsYesOrNo && added.Where(static input => !IsDirect(input)).ToList() is [{ End: { IsNamed: true, Name: var own } }] ? own : thing.Name;
		return Used(new()
		{
			Origin = thing.Origin,
			Label = name,
			Hardware = name == thing.Name ? null : thing.Name,
			End = Endpoint.Plain(name),
			Thing = thing,
			// For the width of the column. What it is now changes all the time, and the list must not move with it.
			ListName = Widest(thing),
			Words = [thing.Group, ..thing.Values.Where(static value => !value.IsNumber).SelectMany(static value => (string[])[value.Name, value.Offer.Text])],
		}, added);
	}

	/// <param name="line">What an extension has.</param>
	/// <param name="added">What the profile has of that.</param>
	private static ControlLine Used(ControlLine line, List<ControlLine> added)
	{
		ImmutableArray<string> uses = [..added.SelectMany(static line => line.Uses).Distinct()];
		ImmutableArray<Endpoint> ends = [..added.Select(static line => line.UseEnd).OfType<Endpoint>()];
		return line with
		{
			IsAdded = added.Exists(static line => !IsDirect(line)),
			Uses = uses,
			Use = string.Join(", ", uses),
			UseEnd = ends.IsEmpty ? null : Endpoint.Join(ends.SelectMany(static end => end.Links).DistinctBy(static end => end.Control), ", "),
			InProfile = added.Exists(static line => line.InProfile),
			InMode = added.Exists(static line => line.InMode),
			IsOwn = added.Exists(static line => line.IsOwn),
		};
	}

	private static string Widest(ReportedThing thing) => thing.Number is not null ? "88888.8 km"
		: thing.IsYesOrNo ? "yes"
		: thing.Values.Where(static value => !value.Entry.IsCombination).Select(static value => value.Name).MaxBy(static name => name.Length) ?? "–";

	/// <summary>The inputs of the profile that are one of these values.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="value">One of the values.</param>
	public static List<ControlLine> LinesOf(Workspace work, ReportedValue value) => LinesOf([value], Added(work, value.Offer.Schema.Package!),
		Lines(ControlsModel.Inputs(work)));

	private static ImmutableArray<ControlLine> Lines(ImmutableArray<ControlGroup> inputs) =>
		inputs.FirstOrDefault(static group => group.Id == ComputedInputs.Group) is { } computed ? [..computed.Lines, ..computed.Direct] : [];

	/// <summary>Whether a condition reads it, and no entry of the profile is for it.</summary>
	public static bool IsDirect(ControlLine line) => DirectSources.IsDirect(ComputedInputs.IdIn(line.Control));

	private static List<ControlLine> LinesOf(ImmutableArray<ReportedValue> values, List<(string Id, CustomOffer Offer)> added, ImmutableArray<ControlLine> lines) =>
	[
		..from entry in added
		where values.Any(value => ReferenceEquals(value.Offer.Schema, entry.Offer.Schema) && (value.Index == ReportedValue.Unlisted ? JsonNode.DeepEquals(value.Offer.Values, entry.Offer.Values)
			: value.Offer.Name == entry.Offer.Name && (value.Offer.Device ?? value.Offer.Group) == (entry.Offer.Device ?? entry.Offer.Group)))
		let origin = ComputedInputs.Origin(entry.Id)
		from line in lines
		where line.Origin == origin
		select line,
	];

	/// <summary>What the profile has of an extension, and which of its entries each is. One that is turned around is something else.</summary>
	private static List<(string Id, CustomOffer Offer)> Added(Workspace work, string package)
	{
		var added = new List<(string, CustomOffer)>();
		foreach (var (id, source) in work.Document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty)
		{
			if (source.Package is { } own && ProfileIds.Comparer.Equals(own, package) && source.Inverted != true
			    && ComputedInputs.Schema(work.Kinds, source) is { } schema)
			{
				var offer = CustomOffer.Find(schema, source.Settings) ?? new CustomOffer(schema, null, null, null, source.Settings);
				// Which device it asks decides which of the headings it belongs to.
				added.Add((id, offer with { Device = OfferedEntries.DeviceOf(schema) is { } setting ? source.Settings[setting.Name]?.ToString() ?? string.Empty : null }));
			}
		}

		return added;
	}

	private static ImmutableArray<Listed> All(Workspace work)
	{
		var (kinds, document, isRunning) = (work.Kinds, work.Document, work.Custom?.Status == CustomBuildStatus.Ok);
		var known = Known.GetValue(kinds, static _ => new());
		if (known.Value is not { } lists || lists.IsRunning != isRunning || !ReferenceEquals(lists.Devices, document.Devices) || !ReferenceEquals(lists.Computed, document.Computed))
		{
			known.Value = lists = new(document.Devices, document.Computed, isRunning, Find(kinds, document, isRunning));
		}

		return lists.Listed;
	}

	private static ImmutableArray<Listed> Find(CustomKinds kinds, ProfileDocument document, bool isRunning) =>
	[
		..from schema in kinds.Select(static kind => kind.Schema)
		where schema.Package is not null
		group schema by ProfileIds.Normalize(schema.Package!) into package
		let schemas = package.OrderBy(static schema => schema.Type, StringComparer.Ordinal).ToImmutableArray()
		let listed = new Listed(schemas[0].Package!, NameOf(kinds, schemas[0].Package!), [..ThingsOf([..schemas.SelectMany(schema => OfferedEntries.Lists(schema, document.Devices))], document), ..UnlistedOf(kinds, schemas, document)],
			[..schemas.SelectMany(schema => KindsOf(schema, document))], FailuresOf(schemas, document), isRunning ? [] : [..UnansweredOf(schemas, document)])
		// One that only brings modifiers or steps has nothing to list, and neither has one for devices that the profile doesn't have.
		where !listed.Things.IsEmpty || !listed.Failures.IsEmpty || !listed.Unanswered.IsEmpty || listed.Kinds.Any(static kind => kind.Device is not null)
		orderby listed.Name
		select listed,
	];

	private static IEnumerable<OfferedKind> KindsOf(CustomSchema schema, ProfileDocument document)
	{
		if (schema.Category is not (CustomCategories.Source or CustomCategories.Output or CustomCategories.ValueOutput))
		{
			yield break;
		}

		var isOutput = schema.Category != CustomCategories.Source;
		if (isOutput || OfferedEntries.DeviceOf(schema) is not null || OfferedEntries.Lists(schema, document.Devices).IsEmpty)
		{
			yield return new(schema, null, null);
		}

		if (!isOutput || OfferedEntries.DeviceOf(schema) is null)
		{
			yield break;
		}

		foreach (var device in OfferedEntries.DevicesOf(schema, document.Devices))
		{
			// The values of one setting are chosen once it is there. There can be many, and they are called like the states.
			if (OfferedEntries.EachOf(schema) is not null || OfferedEntries.Of(schema, device) is not { IsEmpty: false } entries)
			{
				yield return new(schema, device, null);
				continue;
			}

			foreach (var entry in entries)
			{
				yield return new(schema, device, entry);
			}
		}
	}

	private static ImmutableSortedDictionary<string, string> FailuresOf(ImmutableArray<CustomSchema> schemas, ProfileDocument document) => schemas
		.SelectMany(static schema => schema.DeviceEntries ?? ImmutableSortedDictionary<string, DeviceEntries>.Empty)
		.Where(device => device.Value.Failure is not null && document.Devices?.ContainsKey(device.Key) == true).DistinctBy(static device => device.Key, ProfileIds.Comparer)
		.ToImmutableSortedDictionary(static device => device.Key, static device => device.Value.Failure!, ProfileIds.Comparer);

	/// <summary>The devices that the code would have to be asked about.</summary>
	private static IEnumerable<string> UnansweredOf(ImmutableArray<CustomSchema> schemas, ProfileDocument document) => schemas
		.Where(static schema => schema is { Category: CustomCategories.Source, OffersForDevice: true } && OfferedEntries.DeviceOf(schema) is not null)
		.SelectMany(schema => OfferedEntries.DevicesFor(document.Devices, OfferedEntries.DeviceOf(schema)!).Where(device => schema.DeviceEntries?.ContainsKey(device) != true))
		.Distinct(ProfileIds.Comparer);

	/// <summary>What the profile has for a device that its extension says nothing about now. It is still there and may be used.</summary>
	private static IEnumerable<ReportedThing> UnlistedOf(CustomKinds kinds, ImmutableArray<CustomSchema> schemas, ProfileDocument document)
	{
		var found = new List<ReportedThing>();
		// An entry of the profile has a name, and what conditions read directly can be the same.
		foreach (var (id, source) in (document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty).OrderBy(static entry => DirectSources.IsDirect(entry.Key)))
		{
			if (source.Inverted == true || ComputedInputs.Schema(kinds, source) is not { OffersForDevice: true } schema || !schemas.Contains(schema) || OfferedEntries.DeviceOf(schema) is not { } setting
			    || source.Settings[setting.Name]?.ToString() is not { } alias || document.Devices?.GetValueOrDefault(alias) is not { } device
			    || schema.DeviceEntries?.GetValueOrDefault(alias) is { Failure: null } || CustomOffer.Find(schema, source.Settings) is not null
			    || found.Exists(thing => ReferenceEquals(thing.Values[0].Offer.Schema, schema) && JsonNode.DeepEquals(thing.Values[0].Offer.Values, source.Settings)))
			{
				continue;
			}

			var name = DirectSources.IsDirect(id) ? DirectOffers.NameOf(document, kinds, source).Name : ComputedInputs.Name(document, source);
			var offer = new CustomOffer(schema, name, device.Name ?? alias, null, source.Settings) { Device = alias };
			found.Add(new(schema.Package!, offer.Group!, name, [new(offer, new() { Name = name, Values = source.Settings }, ReportedValue.Unlisted)]) { Id = ComputedInputs.Origin(id) });
		}

		return found;
	}

	private static ImmutableArray<ReportedThing> ThingsOf(ImmutableArray<OfferedList> lists, ProfileDocument document)
	{
		var values = lists.SelectMany(list => (list.Device is { } device ? CustomOffer.On(list.Schema, device, document.Devices![device].Name ?? device) : CustomOffer.Named(list.Schema))
			.Zip(list.Entries, static (offer, entry) => (Offer: offer, Entry: entry))
			.Select(static (pair, index) => new ReportedValue(pair.Offer, pair.Entry, index))
			.Where(value => OfferedEntries.IsReadable(list.Schema, value.Entry)));

		// Within a group in the order of the extension. A number stands where its group is, also if that is of another type.
		return
		[
			..values.GroupBy(static value => (value.Offer.Device, Name: value.Offer.Group ?? string.Empty))
				.SelectMany(static group => group.GroupBy(static value => value.Entry.Subject is { Length: > 0 } subject ? subject : value.Offer.Text)
					.Select(thing => new ReportedThing(thing.First().Offer.Schema.Package!, group.Key.Name, thing.Key, [..thing]))),
		];
	}

	/// <summary>The name of any extension, by what the names of its inputs have in common.</summary>
	public static string NameOf(CustomKinds kinds, string package)
	{
		ImmutableArray<CustomSchema> all = [..kinds.Select(static kind => kind.Schema).Where(schema => schema.Package is { } own && ProfileIds.Comparer.Equals(own, package))];
		return Common(all) ?? Common([..all.Where(static schema => schema.Category == CustomCategories.Source)]) ?? CustomText.Name(package);
	}

	/// <summary>What the names of its types have in common: "Star Citizen" of "Star Citizen state" and "Star Citizen value".</summary>
	private static string? Common(ImmutableArray<CustomSchema> schemas)
	{
		if (schemas.IsEmpty)
		{
			return null;
		}

		var common = CustomText.Name(schemas[0]).Split(' ');
		foreach (var schema in schemas.AsSpan()[1..])
		{
			var words = CustomText.Name(schema).Split(' ');
			common = [..common.Zip(words).TakeWhile(static pair => pair.First == pair.Second).Select(static pair => pair.First)];
		}

		return common.Length > 0 ? string.Join(' ', common) : null;
	}

	/// <summary>A number as somebody reads it at a glance, not as exact as it is known.</summary>
	/// <param name="number">The number.</param>
	/// <param name="unit">What it is in. Null for none.</param>
	public static string Text(double number, string? unit) => unit switch
	{
		"m" when Math.Abs(number) >= 10_000.0 => $"{Rounded(number / 1000.0, 1)} km",
		"m" or "m/s" => $"{Rounded(number, 0)} {unit}",
		"G" => $"{Rounded(number, 1)} G",
		null or "" => Rounded(number, 2, "0.##"),
		_ => $"{Rounded(number, 1, "0.#")} {unit}",
	};

	public static string Share(double share) => $"{Rounded(share * 100.0, 0)} %";

	// Never "-0".
	private static string Rounded(double number, int decimals, string? format = null) =>
		(Math.Round(number, decimals, MidpointRounding.AwayFromZero) + 0.0).ToString(format ?? $"F{decimals}", CultureInfo.InvariantCulture).Replace('-', '−');
}
