using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>One place in a profile that follows shared settings.</summary>
internal readonly record struct SharedSettingUse
{
	public required CustomKind Kind { get; init; }

	/// <summary>The id of the named settings that are chosen there, or null.</summary>
	public string? Named { get; init; }

	/// <summary>The stored names of the values that are set there itself, see <see cref="CustomSettingSchema.InPlaceOf"/>.</summary>
	public ImmutableArray<string> Own { get; init; }
}

/// <summary>Who uses which of the settings that are set once.</summary>
internal static class SharedSettingUses
{
	/// <summary>What the code calls a setting.</summary>
	public static string CodeOf(CustomSettingSchema setting) => setting.PropertyCode ?? char.ToUpperInvariant(setting.Name[0]) + setting.Name[1..];

	/// <summary>The value of the taps that the time of a press counts in place of. Null if it has none.</summary>
	public static string? PressValue(PressHow how) => how switch
	{
		PressHow.Tapped or PressHow.ToggledOrHeld => "longestMs",
		PressHow.HeldFor => "heldMs",
		PressHow.PressedTwice or PressHow.PressedOnce => "secondPressMs",
		_ => null,
	};

	public static ImmutableArray<SharedSettingUse> Of(ProfileDocument document, CustomKinds customTypes)
	{
		var uses = ImmutableArray.CreateBuilder<SharedSettingUse>();
		foreach (var part in DocumentParts.Of(document).Concat(document.ValueOutputs.OrEmpty()).Concat(document.Companions.OrEmpty().Where(static companion => companion.Off != true)))
		{
			switch (part)
			{
				case ZoneDto zone:
					Add(SharedSettingTypes.Zones, zone.Settings, zone.PulseMs is null ? [] : ["pulseMs"]);
					break;
				case StepsRouteDto steps:
					Add(SharedSettingTypes.Zones, steps.Settings, [..(ReadOnlySpan<string>)(steps.Margin is null ? [] : ["margin"]), ..(ReadOnlySpan<string>)(steps.PulseMs is null ? [] : ["pulseMs"])]);
					break;
				case CompareSourceDto or RangeSourceDto:
					Add(SharedSettingTypes.Zones, null, []);
					break;
				case PressSourceDto press when PressValue(press.How) is { } time:
					Add(SharedSettingTypes.Taps, press.Settings, [..(ReadOnlySpan<string>)(press.Ms is null ? [] : [time]), ..(ReadOnlySpan<string>)(press.PulseMs is null ? [] : ["pulseMs"])]);
					break;
				case MacroRouteDto { Repeat: { } repeat }:
					Add(SharedSettingTypes.Macros, repeat.Settings, repeat.PauseMs is null ? [] : ["pauseMs"]);
					break;
				case WaitHeldDto held:
					Add(SharedSettingTypes.Macros, held.Settings, []);
					break;
				case ICustomDto custom:
					AddCustom(customTypes.Find(custom.Type, custom.Package)?.Schema, custom.Values);
					break;
				case JsonObject json when DocumentParts.KindOf(json) is { } kind:
					AddJson(json, kind);
					break;
			}
		}

		return uses.ToImmutable();

		void Add(string type, string? named, ImmutableArray<string> own) => uses.Add(new() { Kind = BuiltInSharedSettings.Find(type)!, Named = named, Own = own });

		// Inside of a custom type. The records are only made when one is used, so here it is still the text.
		void AddJson(JsonObject json, string kind)
		{
			switch (kind)
			{
				case "press" when Text(json["how"]) is not ("toggled" or "pressedWhile"):
					Add(SharedSettingTypes.Taps, Text(json["settings"]), []);
					break;
				case "compare" or "range":
					Add(SharedSettingTypes.Zones, null, []);
					break;
				case WaitHeldDto.Kind:
					Add(SharedSettingTypes.Macros, Text(json["settings"]), []);
					break;
				default:
					if (Text(json["type"]) is { } type && json["values"] is JsonObject values)
					{
						AddCustom(customTypes.Find(type, Text(json["package"]))?.Schema, values);
					}

					break;
			}
		}

		void AddCustom(CustomSchema? schema, JsonObject values)
		{
			if (schema?.Type == BuiltInSources.ValueZone && schema.Package is null)
			{
				Add(SharedSettingTypes.Zones, null, []);
			}

			foreach (var setting in schema?.Properties.OrEmpty() ?? [])
			{
				if (setting.Value == CustomValueKinds.SharedSettings && customTypes.FindSharedSettings(schema!, setting) is { } kind)
				{
					uses.Add(new()
					{
						Kind = kind, Named = Text(values[setting.Name]),
						Own = [..schema!.Properties.Where(own => own.SettingsFrom == setting.Name && own.InPlaceOf is not null && values[own.Name] is not null).Select(static own => own.InPlaceOf!)],
					});
				}
			}
		}

		static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
	}

	/// <summary>
	/// The profile for somebody else: what it takes from this PC goes along as defaults of the profile, and it does the same there. Only for what it
	/// uses, and only where it says nothing itself.
	/// </summary>
	public static ProfileDocument WithThisPc(ProfileDocument document, StoredDefaults? ofThisPc, CustomKinds customTypes)
	{
		if (ofThisPc is null || ofThisPc.Defaults.OrEmpty().IsEmpty)
		{
			return document;
		}

		var used = Of(document, customTypes).Select(static use => use.Kind.Schema).Distinct(ReferenceEqualityComparer.Instance).Cast<CustomSchema>().ToArray();
		var defaults = document.Defaults.OrEmpty();
		foreach (var given in ofThisPc.Defaults)
		{
			if (given.Values is not { Count: > 0 } values || !used.Any(schema => given.IsFor(schema.Type, schema.Package)))
			{
				continue;
			}

			var index = -1;
			for (var at = 0; at < defaults.Length && index < 0; at++)
			{
				index = defaults[at].IsFor(given.Type, given.Package) ? at : -1;
			}

			var own = index < 0 ? new() { Type = given.Type, Package = given.Package } : defaults[index];
			var named = own.Named is { } id ? document.NamedSettings?.GetValueOrDefault(id)?.Values : null;
			var together = own.Values?.DeepClone().AsObject() ?? [];
			foreach (var (name, value) in values)
			{
				if (!together.ContainsKey(name) && named?.ContainsKey(name) != true)
				{
					together[name] = value?.DeepClone();
				}
			}

			own = own with { Values = together.Count == 0 ? null : together };
			defaults = index < 0 ? defaults.Add(own) : defaults.SetItem(index, own);
		}

		return defaults.IsEmpty ? document : document with { Defaults = defaults };
	}
}
