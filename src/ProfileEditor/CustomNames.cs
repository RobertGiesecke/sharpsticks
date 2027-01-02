using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the outputs from the user's own code and from packages are called. They have no names of their own, so their settings say which one it is.</summary>
internal static class CustomNames
{
	/// <summary>The types that one page knows.</summary>
	internal sealed class OfPage
	{
		public CustomKinds Kinds { get; set; } = CustomKinds.Empty;
	}

	// Names are asked for in many places that only have the document. The page shows one profile at a time.
	private static readonly OfPage _Only = new();
	private static readonly AsyncLocal<OfPage?> _OfTest = new();

	private static OfPage Page => _OfTest.Value ?? _Only;
	private static CustomKinds Kinds => Page.Kinds;

	/// <summary>The descriptions of the types that the shown profile has now.</summary>
	public static void Use(CustomKinds kinds) => Page.Kinds = kinds;

	/// <summary>For tests, which have several pages at the same time.</summary>
	internal static void UseFor(OfPage page) => _OfTest.Value = page;

	/// <summary>The name of the type alone.</summary>
	public static string OfType(ICustomDto custom) => Kinds.Find(custom.Type, custom.Package) is { } kind ? CustomText.Name(kind.Schema) : CustomText.Name(custom.Type);

	/// <summary>Whether whoever wrote the type has given it a name for users.</summary>
	public static bool HasLabel(ICustomDto custom) => Kinds.Find(custom.Type, custom.Package)?.Schema.Label is { Length: > 0 };

	/// <summary>See <see cref="ComputedInputs.DevicesOf"/>.</summary>
	public static string? DevicesOf(ProfileDocument document, ComputedSourceDto source) => ComputedInputs.DevicesOf(document, Kinds.Find(source.Type, source.Package)?.Schema, source);

	/// <summary>See <see cref="ComputedInputs.OfferedName"/>.</summary>
	public static string? Offered(ProfileDocument document, ComputedSourceDto source) => ComputedInputs.OfferedName(document, Kinds, source);

	/// <summary>What an extension offers, at its place in a condition. It has the extension's name for it and never one of the user's.</summary>
	public static Endpoint Direct(ProfileDocument document, ComputedSourceDto source)
	{
		var (name, group) = DirectOffers.NameOf(document, Kinds, source);
		return new(name, group, $"{group}, {name}");
	}

	/// <summary>What the value of a comparison is in, such as "m". Null if it has none.</summary>
	public static string? UnitOf(ProfileDocument document, AxisSourceDto value) => ComputedInputs.NumberOf(document, Kinds, value)?.Unit;

	/// <summary>The edges of a zone as a text, with the unit of its value.</summary>
	public static string ZoneOf(ProfileDocument document, AxisSourceDto? along, double min, double max) =>
		along is not null && ComputedInputs.NumberOf(document, Kinds, along) is { } number ? ValueNumbers.Zone(min, max, number.Unit) : AxisZoneEdits.Text(min, max);

	/// <summary>"Virpil shift: Left stick, Shift 3".</summary>
	public static string OfOutput(ProfileDocument document, ICustomDto target) =>
		Which(document, target) is { Length: > 0 } which ? $"{OfType(target)}: {which}" : OfType(target);

	/// <summary>The settings that say which output of its type it is: "Left stick, Shift 3". Empty if it has none.</summary>
	public static string Which(ProfileDocument document, ICustomDto target)
	{
		var schema = Kinds.Find(target.Type, target.Package)?.Schema;
		var values = CustomValueJson.ToElement(target.Values);
		List<string> parts = [];
		if (schema is null)
		{
			parts.AddRange(target.Values.Select(entry => Unknown(document, entry.Key, entry.Value)).OfType<string>());
		}
		else
		{
			foreach (var setting in schema.Properties.OrEmpty().Where(static setting => setting is { Advanced: false, ShownWithoutRule: false }))
			{
				if (values.TryGetProperty(setting.Name, out var value))
				{
					var text = CustomText.Text(document, setting, value);
					parts.Add(SaysItself(setting) ? text : $"{Lower(CustomText.Label(setting))} {text}");
				}
			}
		}

		return string.Join(", ", parts);
	}

	/// <summary>Whether something has to be chosen before it can work.</summary>
	public static bool IsLacking(ICustomDto target) =>
		Kinds.Find(target.Type, target.Package)?.Schema.Properties.OrEmpty().Any(setting => setting.Required && !target.Values.ContainsKey(setting.Name)) != false;

	/// <summary>A number or "on" needs to say what it is about.</summary>
	private static bool SaysItself(CustomSettingSchema setting) => setting.Value is CustomValueKinds.Text or CustomValueKinds.Enum or CustomValueKinds.InputDevice or CustomValueKinds.OutputDevice
		or CustomValueKinds.Layer or CustomValueKinds.Process or CustomValueKinds.Key or CustomValueKinds.MouseButton or CustomValueKinds.ButtonTarget or CustomValueKinds.ButtonSource or CustomValueKinds.AxisSource;

	/// <summary>While its code isn't there, the settings are all that is known. A device is still one of the profile's.</summary>
	private static string? Unknown(ProfileDocument document, string setting, JsonNode? value) => value is not JsonValue plain ? null
		: plain.GetValueKind() == JsonValueKind.String && plain.GetValue<string>() is var text
			? document.Devices?.GetValueOrDefault(text)?.Name ?? document.Outputs?.GetValueOrDefault(text)?.ShownName ?? CustomText.Words(text)
			: $"{Lower(CustomText.Words(setting))} {plain.GetValueKind() switch { JsonValueKind.True => "on", JsonValueKind.False => "off", _ => plain.ToJsonString() }}";

	private static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];

	/// <summary>The output with this <see cref="KeyOf"/>. One that the profile doesn't use is called like its type.</summary>
	public static string OfKey(ProfileDocument document, string key) =>
		CustomOutputUses.Of(document, null).FirstOrDefault(target => KeyOf(target) == key) is { } used ? OfOutput(document, used) : CustomText.Name(key.Split(' ')[0]);

	/// <inheritdoc cref="CustomOutputUses.KeyOf"/>
	public static string KeyOf(CustomButtonTargetDto target) => CustomOutputUses.KeyOf(target);
}
