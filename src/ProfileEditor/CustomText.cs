using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Custom types and their settings in the words of the user.</summary>
public static class CustomText
{
	private const string ValuesPart = ".values.";

	// What a computed input has instead.
	private const string SettingsPart = ".settings.";

	/// <summary>The label from its code, or the last part of its name in words: "globals.mouseAssist" is "Mouse assist".</summary>
	public static string Name(CustomSchema schema) => schema.Label is { Length: > 0 } label ? label : Name(schema.Type);

	public static string Name(string type) => Words(type[(type.LastIndexOf('.') + 1)..]);

	public static string Name(Workspace work, string type, string? package) =>
		work.Kinds.Find(type, package) is { } kind ? Name(kind.Schema) : Name(type);

	public static string Time(CustomBuildVersion? version) =>
		version is null ? "?" : version.BuiltAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

	/// <summary>
	/// What Apply says while the newest code isn't the one in use. Null if the profile doesn't use any, or there is
	/// nothing newer.
	/// </summary>
	public static string? ApplyNote(Workspace work) =>
		work.Custom is { Status: CustomBuildStatus.Ok, Newer: { } newer } state && CustomCodeNeed.UsesCustomTypes(SharedDevices.Load(work.Document))
			? $"Uses the extensions loaded at {(state.Loaded?.LoadedAt is { } at ? at.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) : "?")}. "
			  + newer switch
			  {
				  CustomBuildStatus.Ok => "Newer code is built.",
				  CustomBuildStatus.Failed when !state.PackagesToAgree.IsDefaultOrEmpty => "Newer code needs your permission.",
				  CustomBuildStatus.Failed => "Newer code doesn’t build.",
				  _ => "Newer code is being built.",
			  }
			: null;

	public const string NeedsPermission = "This profile’s extensions need your permission.";

	/// <summary>What the user allows with it.</summary>
	public const string WhatPackagesCan = "A package can do everything you can do on this PC, and its code already runs while it is built.";

	/// <summary>Why the code has to be loaded again.</summary>
	public static string StaleTitle(CustomBuildState state) =>
		$"Your code was built at {Time(state.Built)}. The editor still uses the code from {Time(state.Loaded)}.";

	/// <summary>What the user calls one of <see cref="CustomCategories"/>.</summary>
	public static string Kind(CustomSchema schema) => schema.Category switch
	{
		CustomCategories.Modifier => "modifier",
		CustomCategories.Source => "computed input",
		CustomCategories.Output or CustomCategories.ValueOutput => "output",
		CustomCategories.Connection => "connection",
		CustomCategories.Importer => "import of files",
		CustomCategories.Companion => "switch in the profile",
		CustomCategories.SharedSettings => "default",
		_ => "macro action",
	};

	/// <summary>The title of a list of them, such as "Macro actions".</summary>
	public static string Kinds(string kind, int count) => kind == "import of files" ? "Reads files of"
		: count != 1 && kind == "switch in the profile" ? "Switches in the profile"
		: $"{char.ToUpperInvariant(kind[0])}{kind[1..]}{(count == 1 ? null : "s")}";

	/// <summary>Where its code is.</summary>
	public static string Origin(CustomSchema schema) => schema.Package ?? "your own code";

	/// <summary>What a place shows whose type isn't there.</summary>
	public static string Needs(Workspace work, string type, string? package) =>
		work.Custom?.Status == CustomBuildStatus.Building ? "building your code…"
		: package is null ? $"needs {type}"
		: $"needs {type} from {package}";

	/// <summary>What is said in place of something that runs with the profile and whose package isn’t here, or may not run yet.</summary>
	public static string NeedsExtension(Workspace work, string extension) =>
		(work.Custom?.PackagesToAgree).OrEmpty().Any(package => package.Is(extension))
			? $"Needs the extension {extension}, which isn’t allowed on this PC yet. Its settings are kept."
			: $"Needs the extension {extension}, which isn’t on this PC. Its settings are kept.";

	public static string Label(CustomSettingSchema setting)
	{
		var name = setting.Label is { Length: > 0 } label ? label : Words(WithoutUnit(setting));
		return Unit(setting) is { } unit ? $"{name}, {unit}" : name;
	}

	private static string WithoutUnit(CustomSettingSchema setting) =>
		setting.Value == CustomValueKinds.Duration && setting.Name.EndsWith("Ms", StringComparison.Ordinal) ? setting.Name[..^2] : setting.Name;

	private static string? Unit(CustomSettingSchema setting) => setting.Value switch
	{
		CustomValueKinds.Duration => "ms",
		CustomValueKinds.PerSecond => "per second",
		CustomValueKinds.MouseCounts => "counts",
		_ => null,
	};

	/// <summary>"mouseDelta" is "Mouse delta", and "shift3" is "Shift 3".</summary>
	public static string Words(string name)
	{
		var text = new StringBuilder(name.Length + 4);
		foreach (var letter in name)
		{
			if (text.Length == 0)
			{
				text.Append(char.ToUpperInvariant(letter));
			}
			else if (letter is '-' or '_')
			{
				text.Append(' ');
			}
			else if (char.IsUpper(letter) && !char.IsUpper(text[^1]))
			{
				text.Append(' ').Append(char.ToLowerInvariant(letter));
			}
			else if (char.IsAsciiDigit(letter) && text.Length > 2 && char.IsLower(text[^1]) && char.IsLower(text[^2]))
			{
				text.Append(' ').Append(letter);
			}
			else
			{
				text.Append(letter);
			}
		}

		return text.ToString();
	}

	/// <summary>One line with the settings that are stored.</summary>
	public static string Summary(Workspace work, CustomSchema schema, JsonObject values)
	{
		var stored = CustomValueJson.ToElement(values);
		var parts = schema.Properties.OrEmpty()
			.Where(setting => stored.TryGetProperty(setting.Name, out _))
			.Select(setting => $"{Words(setting.Label ?? WithoutUnit(setting))}: {Text(work.Document, setting, stored.GetProperty(setting.Name))}")
			.ToList();
		return parts.Count == 0 ? "Usual settings" : string.Join(", ", parts);
	}

	/// <summary>A value, or all entries of a list.</summary>
	public static string Text(ProfileDocument document, CustomSettingSchema setting, JsonElement value) => value.ValueKind == JsonValueKind.Array && setting.List
		? value.GetArrayLength() == 0 ? "none" : string.Join(" + ", value.EnumerateArray().Select(item => One(document, setting, item)))
		: One(document, setting, value);

	/// <summary>One value, by the user's names.</summary>
	public static string One(Workspace work, CustomSettingSchema setting, JsonElement value) => One(work.Document, setting, value);

	/// <param name="document">For the names in it.</param>
	public static string One(ProfileDocument document, CustomSettingSchema setting, JsonElement value)
	{
		if (value.ValueKind == JsonValueKind.Null)
		{
			return "none";
		}

		var text = new RouteText(document);
		var plain = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
		return setting.Value switch
		{
			CustomValueKinds.Boolean => value.ValueKind == JsonValueKind.True ? "on" : "off",
			CustomValueKinds.Duration => $"{plain} ms",
			CustomValueKinds.Enum or CustomValueKinds.MouseButton => Words(plain),
			CustomValueKinds.InputDevice => document.Devices?.GetValueOrDefault(plain)?.Name ?? plain,
			CustomValueKinds.OutputDevice => document.Outputs?.GetValueOrDefault(plain)?.Name ?? plain,
			CustomValueKinds.Layer => text.Mode(plain),
			CustomValueKinds.AxisSource => Read(value, ProfileJsonContext.Default.AxisSourceDto) is { } axis ? text.Source(axis).Name : "?",
			CustomValueKinds.ButtonSource => Read(value, ProfileJsonContext.Default.ButtonSourceDto) is { } button ? text.Source(button).Name : "?",
			CustomValueKinds.ButtonTarget => Read(value, ProfileJsonContext.Default.ButtonTargetDto) is { } target ? text.Target(target).Name : "?",
			CustomValueKinds.Modifier => Read(value, ProfileJsonContext.Default.ModifierDto) is { } modifier ? RouteModifier.Shape(document, modifier) : "?",
			CustomValueKinds.MacroAction => Read(value, ProfileJsonContext.Default.MacroActionDto) is { } action ? Step(text, action) : "?",
			CustomValueKinds.Parts => Parts(document, setting, value),
			_ => plain,
		};
	}

	/// <summary>"Red full, green low". A type that says its values itself is taken at its word.</summary>
	private static string Parts(ProfileDocument document, CustomSettingSchema setting, JsonElement value)
	{
		if (value.ValueKind != JsonValueKind.Object)
		{
			return "?";
		}

		if (setting.Preview == CustomPreviews.Text && setting.Find(JsonNode.Parse(value.GetRawText())) is { Length: > 0 } text)
		{
			return text;
		}

		// Of a color, only what it has: "Red full, green medium" and not that it has no blue.
		var set = setting.Parts.OrEmpty().Where(part => value.TryGetProperty(part.Name, out _)).ToList();
		var said = setting.Preview == CustomPreviews.Color ? set.Where(part => part.DefaultJson is not { } usual || !JsonNode.DeepEquals(JsonNode.Parse(usual), JsonNode.Parse(value.GetProperty(part.Name).GetRawText()))).ToList() : set;
		return Settings(document, said.Count > 0 ? said : set, value);
	}

	/// <summary>Some settings that all have a value: "Red full, green low".</summary>
	internal static string Settings(ProfileDocument document, IReadOnlyList<CustomSettingSchema> settings, JsonObject values) => Settings(document, settings, CustomValueJson.ToElement(values));

	private static string Settings(ProfileDocument document, IReadOnlyList<CustomSettingSchema> settings, JsonElement value)
	{
		var parts = settings.Select((part, index) => $"{(index == 0 ? Label(part) : Lower(Label(part)))} {(part.Value == CustomValueKinds.Enum ? Lower(One(document, part, value.GetProperty(part.Name))) : One(document, part, value.GetProperty(part.Name)))}");
		return string.Join(", ", parts) is { Length: > 0 } all ? all : "nothing set";
	}

	private static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];

	private static string Step(RouteText text, MacroActionDto action)
	{
		var (word, what) = text.Step(action);
		return $"{word} {what}".Trim();
	}

	/// <summary>Null if it isn't one. The problems then say what is wrong with it.</summary>
	public static T? Read<T>(JsonElement? value, JsonTypeInfo<T> type) where T : class
	{
		if (value is not { ValueKind: JsonValueKind.Object } json)
		{
			return null;
		}

		try
		{
			return CustomValueJson.Read(json, type);
		}
		catch (Exception exception) when (exception is JsonException or ProfileException)
		{
			return null;
		}
	}

	/// <summary>The kinds that the setting takes. A setting without a list takes all.</summary>
	public static bool Accepts<T>(CustomSettingSchema setting, T value, JsonTypeInfo<T> type) where T : class =>
		setting.Accepts.IsDefaultOrEmpty
		|| JsonSerializer.SerializeToElement(value, type).TryGetProperty(ProfileJson.Discriminator, out var kind) && setting.Accepts.Contains(kind.GetString()!);

	public static string Number(double value) => value.ToString("0.########", CultureInfo.InvariantCulture);

	/// <summary>The id of the field for a path such as <c>routes[0].modifier.values.strength</c>.</summary>
	public static string FieldId(string path)
	{
		var id = new StringBuilder("custom-", path.Length + 8);
		foreach (var letter in path)
		{
			id.Append(char.IsAsciiLetterOrDigit(letter) ? letter : '-');
		}

		return id.ToString();
	}

	/// <summary>The field where a problem is fixed. Null if it isn't about a setting of a custom type.</summary>
	public static string? FieldOf(ProfileProblem problem)
	{
		var part = ValuesPart;
		var values = problem.Path.LastIndexOf(part, StringComparison.Ordinal);
		if (values < 0 && (ComputedInputs.IdOf(problem) is not null || problem.Path.StartsWith(CompanionEdits.Part + "[", StringComparison.Ordinal)))
		{
			part = SettingsPart;
			values = problem.Path.IndexOf(part, StringComparison.Ordinal);
		}

		if (values < 0)
		{
			return null;
		}

		// The entry of a list has its own field, and so has some of what is in a value.
		var end = problem.Path.IndexOf('.', values + part.Length);
		return end < 0 ? FieldId(problem.Path) : FieldId(problem.Path[..end]) + PartOf(problem.Path[(end + 1)..].Split('.', '[')[0]);
	}

	/// <summary>What the id of a field ends with that is in the field of a setting, such as how far it scrolls. Null if there is none.</summary>
	/// <param name="inner">The setting in the value, as the profile has it.</param>
	public static string? PartOf(string? inner) => inner switch
	{
		"countsPerUnit" => "-counts",
		"recenter" => "-center",
		"invert" => "-invert",
		"amount" or "unit" => "-notches",
		_ => null,
	};

	/// <summary>
	/// Whether a problem is about this value, and not about a setting of a custom type inside it, which shows
	/// its own. A type that isn't there is said in place of its form.
	/// </summary>
	public static bool IsAbout(ProfileProblem problem, string path) =>
		!ProfileValidator.IsUnknownType(problem)
		&& problem.Path.StartsWith(path, StringComparison.Ordinal)
		&& (problem.Path.Length == path.Length || problem.Path[path.Length] is '.' or '[')
		&& problem.Path.IndexOf(ValuesPart, path.Length, StringComparison.Ordinal) < 0;
}
