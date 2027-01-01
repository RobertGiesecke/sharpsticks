using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What a picker has a line for: a type of an extension, or something that the type offers by name.</summary>
/// <param name="Name">Null for the type itself, with nothing set.</param>
/// <param name="Group">The heading above it.</param>
public sealed record CustomOffer(CustomSchema Schema, string? Name, string? Group, string? Description, JsonObject Values)
{
	/// <summary>The heading above the types themselves, below everything that has a name.</summary>
	private const string Plain = "Set up yourself";

	/// <summary>What the line says, and what the new one is called.</summary>
	public string Text => Name ?? CustomText.Name(Schema);

	/// <summary>What it is. The type itself also says where it comes from. For anything else, its <see cref="Card"/> does.</summary>
	public string About => Name is not null ? Description ?? string.Empty
		: Schema.Description is { Length: > 0 } description ? $"{CustomText.Origin(Schema)}. {description}"
		: CustomText.Origin(Schema);

	/// <summary>The same where nothing else says the group.</summary>
	public string AboutInGroup => Name is null || Group is null ? About : InGroup(Group, About);

	/// <summary>The same with the type, where nothing else says which extension it is from.</summary>
	public string AboutInType => Name is null || Group is null || Group == CustomText.Name(Schema) ? AboutInGroup : InGroup($"{Group}, {CustomText.Name(Schema)}", About);

	public static string InGroup(string group, string about) => about.Length > 0 ? $"{group} · {about}" : group;

	public CardSubject Card => Name is null || Device is not null ? new CardSubject.Custom(Schema.Type, Schema.Package) : new CardSubject.Offer(Schema.Type, Schema.Package, Name, Group);

	/// <summary>The alias of the device that it is about, if the profile has one that will do. It is among the <see cref="Values"/> then.</summary>
	public string? Device { get; init; }

	/// <summary>Everything that these types offer. Those with a name come first.</summary>
	/// <param name="document">Given: what asks a device of a certain maker is there once for each of those that the profile has, and not at all without one.</param>
	public static ImmutableArray<CustomOffer> Of(IEnumerable<CustomSchema> schemas, ProfileDocument? document = null)
	{
		var all = schemas.ToImmutableArray();
		var named = all.SelectMany(schema => document is null ? Named(schema) : Named(schema, document)).ToImmutableArray();
		return
		[
			..named,
			// Whoever picks one of all values never wants the type without one.
			..all.Where(static schema => EachOf(schema) is null).Select(schema => new CustomOffer(schema, null, named.IsEmpty ? null : Plain, null, [])),
		];
	}

	private static CustomSettingSchema? EachOf(CustomSchema schema) => OfferedEntries.EachOf(schema);

	private static IEnumerable<CustomOffer> Named(CustomSchema schema, ProfileDocument document) => OfferedEntries.DeviceOf(schema) is not { } setting
		? Named(schema)
		: OfferedEntries.DevicesFor(document.Devices, setting).SelectMany(device => On(schema, device, document.Devices![device].Name ?? device));

	/// <summary>What a type offers, each for this device. Its name is the heading.</summary>
	public static IEnumerable<CustomOffer> On(CustomSchema schema, string device, string name)
	{
		var setting = OfferedEntries.DeviceOf(schema)!;
		var type = CustomText.Name(schema);
		foreach (var offer in Named(schema))
		{
			var values = (JsonObject)offer.Values.DeepClone();
			values[setting.Name] = device;
			yield return offer with { Values = values, Device = device, Group = offer.Group is null || offer.Group == type ? name : $"{name}, {offer.Group}" };
		}
	}

	public static IEnumerable<CustomOffer> Named(CustomSchema schema)
	{
		var type = CustomText.Name(schema);
		return EachOf(schema) is { } each
			? each.Options.Select(option => new CustomOffer(schema, CustomText.Words(option), type, null, IsUsual(each, option) ? [] : new() { [each.Name] = option }))
			: schema.Entries.OrEmpty().Select(entry => new CustomOffer(schema, entry.Name, entry.Group is { Length: > 0 } group ? group : type, entry.Description, entry.Values));
	}

	// Nobody stores what a setting has anyway.
	private static bool IsUsual(CustomSettingSchema setting, string option) =>
		setting is { Required: false, DefaultJson: { } usual } && JsonNode.Parse(usual) is JsonValue value && value.TryGetValue(out string? text) && text == option;

	/// <summary>The settings for a new one. A device that has to be chosen is there already if the profile has only one.</summary>
	public JsonObject NewValues(ProfileDocument document)
	{
		var values = Values.DeepClone().AsObject();
		foreach (var setting in Schema.Properties.OrEmpty().Where(setting => setting is { Value: CustomValueKinds.InputDevice, Required: true, List: false } && !values.ContainsKey(setting.Name)))
		{
			if (OfferedEntries.DevicesFor(document.Devices, setting).Take(2).ToArray() is [var only])
			{
				values[setting.Name] = only;
			}
		}

		// It is below the rules, where nobody would look for something that has to be chosen first.
		if (Schema.Properties.OrEmpty().FirstOrDefault(static setting => setting is { ShownWithoutRule: true, Required: true }) is { } rest && !values.ContainsKey(rest.Name))
		{
			values[rest.Name] = ValueOutputEdits.First(rest);
		}

		return values;
	}

	/// <summary>Whether this is what somebody has who picked it and changed nothing.</summary>
	public bool IsLike(ProfileDocument document, string type, string? package, JsonObject values) =>
		Name is not null && type == Schema.Type && package == Schema.Package && JsonNode.DeepEquals(values, NewValues(document));

	/// <summary>
	/// The settings that say which of the offers something is. Not the advanced ones: an entry can set those too, such as how long a state
	/// has to hold, and it stays the same entry if somebody changes them.
	/// </summary>
	public static ImmutableArray<string> SettingsOf(CustomSchema schema) => EachOf(schema) is { } each
		? [each.Name]
		: [..schema.Properties.OrEmpty().Where(setting => !setting.Advanced && schema.Entries.OrEmpty().Any(entry => entry.Values.ContainsKey(setting.Name))).Select(static setting => setting.Name)];

	/// <summary>Which of the offers these settings are. Null if they are none of them.</summary>
	public static CustomOffer? Find(CustomSchema schema, JsonObject values)
	{
		var names = SettingsOf(schema);
		return names.IsEmpty ? null : Named(schema).FirstOrDefault(offer => names.All(name =>
			JsonNode.DeepEquals(offer.Values[name], values[name]) && offer.Values.ContainsKey(name) == values.ContainsKey(name)));
	}

	/// <summary>What the chosen settings are about, or else their type.</summary>
	public static string? Describe(CustomSchema? schema, JsonObject values) =>
		schema is null ? null : Find(schema, values)?.Description is { Length: > 0 } description ? description : schema.Description;
}
