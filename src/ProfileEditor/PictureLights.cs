using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the page says about the light of a zone.</summary>
/// <param name="Name">The user's name for it, or which one of its type it is.</param>
/// <param name="Output">The output of this profile that sets it. Null if the profile has none.</param>
/// <param name="Rules">What each rule waits for, in their order.</param>
public sealed record ZoneLight(string Name, ValueOutputDto? Output, ImmutableArray<string> Rules)
{
	public const string NotInProfile = "Not in this profile";
	public const string AddIt = "Add to profile";

	/// <summary>The first rule and how many more there are, or why there is none.</summary>
	public string Text => Rules.Length > 1 ? $"{Rules[0]} + {Rules.Length - 1} more" : All;

	/// <summary>All rules, or why there is none.</summary>
	public string All => Output is null ? NotInProfile : Rules.IsEmpty ? "No rule" : string.Join(", ", Rules);

	public Place? Place { get; init; }
	public CardSubject? Subject { get; init; }

	/// <summary>The profile doesn't have it, and a click adds it.</summary>
	public bool CanAdd { get; init; }

	/// <summary>It is the output that the list above has selected.</summary>
	public bool IsCurrent { get; init; }

	/// <summary>It has a rule, which is for a light what a route is for a button.</summary>
	public bool IsRouted => !Rules.IsEmpty;

	/// <summary>What its two lines need.</summary>
	public double Width => Math.Max(PictureLabels.WidthFor(Name) + PictureLabels.SignWidth, PictureLabels.WidthFor(Text));

	public const double Height = 2.0 * PictureLabels.LineHeight;
}

/// <summary>
/// The lights on the pictures. A zone belongs to the device, which several profiles can share, so it says which light it is and not
/// which output of a profile.
/// </summary>
internal static class PictureLights
{
	/// <summary>Which light of the device an output sets.</summary>
	/// <returns>Null if the output isn't about this device.</returns>
	public static PictureLight? Of(ValueOutputDto output, string alias, CustomKinds kinds)
	{
		var schema = ValueOutputEdits.Schema(kinds, output);
		var ofDevice = output.Values.Where(entry => IsDevice(schema, entry, alias)).Select(static entry => entry.Key).ToHashSet();
		return ofDevice.Count == 0 ? null : new(output.Type, output.Package, PictureLight.TextOf(output.Values.Where(entry => !ofDevice.Contains(entry.Key) && SaysWhich(schema, entry)).Concat(UsualOnes())));

		// Whether a usual value is written out makes no other light of it.
		IEnumerable<KeyValuePair<string, JsonNode?>> UsualOnes() => (schema?.Properties.OrEmpty() ?? [])
			.Where(setting => setting is { Advanced: false, ShownWithoutRule: false } && setting.DefaultJson is not null && !output.Values.ContainsKey(setting.Name))
			.Select(static setting => KeyValuePair.Create(setting.Name, JsonNode.Parse(setting.DefaultJson!))).Where(static entry => entry.Value is not null);
	}

	/// <summary>The outputs of the profile that are about this device.</summary>
	public static ImmutableArray<(ValueOutputDto Output, PictureLight Light)> All(ProfileDocument document, string alias, CustomKinds kinds) =>
		[..ValueOutputEdits.All(document).Select(output => (output, Of(output, alias, kinds))).Where(static pair => pair.Item2 is not null).Select(static pair => (pair.output, pair.Item2!))];

	/// <summary>Those with a rule that are on no picture of the device.</summary>
	public static IEnumerable<(ValueOutputDto Output, PictureLight Light)> Unplaced(ProfileDocument document, string alias, CustomKinds kinds)
	{
		var placed = PictureEdits.Of(document, alias).SelectMany(static picture => picture.Zones).Select(static zone => zone.Light).OfType<PictureLight>().ToList();
		return All(document, alias, kinds).Where(pair => !pair.Output.Rules.OrEmpty().IsEmpty && !placed.Exists(light => IsSame(light, pair.Light)));
	}

	public static ValueOutputDto? Find(ProfileDocument document, string alias, PictureLight light, CustomKinds kinds) =>
		All(document, alias, kinds).FirstOrDefault(pair => IsSame(pair.Light, light)).Output;

	/// <summary>The device and the zone of the light that an output sets. Null if it is on no picture.</summary>
	public static string? DeviceOf(ProfileDocument document, ValueOutputDto output, CustomKinds kinds) => document.Devices?.Keys.FirstOrDefault(alias =>
		Of(output, alias, kinds) is { } light && PictureEdits.Of(document, alias).Any(picture => picture.Zones.Any(zone => zone.Light is { } shown && IsSame(shown, light))));

	private static bool IsSame(PictureLight one, PictureLight other) =>
		one.Type == other.Type && string.Equals(one.Package, other.Package, StringComparison.OrdinalIgnoreCase) && one.Settings == other.Settings;

	/// <summary>The zones of the device that have this light, each with its picture.</summary>
	public static IEnumerable<(DevicePicture Picture, PictureZone Zone)> ZonesOf(ProfileDocument document, string alias, PictureLight light) =>
		from picture in PictureEdits.Of(document, alias)
		from zone in picture.Zones
		where zone.Light is { } shown && IsSame(shown, light)
		select (picture, zone);

	/// <summary>Where it is on the device: the control of each of its zones, and of one without a control the picture. Empty if it is on none.</summary>
	/// <returns>The names, and whether a control is among them. Those come first.</returns>
	public static (string Names, bool IsControl) PlaceOf(ProfileDocument document, string alias, PictureLight light)
	{
		var zones = ZonesOf(document, alias, light).Select(at => (Control: ControlOf(document, alias, at.Zone), at.Picture.Name)).OrderBy(static at => at.Control is null).ToList();
		return (string.Join(", ", zones.Select(static at => at.Control ?? at.Name).OfType<string>().Distinct()), zones is [{ Control: not null }, ..]);
	}

	private static string? ControlOf(ProfileDocument document, string alias, PictureZone zone) => LinkedZones.WholeOf(DeviceOf(document, alias), zone) is { } id ? InputNames.OfGroup(DeviceOf(document, alias)!, id)
		: PictureEdits.ControlOf(alias, zone) switch
		{
			HatSourceDto hat when zone.Direction is null => $"Hat {hat.Hat}",
			{ } control => new RouteText(document).SourceOf(control).Name,
			_ => null,
		};

	private static DeviceDto? DeviceOf(ProfileDocument document, string alias) => document.Devices?.GetValueOrDefault(alias);

	/// <summary>The lights that share a zone with one of these inputs, or with all of a group.</summary>
	/// <param name="group">The group of the device that the input belongs to, or that is meant as a whole.</param>
	public static IEnumerable<PictureLight> LightsAt(ProfileDocument document, string alias, DeviceInput? input, string? group)
	{
		var device = DeviceOf(document, alias);
		return PictureEdits.Of(document, alias).SelectMany(static picture => picture.Zones)
			.Where(zone => zone.Light is not null && (LinkedZones.WholeOf(device, zone) is { } whole ? whole == group : input is { } one ? LinkedZones.InputsOf(device, zone).Contains(one) : group is not null && LinkedZones.GroupOf(device, zone) == group))
			.Select(static zone => zone.Light!).Distinct();
	}

	/// <summary>What it is, whatever the user calls it: "Virpil light, light 5".</summary>
	public static string Kind(ProfileDocument document, PictureLight light)
	{
		var plain = new ValueOutputDto { Id = string.Empty, Type = light.Type, Package = light.Package, Values = light.Values };
		return CustomNames.Which(document, plain) is { Length: > 0 } which ? $"{CustomNames.OfType(plain)}, {which}" : CustomNames.OfType(plain);
	}

	/// <summary>The name without the device, whose picture it is: "Virpil light 5".</summary>
	public static string Name(ProfileDocument document, PictureLight light, ValueOutputDto? output)
	{
		if (output?.Name is { Length: > 0 } name)
		{
			return name;
		}

		var plain = new ValueOutputDto { Id = string.Empty, Type = light.Type, Package = light.Package, Values = light.Values };
		return plain.Values is { Count: 1 } values && values.First().Value is JsonValue only && only.GetValueKind() == JsonValueKind.Number
			? $"{CustomNames.OfType(plain)} {only.ToJsonString()}"
			: CustomNames.OfOutput(document, plain);
	}

	/// <summary>
	/// An output as what an input is used for. Without a name of the user's it is called as on the pictures, and the device is beside the name:
	/// whoever shows it leaves that out where it is the same device.
	/// </summary>
	public static Endpoint EndOf(ProfileDocument document, ValueOutputDto output, CustomKinds kinds)
	{
		var end = ValueOutputEdits.End(document, output);
		return NameIn(document, output, kinds) is var (device, name) ? end with { Name = name, Group = device, IsNamed = false } : end;
	}

	/// <summary>The device and what the output is called beside it. Null if it has a name of the user's, or if it isn't about a device.</summary>
	public static (string Device, string Name)? NameIn(ProfileDocument document, ValueOutputDto output, CustomKinds kinds)
	{
		if (output.Name is not { Length: > 0 })
		{
			foreach (var (alias, device) in document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty)
			{
				if (Of(output, alias, kinds) is { } light)
				{
					return (device.Name ?? alias, Name(document, light, output));
				}
			}
		}

		return null;
	}

	// While its code isn't there, the text says it.
	private static bool IsDevice(CustomSchema? schema, KeyValuePair<string, JsonNode?> entry, string alias) =>
		(schema is null || schema.Find(entry.Key)?.Value == CustomValueKinds.InputDevice) && entry.Value is JsonValue value && value.TryGetValue(out string? text) && ProfileIds.Comparer.Equals(text, alias);

	/// <summary>What is behind Advanced says how it is set, and not which one it is. Neither does what it shows without a rule.</summary>
	private static bool SaysWhich(CustomSchema? schema, KeyValuePair<string, JsonNode?> entry) => entry.Value is not null && schema?.Find(entry.Key) is null or { Advanced: false, ShownWithoutRule: false };

	/// <summary>The zone with this light, or without one.</summary>
	public static ProfileDocument Set(ProfileDocument document, string alias, string pictureId, string zoneId, PictureLight? light) =>
		PictureEdits.ChangeZone(document, alias, pictureId, zoneId, zone => zone with { Light = light });

	/// <summary>The setting that has the device. Null if the type has none, or if its code isn't there.</summary>
	private static CustomSettingSchema? DeviceSetting(CustomSchema? schema) => schema?.Properties.OrEmpty().FirstOrDefault(static setting => setting.Value == CustomValueKinds.InputDevice);

	private static CustomSchema? Schema(PictureLight light, CustomKinds kinds) =>
		kinds.Find(light.Type, light.Package)?.Schema is { Category: CustomCategories.ValueOutput } schema ? schema : null;

	public static bool CanAdd(PictureLight light, CustomKinds kinds) => DeviceSetting(Schema(light, kinds)) is not null;

	/// <summary>Adds the output for a light that only the picture knows.</summary>
	public static ProfileDocument Add(ProfileDocument document, string alias, PictureLight light, CustomKinds kinds, string id)
	{
		if (DeviceSetting(Schema(light, kinds)) is not { } device || Find(document, alias, light, kinds) is not null)
		{
			return document;
		}

		var values = light.Values;
		values[device.Name] = alias;
		return document with { ValueOutputs = ValueOutputEdits.All(document).Add(new() { Id = id, Type = light.Type, Package = light.Package, Values = values }) };
	}

	/// <summary>The same as a step of its own. Afterwards the output is where the place leads.</summary>
	/// <returns>The id of the new output.</returns>
	public static string AddTo(Workspace work, string alias, PictureLight light)
	{
		var id = ModeEdits.NewId(work.Document, "vo");
		work.EndStep();
		work.Edit(document => Add(document, alias, light, work.Kinds, id));
		work.EndStep();
		return id;
	}

	/// <summary>Where the list of outputs has one.</summary>
	public static Place PlaceOf(Workspace work, string output) => new()
	{
		Profile = work.ProfileId, Mode = work.Layer.Id, Tab = EditorTab.Outputs, Group = ControlsModel.ExtensionsGroup, Origin = ValueOutputEdits.Origin(output),
	};

	/// <summary>The lights on the pictures of a device that the profile could have and doesn't.</summary>
	public static IEnumerable<PictureLight> Missing(Workspace work, string alias) => PictureEdits.Of(work.Document, alias)
		.SelectMany(static picture => picture.Zones).Select(static zone => zone.Light).OfType<PictureLight>().Distinct()
		.Where(light => CanAdd(light, work.Kinds) && Find(work.Document, alias, light, work.Kinds) is null);

	// ---- Choosing one ----------------------------------------------------------------------------

	private const string Heading = "Outputs of extensions";

	/// <summary>The lines for the list of controls that a zone can stand for.</summary>
	/// <param name="done">Gets the light that was chosen.</param>
	public static IEnumerable<PickerItem> Items(Workspace work, string alias, Action<PictureLight> done) =>
	[
		..All(work.Document, alias, work.Kinds).DistinctBy(static pair => pair.Light).Select(pair => new PickerItem
		{
			Text = Name(work.Document, pair.Light, pair.Output), Group = Heading, Category = CustomNames.OfType(pair.Output), Of = ValueOutputEdits.End(work.Document, pair.Output),
			Sub = string.Join(", ", RulesOf(work.Document, pair.Output)),
			Choose = () =>
			{
				done(pair.Light);
				return null;
			},
		}),
		..Numbered(work, alias).Select(type => new PickerItem
		{
			Text = $"{CustomText.Name(type.Schema)} number…", Group = Heading, IsNew = true, Sub = "for one that this profile doesn’t have yet",
			Choose = () => AskNumber(work, alias, type.Schema, type.Number, done),
		}),
	];

	public static ImmutableArray<string> RulesOf(ProfileDocument document, ValueOutputDto output) => [..output.Rules.OrEmpty().Select(rule => ValueOutputEdits.Condition(document, rule))];

	/// <summary>What the button at a zone says. Null if no extension of the profile has a light or another output for this device.</summary>
	/// <param name="now">The one that the zone has.</param>
	public static string? Question(Workspace work, string alias, ZoneLight? now) => Numbered(work, alias).Select(static type => type.Schema).ToArray() switch
	{
		[] => null,
		_ when now is not null => $"Change {now.Name}…",
		[var only] => $"Add {CustomText.Name(only)}…",
		_ => "Add an output…",
	};

	/// <summary>Asks which light is at a zone: one of the profile that this picture doesn't show, or any other by its number.</summary>
	/// <param name="now">The one that the zone has.</param>
	/// <param name="done">Gets the light that was chosen.</param>
	public static PickerPage Ask(Workspace work, string alias, string pictureId, PictureLight? now, Action<PictureLight> done)
	{
		var shown = PictureEdits.Of(work.Document, alias).FirstOrDefault(picture => picture.Id == pictureId)?.Zones.Select(static zone => zone.Light).OfType<PictureLight>().ToHashSet() ?? [];
		var types = Numbered(work, alias).ToArray();
		return types is [var only] ? OfType(only) : new()
		{
			Title = "Which output?",
			Items = [..types.Select(type => new PickerItem { Text = $"{CustomText.Name(type.Schema)}…", Of = new CardSubject.Custom(type.Schema.Type, type.Schema.Package), Choose = () => OfType(type) }), ..Listed(null)],
		};

		PickerPage OfType((CustomSchema Schema, CustomSettingSchema Number) type)
		{
			var items = Listed(type.Schema);
			var next = now is not null && IsOf(now, type.Schema) ? NumberIn(now, type.Number) : Next(work, alias, type.Schema, type.Number);
			var page = AskNumber(work, alias, type.Schema, type.Number, done);
			return page with
			{
				IsText = items.IsEmpty,
				Items = items,
				Heading = "In this profile",
				NoMatch = page.Hint,
				Start = next is { } number ? number.ToString(CultureInfo.InvariantCulture) : string.Empty,
				// A line of the list says the same.
				Create = typed => [..page.Create!(typed).Where(made => !items.Any(item => item.Text == made.Text))],
			};
		}

		ImmutableArray<PickerItem> Listed(CustomSchema? schema) =>
		[
			..All(work.Document, alias, work.Kinds).Where(pair => (schema is null || IsOf(pair.Light, schema)) && !shown.Contains(pair.Light)).DistinctBy(static pair => pair.Light).Select(pair => new PickerItem
			{
				Text = Name(work.Document, pair.Light, pair.Output), Sub = string.Join(", ", RulesOf(work.Document, pair.Output)), Of = new CardSubject.Light(alias, pair.Light),
				Words = [Kind(work.Document, pair.Light)],
				Choose = () =>
				{
					Take(work, alias, pair.Light, done);
					return null;
				},
			}),
		];
	}

	internal static bool IsOf(PictureLight light, CustomSchema schema) => light.Type == schema.Type && string.Equals(light.Package, schema.Package, StringComparison.OrdinalIgnoreCase);

	private static long? NumberIn(PictureLight light, CustomSettingSchema number) => light.Values[number.Name] is JsonValue value && value.TryGetValue(out long set) ? set : null;

	private static void Take(Workspace work, string alias, PictureLight light, Action<PictureLight> done)
	{
		PicturesView.Of(work).LastLights[alias] = light;
		done(light);
	}

	/// <summary>The next one that no zone of the device has: after the one that was set last, or else the lowest.</summary>
	private static long? Next(Workspace work, string alias, CustomSchema schema, CustomSettingSchema number)
	{
		var taken = PictureEdits.Of(work.Document, alias).SelectMany(static picture => picture.Zones).Select(static zone => zone.Light).OfType<PictureLight>()
			.Where(light => IsOf(light, schema)).Select(light => NumberIn(light, number)).OfType<long>().ToHashSet();
		var least = (long)(number.Min ?? 1.0);
		var most = (long)(number.Max ?? long.MaxValue);
		var last = PicturesView.Of(work).LastLights.GetValueOrDefault(alias) is { } light && IsOf(light, schema) && NumberIn(light, number) is { } set && taken.Contains(set) ? set
			: taken.Count > 0 ? taken.Max() : least - 1;
		return From(last + 1) ?? From(least);

		long? From(long first)
		{
			// Each that is taken is passed once at most.
			for (var at = first; at <= most && at - first <= taken.Count; at++)
			{
				if (!taken.Contains(at))
				{
					return at;
				}
			}

			return null;
		}
	}

	/// <summary>The types that need only a number besides the device to say which one it is, and that will do with this device.</summary>
	private static IEnumerable<(CustomSchema Schema, CustomSettingSchema Number)> Numbered(Workspace work, string alias) =>
		from schema in PickerCustom.Schemas(work, CustomCategories.ValueOutput)
		where DeviceSetting(schema) is { } device && OfferedEntries.DevicesFor(work.Document.Devices, device).Contains(alias, ProfileIds.Comparer)
		let others = schema.Properties.OrEmpty().Where(static setting => setting is { Advanced: false, ShownWithoutRule: false } && setting.Value != CustomValueKinds.InputDevice).ToArray()
		where others is [{ Value: CustomValueKinds.Integer }]
		select (schema, others[0]);

	private static PickerPage AskNumber(Workspace work, string alias, CustomSchema schema, CustomSettingSchema number, Action<PictureLight> done) => new()
	{
		Title = $"Which {CustomText.Label(number).ToLowerInvariant()}?",
		Note = number.Description,
		IsText = true,
		Hint = number is { Min: { } least, Max: { } most } ? string.Create(CultureInfo.InvariantCulture, $"Type a number from {least} to {most}.") : "Type a number, such as 5.",
		Create = typed => !long.TryParse(typed, NumberStyles.None, CultureInfo.InvariantCulture, out var chosen) || chosen < number.Min || chosen > number.Max ? [] :
		[
			new()
			{
				Text = $"{CustomText.Name(schema)} {typed}", IsNew = true,
				Choose = () =>
				{
					Take(work, alias, new(schema.Type, schema.Package, PictureLight.TextOf([KeyValuePair.Create(number.Name, (JsonNode?)JsonValue.Create(chosen))])), done);
					return null;
				},
			},
		],
	};
}
