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

	/// <summary>The first rule and how many more there are, or why there is none.</summary>
	public string Text => Rules.Length > 1 ? $"{Rules[0]} + {Rules.Length - 1} more" : All;

	/// <summary>All rules, or why there is none.</summary>
	public string All => Output is null ? NotInProfile : Rules.IsEmpty ? "No rule" : string.Join(", ", Rules);

	public Place? Place { get; init; }
	public CardSubject? Subject { get; init; }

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
		..Numbered(work).Select(type => new PickerItem
		{
			Text = $"{CustomText.Name(type.Schema)} number…", Group = Heading, IsNew = true, Sub = "for one that this profile doesn’t have yet",
			Choose = () => AskNumber(type.Schema, type.Number, done),
		}),
	];

	public static ImmutableArray<string> RulesOf(ProfileDocument document, ValueOutputDto output) => [..output.Rules.OrEmpty().Select(rule => ValueOutputEdits.Condition(document, rule.When))];

	/// <summary>The types that need only a number besides the device to say which one it is.</summary>
	private static IEnumerable<(CustomSchema Schema, CustomSettingSchema Number)> Numbered(Workspace work) =>
		from schema in PickerCustom.Schemas(work, CustomCategories.ValueOutput)
		where DeviceSetting(schema) is not null
		let others = schema.Properties.OrEmpty().Where(static setting => setting is { Advanced: false, ShownWithoutRule: false } && setting.Value != CustomValueKinds.InputDevice).ToArray()
		where others is [{ Value: CustomValueKinds.Integer }]
		select (schema, others[0]);

	private static PickerPage AskNumber(CustomSchema schema, CustomSettingSchema number, Action<PictureLight> done) => new()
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
					done(new(schema.Type, schema.Package, PictureLight.TextOf([KeyValuePair.Create(number.Name, (JsonNode?)JsonValue.Create(chosen))])));
					return null;
				},
			},
		],
	};
}
