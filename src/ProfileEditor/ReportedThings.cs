using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One value that a thing can have, or its number: an entry that an extension offers.</summary>
/// <param name="Offer">What is added to the profile for it.</param>
/// <param name="Index">Its place among the entries of its type.</param>
public sealed record ReportedValue(CustomOffer Offer, CustomEntry Entry, int Index)
{
	/// <summary>It is a number and not on or off.</summary>
	public bool IsNumber => Offer.Schema.Output == CustomOutputs.Axis;

	/// <summary>What the thing is while this is on.</summary>
	public string Name => Entry.ValueName is { Length: > 0 } name ? name : IsNumber ? "Number" : "yes";

	/// <summary>Under which <see cref="LiveValues"/> draws a part again when it says something else.</summary>
	public string Key { get; } = LiveOfferValues.KeyOf(Offer.Schema.Type, Offer.Schema.Package!, Index);
}

/// <summary>Something that an extension reports, such as "Landing gear", with everything it can be.</summary>
public sealed record ReportedThing(string Package, string Group, string Name, ImmutableArray<ReportedValue> Values)
{
	/// <summary>Its id in the list. The same name can be in two groups.</summary>
	public string Origin { get; } = $"{Group}/{Name}";

	public ImmutableArray<string> Keys { get; } = [..Values.Select(static value => value.Key)];

	/// <summary>Null if it has no number.</summary>
	public ReportedValue? Number { get; } = Values.FirstOrDefault(static value => value.IsNumber);

	/// <summary>It is one thing that is so or not, such as "Landed".</summary>
	public bool IsYesOrNo => Values is [{ IsNumber: false, Entry.ValueName: null or "" }];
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
				? new(ReportedThings.Text(read.Number, number.Entry.Unit), null, false, true)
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

	private sealed record Listed(string Package, string Name, ImmutableArray<ReportedThing> Things);

	/// <summary>What there is follows from the extensions alone, and the lists are asked for all the time.</summary>
	private static readonly ConditionalWeakTable<CustomKinds, StrongBox<ImmutableArray<Listed>>> Known = [];

	public static string GroupOf(string package) => Prefix + ProfileIds.Normalize(package);
	public static bool IsGroup(string? group) => group?.StartsWith(Prefix, StringComparison.Ordinal) == true;

	/// <summary>The name of the extension, such as "Star Citizen". Null if the profile hasn't got it.</summary>
	public static string? NameOf(Workspace work, string? group) => All(work.Kinds).FirstOrDefault(listed => GroupOf(listed.Package) == group)?.Name;

	/// <summary>Everything in one of the groups.</summary>
	public static ImmutableArray<ReportedThing> Of(Workspace work, string? group) => All(work.Kinds).FirstOrDefault(listed => GroupOf(listed.Package) == group)?.Things ?? [];

	public static ReportedThing? Find(Workspace work, string? group, string origin) => Of(work, group).FirstOrDefault(thing => thing.Origin == origin);

	/// <summary>The ids of the groups with their names.</summary>
	public static IEnumerable<(string Group, string Name, string Package)> Names(Workspace work) => All(work.Kinds).Select(static listed => (GroupOf(listed.Package), listed.Name, listed.Package));

	public static Place PlaceOf(Workspace work, string group) => new() { Profile = work.ProfileId, Mode = work.Layer.Id, Tab = EditorTab.Inputs, Group = group };

	/// <summary>All groups of the Inputs tab: those of <see cref="ControlsModel.Inputs"/>, and one for each extension.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="live">What the devices report.</param>
	public static ImmutableArray<ControlGroup> WithInputs(Workspace work, LiveControls? live = null)
	{
		var inputs = ControlsModel.Inputs(work, live);
		return All(work.Kinds) is { IsEmpty: false } all ? [..inputs, ..all.Select(listed => ToGroup(work, listed, inputs))] : inputs;
	}

	private static ControlGroup ToGroup(Workspace work, Listed listed, ImmutableArray<ControlGroup> inputs)
	{
		var added = Added(work, listed.Package);
		var lines = inputs.FirstOrDefault(static group => group.Id == ComputedInputs.Group)?.Lines ?? [];
		return new(GroupOf(listed.Package), listed.Name, "everything it reports, with the values of now",
			[..listed.Things.Select(thing => ToLine(thing, LinesOf(thing.Values, added, lines)))]);
	}

	private static ControlLine ToLine(ReportedThing thing, List<ControlLine> added)
	{
		ImmutableArray<string> uses = [..added.SelectMany(static line => line.Uses).Distinct()];
		ImmutableArray<Endpoint> ends = [..added.Select(static line => line.UseEnd).OfType<Endpoint>()];
		return new()
		{
			Origin = thing.Origin,
			Label = thing.Name,
			End = Endpoint.Plain(thing.Name),
			Thing = thing,
			IsAdded = added.Count > 0,
			// For the width of the column. What it is now changes all the time, and the list must not move with it.
			ListName = Widest(thing),
			Words = [thing.Group, ..thing.Values.Where(static value => !value.IsNumber).SelectMany(static value => (string[])[value.Name, value.Offer.Text])],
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
		ControlsModel.Inputs(work).FirstOrDefault(static group => group.Id == ComputedInputs.Group)?.Lines ?? []);

	private static List<ControlLine> LinesOf(ImmutableArray<ReportedValue> values, List<(string Id, CustomOffer Offer)> added, ImmutableArray<ControlLine> lines) =>
	[
		..from entry in added
		where values.Any(value => ReferenceEquals(value.Offer.Schema, entry.Offer.Schema) && value.Offer.Name == entry.Offer.Name && value.Offer.Group == entry.Offer.Group)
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
			    && ComputedInputs.Schema(work.Kinds, source) is { } schema && CustomOffer.Find(schema, source.Settings) is { } offer)
			{
				added.Add((id, offer));
			}
		}

		return added;
	}

	private static ImmutableArray<Listed> All(CustomKinds kinds) => Known.GetValue(kinds, static kinds => new(Find(kinds))).Value;

	private static ImmutableArray<Listed> Find(CustomKinds kinds) =>
	[
		..from schema in kinds.Select(static kind => kind.Schema)
		where schema.Package is not null && OfferedEntries.HasReadable(schema)
		group schema by ProfileIds.Normalize(schema.Package!) into package
		let schemas = package.OrderBy(static schema => schema.Type, StringComparer.Ordinal).ToImmutableArray()
		let listed = new Listed(schemas[0].Package!, NameOf(schemas), ThingsOf(schemas))
		orderby listed.Name
		select listed,
	];

	private static ImmutableArray<ReportedThing> ThingsOf(ImmutableArray<CustomSchema> schemas)
	{
		var values = schemas.SelectMany(static schema => CustomOffer.Named(schema)
			.Zip(schema.Entries, (offer, entry) => (Offer: offer, Entry: entry))
			.Select(static (pair, index) => new ReportedValue(pair.Offer, pair.Entry, index))
			.Where(value => OfferedEntries.IsReadable(schema, value.Entry)));

		// Within a group in the order of the extension. A number stands where its group is, also if that is of another type.
		return
		[
			..values.GroupBy(static value => value.Offer.Group ?? string.Empty)
				.SelectMany(static group => group.GroupBy(static value => value.Entry.Subject is { Length: > 0 } subject ? subject : value.Entry.Name)
					.Select(thing => new ReportedThing(thing.First().Offer.Schema.Package!, group.Key, thing.Key, [..thing]))),
		];
	}

	/// <summary>What the names of its types have in common: "Star Citizen" of "Star Citizen state" and "Star Citizen value".</summary>
	private static string NameOf(ImmutableArray<CustomSchema> schemas)
	{
		var common = CustomText.Name(schemas[0]).Split(' ');
		foreach (var schema in schemas.AsSpan()[1..])
		{
			var words = CustomText.Name(schema).Split(' ');
			common = [..common.Zip(words).TakeWhile(static pair => pair.First == pair.Second).Select(static pair => pair.First)];
		}

		return common.Length > 0 ? string.Join(' ', common) : CustomText.Name(schemas[0].Package!);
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
		(Math.Round(number, decimals, MidpointRounding.AwayFromZero) + 0.0).ToString(format ?? $"F{decimals}", CultureInfo.InvariantCulture);
}
