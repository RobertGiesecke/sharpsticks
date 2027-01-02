using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Outputs with values of their own, such as a light with a color: what the page calls them, and every change of them and their rules.</summary>
internal static class ValueOutputEdits
{
	/// <summary>The part of the profile that has them.</summary>
	public const string Part = "valueOutputs";

	private const string OriginStart = "value ";

	/// <summary>What the list has as <see cref="ControlLine.Origin"/>. The key of an output button starts with its type, which has no space.</summary>
	public static string Origin(string id) => OriginStart + ProfileIds.Normalize(id);

	public static ImmutableArray<ValueOutputDto> All(ProfileDocument document) => document.ValueOutputs.OrEmpty();

	public static ValueOutputDto? Find(ProfileDocument document, string? id) => id is null ? null : All(document).FirstOrDefault(output => ProfileIds.Comparer.Equals(output.Id, id));

	public static int IndexOf(ProfileDocument document, string id) => All(document).ToList().FindIndex(output => ProfileIds.Comparer.Equals(output.Id, id));

	/// <summary>Where it is in the file, as the problems name it.</summary>
	public static string Path(ProfileDocument document, string id) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Part}[{IndexOf(document, id)}]");

	/// <summary>The user's name, or which one of its type it is: "Virpil light: Left stick, light 3".</summary>
	public static string Name(ProfileDocument document, ValueOutputDto output) => output.Name is { Length: > 0 } name ? name : CustomNames.OfOutput(document, output);

	public static CustomSchema? Schema(CustomKinds? kinds, ValueOutputDto output) =>
		kinds?.Find(output.Type, output.Package) is { Schema: { Category: CustomCategories.ValueOutput } schema } ? schema : null;

	public static Endpoint End(ProfileDocument document, ValueOutputDto output) => new(Name(document, output), string.Empty, CustomNames.OfOutput(document, output), IsNamed: true,
		Rename: (changed, name) => Change(changed, output.Id, one => one with { Name = name?.Trim() is { Length: > 0 } given ? given : null }))
	{
		Control = output,
	};

	/// <summary>A new one with what the offer sets. Its form then says what else it needs.</summary>
	public static ProfileDocument Add(ProfileDocument document, CustomOffer offer, string id) => document with
	{
		ValueOutputs = All(document).Add(new() { Id = id, Name = offer.Name, Type = offer.Schema.Type, Package = offer.Schema.Package, Values = offer.NewValues(document) }),
	};

	public static ProfileDocument Change(ProfileDocument document, string id, Func<ValueOutputDto, ValueOutputDto> change) =>
		IndexOf(document, id) is >= 0 and var index && All(document) is var all ? document with { ValueOutputs = all.SetItem(index, change(all[index])) } : document;

	public static ProfileDocument Remove(ProfileDocument document, string id) => With(document, [..All(document).Where(output => !ProfileIds.Comparer.Equals(output.Id, id))]);

	private static ProfileDocument With(ProfileDocument document, ImmutableArray<ValueOutputDto> outputs) => document with { ValueOutputs = outputs.IsEmpty ? null : outputs };

	// ---- Rules -----------------------------------------------------------------------------------

	/// <summary>Changes the list of rules. An empty one isn't written.</summary>
	public static ProfileDocument ChangeRules(ProfileDocument document, string id, Func<ImmutableArray<OutputRuleDto>, ImmutableArray<OutputRuleDto>> change) =>
		Change(document, id, output => change(output.Rules.OrEmpty()) is var rules ? output with { Rules = rules.IsEmpty ? null : rules } : output);

	/// <summary>Puts a rule at another place, or a copy of it.</summary>
	/// <param name="to">The place before the rule is taken out of its own.</param>
	/// <param name="copyId">The id of the copy. Null moves the rule itself.</param>
	/// <returns>The list, and where the rule is in it. Null if nothing changes.</returns>
	public static (ImmutableArray<OutputRuleDto> Rules, int Index)? Move(ImmutableArray<OutputRuleDto> rules, int from, int to, string? copyId)
	{
		if (from < 0 || from >= rules.Length || to < 0 || to > rules.Length)
		{
			return null;
		}

		if (copyId is not null)
		{
			return (rules.Insert(to, rules[from] with { Id = copyId, Value = rules[from].Value?.DeepClone(), HighEnd = rules[from].HighEnd?.DeepClone() }), to);
		}

		var index = to > from ? to - 1 : to;
		return index == from ? null : (rules.RemoveAt(from).Insert(index, rules[from]), index);
	}

	/// <summary>Without the rules for a mode that goes.</summary>
	public static ProfileDocument WithoutMode(ProfileDocument document, string mode) =>
		!All(document).Any(output => output.Rules.OrEmpty().Any(rule => IsForMode(rule, mode))) ? document : document with
		{
			ValueOutputs = [..All(document).Select(output => output.Rules.OrEmpty().RemoveAll(rule => IsForMode(rule, mode)) is var rest ? output with { Rules = rest.IsEmpty ? null : rest } : output)],
		};

	/// <summary>What a new rule shows until the user chooses: the defaults of the extension, and where it has none, the lowest value or the first one to choose from.</summary>
	public static JsonNode First(CustomSettingSchema shown)
	{
		if (shown.Value != CustomValueKinds.Parts)
		{
			return Usual(shown) ?? shown.Value switch
			{
				CustomValueKinds.Boolean => JsonValue.Create(false),
				CustomValueKinds.Enum => JsonValue.Create(shown.Options.OrEmpty().FirstOrDefault() ?? string.Empty),
				CustomValueKinds.Text => JsonValue.Create(string.Empty),
				_ => Lowest(shown),
			};
		}

		var parts = Usual(shown) as JsonObject ?? [];
		foreach (var part in shown.Parts.OrEmpty().Where(part => !parts.ContainsKey(part.Name)))
		{
			parts[part.Name] = First(part);
		}

		return parts;
	}

	private static JsonNode? Usual(CustomSettingSchema setting) => setting.DefaultJson is { } json ? JsonNode.Parse(json) : null;

	private static JsonNode Lowest(CustomSettingSchema setting)
	{
		var number = setting.Choices is { IsDefaultOrEmpty: false } choices ? choices[0] : setting.Min ?? (setting.MinExclusive is { } above ? above + 1.0 : 0.0);
		return setting.Integer ? JsonValue.Create((long)number) : JsonValue.Create(number);
	}

	private static bool IsForMode(OutputRuleDto rule, string mode) => rule.When is LayerConditionDto when && ProfileIds.Comparer.Equals(when.Layer, mode);

	// ---- Without a rule --------------------------------------------------------------------------

	/// <summary>The setting that says what the output shows while no rule counts. Null if the device decides then.</summary>
	public static CustomSettingSchema? RestSetting(CustomSchema? schema) => schema?.Properties.OrEmpty().FirstOrDefault(static setting => setting.ShownWithoutRule);

	/// <summary>What it shows while no rule counts. Null if the device decides then.</summary>
	public static JsonNode? Rest(CustomSchema? schema, ValueOutputDto output) =>
		RestSetting(schema) is { } setting ? output.Values[setting.Name] ?? First(setting) : null;

	// ---- Along an axis ---------------------------------------------------------------------------

	/// <summary>What the rules read: the inputs of their conditions, and the axes that they follow.</summary>
	public static IEnumerable<object> SourcesOf(OutputRuleDto rule)
	{
		if (rule.Along is { } along)
		{
			yield return along;
		}

		if (rule.When is InputConditionDto input)
		{
			foreach (var source in ControlsModel.Read(input.Source))
			{
				yield return source;
			}
		}
	}

	/// <summary>The rule that always counts, so nothing below it does. Null if there is none. A computed axis can be without data at any time, and then the next rule counts.</summary>
	public static int? Blocking(ProfileDocument document, ImmutableArray<OutputRuleDto> rules)
	{
		var index = rules.OrEmpty().ToList().FindIndex(rule => rule is { When: null, Along: DeviceAxisSourceDto or MouseAxisSourceDto }
			&& (rule.Zones is not { } zones || !RuleZones.HasGap(zones, new(RouteReading.InModifier(document, rule.Along, null) is DeviceAxisSourceDto { Mode: AxisMode.Unsigned } ? 0.0 : -1.0, 1.0))));
		return index < 0 ? null : index;
	}

	/// <summary>Why a rule never counts, if one above it follows an axis all the time. Null if it is something else.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="path">That of the rule, as a problem has it.</param>
	public static string? WhyNever(ProfileDocument document, string path)
	{
		foreach (var output in All(document))
		{
			var start = $"{Path(document, output.Id)}.rules[";
			if (path.StartsWith(start, StringComparison.Ordinal) && path.EndsWith(']')
			    && int.TryParse(path.AsSpan(start.Length, path.Length - start.Length - 1), CultureInfo.InvariantCulture, out var index))
			{
				return WhyNever(document, output.Rules.OrEmpty(), index);
			}
		}

		return null;
	}

	public static string? WhyNever(ProfileDocument document, ImmutableArray<OutputRuleDto> rules, int index) =>
		Blocking(document, rules) is { } above && above < index ? $"Never used: {Axis(document, rules[above].Along!)} above always counts." : null;

	/// <summary>What it shows now.</summary>
	/// <param name="now">See <see cref="RulesNow.Find"/>.</param>
	/// <param name="at">Where the axis of that rule is, see <see cref="AxisPlace.Find"/>. Null if it has none, or if nobody can tell.</param>
	/// <returns>Null if nobody can tell, or if the device decides. Without a rule nothing is sent, and then it does too.</returns>
	public static JsonNode? Shows(Workspace work, CustomSchema? schema, ValueOutputDto output, int? now, double? at) => output.Rules.OrEmpty() is not { IsEmpty: false } rules || now is null ? null
		: now is >= 0 and var index ? index < rules.Length ? ValueAt(work, schema, rules[index], at) : null
		: Rest(schema, output);

	private static JsonNode? ValueAt(Workspace work, CustomSchema? schema, OutputRuleDto rule, double? at) => rule.Along is null ? rule.Value
		: at is { } place && schema?.Shown is { } shown && RuleZones.Strip(work, rule) is var strip
			? RuleZones.ValueAt(RuleZones.Of(rule, strip), shown, strip, strip.Number is null ? strip.Lowest + place * (strip.Highest - strip.Lowest) : strip.Place(place))
		: null;

	// ---- Words -----------------------------------------------------------------------------------

	/// <summary>What a rule waits for or follows: "Left trigger", "Throttle", "Throttle while Aiming".</summary>
	public static string Condition(ProfileDocument document, OutputRuleDto rule) => (rule.Along, rule.When) switch
	{
		({ } along, null) => Axis(document, along),
		({ } along, { } when) => $"{Axis(document, along)} while {Condition(document, when)}",
		(null, { } when) => Condition(document, when),
		_ => "nothing",
	};

	public static string Axis(ProfileDocument document, AxisSourceDto along) => ExpressionText.NameOf(document, along);

	/// <summary>What a rule shows: "red full", or "red off → full" along an axis.</summary>
	public static string Value(ProfileDocument document, CustomSchema? schema, OutputRuleDto rule)
	{
		if (rule.Zones is { } zones)
		{
			return string.Join("; ", zones.Select(zone => $"{CustomNames.ZoneOf(document, rule.Along, zone.From, zone.To)}: {Value(document, schema, zone)}"));
		}

		return rule.Value is not { } value ? "nothing" : rule is { Along: not null, HighEnd: { } high } ? Value(document, schema, value, high) : Value(document, schema, value);
	}

	/// <summary>A new rule along an axis: one zone that fades. If nothing of the value can fade, there are two, because one would always show the same.</summary>
	public static OutputRuleDto NewAlong(string id, AxisSourceDto along, CustomSettingSchema shown, ZoneStrip strip)
	{
		ImmutableArray<OutputZoneDto> zones = [new() { From = strip.Lowest, To = strip.Highest, Value = First(shown), FadeTo = First(shown) }];
		if (!AxisValues.CanFollow(shown))
		{
			zones = RuleZones.WithCount([zones[0] with { FadeTo = null }], shown, 2, strip);
		}

		return RuleZones.Store(new() { Id = id, Along = along }, zones, strip);
	}

	/// <summary>The same where there is little room: without the edges of the zones.</summary>
	public static string ShortValue(ProfileDocument document, CustomSchema? schema, OutputRuleDto rule) => rule.Zones is { } zones
		? string.Join(schema?.Shown?.Value == CustomValueKinds.Parts ? "; " : ", ", zones.Select(zone => Value(document, schema, zone)))
		: Value(document, schema, rule);

	public static string Value(ProfileDocument document, CustomSchema? schema, OutputZoneDto zone) =>
		zone.FadeTo is { } to ? Value(document, schema, zone.Value, to) : Value(document, schema, zone.Value);

	private static string Value(ProfileDocument document, CustomSchema? schema, JsonNode value, JsonNode high)
	{
		if (schema?.Shown is not { Value: CustomValueKinds.Parts } shown || value is not JsonObject first || high is not JsonObject last)
		{
			return $"{Value(document, schema, value)} → {Value(document, schema, high)}";
		}

		// What is the same at both ends is said once.
		return string.Join(", ", shown.Parts.OrEmpty().Where(part => first[part.Name] is not null || last[part.Name] is not null).Select(part =>
		{
			var (low, top) = (Of(part, first), Of(part, last));
			return $"{CustomText.Label(part)} {ActionNames.Lower(low == top ? low : $"{low} → {ActionNames.Lower(top)}")}";
		}).Select(static (text, index) => index == 0 ? text : ActionNames.Lower(text)));

		string Of(CustomSettingSchema part, JsonObject value) => (value[part.Name] ?? Usual(part)) is { } known ? CustomText.One(document, part, CustomValueJson.ToElement(known)) : "?";
	}

	/// <summary>What a rule waits for, by the user's name.</summary>
	public static string Condition(ProfileDocument document, OutputConditionDto condition) => condition switch
	{
		InputConditionDto input => ExpressionText.NameOf(document, input.Source),
		LayerConditionDto mode => $"mode {new RouteText(document).Mode(mode.Layer)}",
		_ => "something this version doesn’t know",
	};

	/// <summary>What a rule shows: "Red full, green off, blue off".</summary>
	public static string Value(ProfileDocument document, CustomSchema? schema, JsonNode value) =>
		schema?.Shown is { } shown ? CustomText.One(document, shown, CustomValueJson.ToElement(value)) : value.ToJsonString();

	/// <summary>What a path in the rules is called: "Rule 2, shows". Null if it leads to something else.</summary>
	/// <param name="path">As in <see cref="ProfileChange.Path"/>.</param>
	public static string? RuleSetting(ProfileDocument document, ImmutableArray<string> path) => path switch
	{
		[Part, _, "rules"] => "Rules",
		[Part, var id, "rules", var rule, .. var rest] when Find(document, id)?.Rules.OrEmpty().ToList().FindIndex(one => ProfileIds.Comparer.Equals(one.Id, rule)) is >= 0 and var index =>
			string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Rule {index + 1}{(rest.IsEmpty ? null : rest[0] switch
			{
				"when" => Find(document, id)!.Rules!.Value[index].Along is null ? ", when" : ", only while",
				"along" when IsOfAxis(path) => $", {ActionNames.Lower((rest[1] == "base" ? "Reads" : SettingFields.Find(Find(document, id)!.Rules!.Value[index].Along?.GetType() ?? typeof(AxisSourceDto), rest[1])?.Label) ?? CustomText.Words(rest[1]))}",
				"along" => ", axis",
				"highEnd" => ", high end",
				"zones" => ", zones",
				_ => Find(document, id)!.Rules!.Value[index].Along is null ? ", shows" : ", low end",
			})}"),
		_ => null,
	};

	/// <summary>How the axis is read, such as its range, and not which one it is.</summary>
	internal static bool IsOfAxis(ImmutableArray<string> path) => path is [Part, _, "rules", _, "along", not ("kind" or "device" or "axis" or "source"), ..];

	/// <summary>What is at a path in the rules, always as a whole: a color and not its share of red. Null if the path leads to something else.</summary>
	/// <param name="path">As in <see cref="ProfileChange.Path"/>.</param>
	public static string? RuleValue(ProfileDocument document, ImmutableArray<string> path, CustomKinds? kinds)
	{
		if (path is not [Part, var id, "rules", .. var rest] || IsOfAxis(path))
		{
			return null;
		}

		if (Find(document, id) is not { } output)
		{
			return "none";
		}

		var schema = Schema(kinds, output);
		if (rest.IsEmpty)
		{
			return output.Rules.OrEmpty() is { IsEmpty: false } rules ? string.Join(", ", rules.Select(Whole)) : "none";
		}

		return output.Rules.OrEmpty().FirstOrDefault(one => ProfileIds.Comparer.Equals(one.Id, rest[0])) is not { } rule ? "none"
			: rest.Length == 1 ? Whole(rule)
			: rest[1] switch
			{
				"when" => rule.When is { } when ? $"{Condition(document, when)}{PressWays.Times(document, (when as InputConditionDto)?.Source)}" : "always",
				"along" => rule.Along is { } along ? Axis(document, along) : "none",
				"highEnd" => rule.HighEnd is { } high ? Value(document, schema, high) : "none",
				"zones" => Value(document, schema, rule),
				_ => rule.Value is { } value ? Value(document, schema, value) : "none",
			};

		string Whole(OutputRuleDto rule) => Said(document, schema, rule);
	}

	/// <summary>All of a rule: "red full while Left trigger", or "red off → full along Throttle".</summary>
	public static string Said(ProfileDocument document, CustomSchema? schema, OutputRuleDto rule) =>
		$"{Value(document, schema, rule)} {(rule.Along is null ? "while" : "along")} {Condition(document, rule)}";

	/// <summary>The color of what an output shows, for a style. Null if it has none, or if nobody has worked it out yet.</summary>
	public static string? Color(Workspace work, CustomSchema? schema, JsonNode? value) =>
		schema?.Shown is { Preview: CustomPreviews.Color } shown ? Looks.Of(work, schema, CustomPreview.OfShown, shown, value).Text : null;
}
