using System.Collections.Immutable;
using System.Text.Json.Nodes;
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
			return (rules.Insert(to, rules[from] with { Id = copyId, Value = rules[from].Value.DeepClone() }), to);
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

	/// <summary>What it shows now.</summary>
	/// <param name="now">See <see cref="RulesNow.Find"/>.</param>
	/// <returns>Null if nobody can tell, or if the device decides. Without a rule nothing is sent, and then it does too.</returns>
	public static JsonNode? Shows(CustomSchema? schema, ValueOutputDto output, int? now) => output.Rules.OrEmpty() is not { IsEmpty: false } rules || now is null ? null
		: now is >= 0 and var index ? index < rules.Length ? rules[index].Value : null
		: Rest(schema, output);

	// ---- Words -----------------------------------------------------------------------------------

	/// <summary>What a rule waits for, by the user's name.</summary>
	public static string Condition(ProfileDocument document, OutputConditionDto condition) => condition switch
	{
		InputConditionDto input => new RouteText(document).Source(input.Source).Full,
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
			string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Rule {index + 1}{(rest.IsEmpty ? null : rest[0] == "when" ? ", when" : ", shows")}"),
		_ => null,
	};

	/// <summary>What is at a path in the rules, always as a whole: a color and not its share of red. Null if the path leads to something else.</summary>
	/// <param name="path">As in <see cref="ProfileChange.Path"/>.</param>
	public static string? RuleValue(ProfileDocument document, ImmutableArray<string> path, CustomKinds? kinds)
	{
		if (path is not [Part, var id, "rules", .. var rest])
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
			: rest[1] == "when" ? Condition(document, rule.When)
			: Value(document, schema, rule.Value);

		string Whole(OutputRuleDto rule) => $"{Value(document, schema, rule.Value)} while {Condition(document, rule.When)}";
	}

	/// <summary>The color of what an output shows, for a style. Null if it has none, or if nobody has worked it out yet.</summary>
	public static string? Color(Workspace work, CustomSchema? schema, JsonNode? value) =>
		schema?.Shown is { Preview: CustomPreviews.Color } shown ? Looks.Of(work, schema, CustomPreview.OfShown, shown, value).Text : null;
}
