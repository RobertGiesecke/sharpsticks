using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where settings that are set once are in the file, and what the page calls them.</summary>
internal static class SharedSettingPlace
{
	/// <summary>What a path is about. Null if it isn't about such settings.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="path">As in <see cref="ProfileProblem.Path"/>.</param>
	private static (DefaultsAt At, SharedSettingsDto Stored, string? Setting)? Find(ProfileDocument document, string path)
	{
		var parts = ProblemPlace.Split(path);
		return parts switch
		{
			[{ Name: "defaults", Index: { } index }, .. var rest] when index < document.Defaults.OrEmpty().Length => (DefaultsAt.Profile, document.Defaults!.Value[index], SettingOf(rest)),
			[{ Name: "layers", Index: { } layer }, { Name: "defaults", Index: { } index }, .. var rest] when layer < document.Layers.OrEmpty().Length && document.Layers!.Value[layer] is { } mode && index < mode.Defaults.OrEmpty().Length =>
				(DefaultsAt.Mode(mode.Id), mode.Defaults!.Value[index], SettingOf(rest)),
			[{ Name: "namedSettings" }, { Name: var id }, .. var rest] when document.NamedSettings?.GetValueOrDefault(id) is { } named => (DefaultsAt.Named(id), named, SettingOf(rest)),
			_ => null,
		};

		static string? SettingOf(List<ProblemPlace.Part> rest) => rest is [{ Name: "values" }, { Name: var setting }, ..] ? setting : null;
	}

	/// <summary>The id of the field where a problem is fixed, or of the line that has it. Null if it is about something else.</summary>
	public static string? FieldOf(ProfileDocument document, CustomKinds? kinds, ProfileProblem problem)
	{
		if (Find(document, problem.Path) is not { } found)
		{
			return null;
		}

		// What no extension here knows has no fields.
		return (kinds?.Find(found.Stored) ?? BuiltInSharedSettings.Find(found.Stored.Type, found.Stored.Package))?.Schema is not { } type ? null
			: found.Setting is { } setting && type.Find(setting) is not null ? CustomText.FieldId(found.At.PathOf(type, setting)) : found.At.ElementId(type);
	}

	public static string? FieldOf(Workspace work, ProfileProblem problem) => FieldOf(work.Document, work.Kinds, problem);

	/// <summary>"Defaults, taps, longest tap". Null if the path is about something else.</summary>
	public static string? Words(Workspace work, string path)
	{
		if (Find(work.Document, path) is not var (at, stored, setting))
		{
			return null;
		}

		var type = SharedSettingLevels.TypeOf(work, stored);
		var start = at.Level switch
		{
			SettingLevel.Named => $"Settings {SharedSettingLevels.NameOf(work.Document, at.Id!)}",
			SettingLevel.Mode => $"{ModeTree.Name(work.Layers, at.Id!)}, default, {SharedSettingLevels.Lower(NameOf(type, stored))}",
			_ => $"Defaults, {SharedSettingLevels.Lower(NameOf(type, stored))}",
		};
		return setting is null ? start : $"{start}, {SharedSettingLevels.Lower(LabelOf(type, setting))}";
	}

	private static string NameOf(CustomSchema? type, SharedSettingsDto stored) => type is null ? CustomText.Name(stored.Type) : CustomText.Name(type);

	private static string LabelOf(CustomSchema? type, string setting) => type?.Find(setting) is { } known ? SharedSettingLevels.Label(known) : CustomText.Words(setting.EndsWith("Ms", StringComparison.Ordinal) ? setting[..^2] : setting);

	// ---- In the comparison of two states ---------------------------------------------------------

	/// <summary>Whether a change is one of the defaults of the profile or of a mode, which are a list in the file.</summary>
	public static bool IsDefaults(ImmutableArray<string> path) => path is ["defaults"] or ["layers", _, "defaults"];

	/// <summary>Each value that is another: "Taps, longest tap: 300 ms → 250 ms".</summary>
	public static IEnumerable<ChangedSetting> Compare(ProfileDocument before, ProfileDocument after, ProfileChange change, CustomKinds kinds)
	{
		var (old, now) = (Read(change.Before), Read(change.After));
		foreach (var (type, package) in old.Concat(now).Select(static one => (one.Type, one.Package)).Distinct())
		{
			var (was, has) = (old.FirstOrDefault(one => one.IsFor(type, package)), now.FirstOrDefault(one => one.IsFor(type, package)));
			var schema = SchemaOf(kinds, type, package);
			var name = schema is null ? CustomText.Name(type) : CustomText.Name(schema);
			if (was?.Named != has?.Named)
			{
				yield return new($"{name}, named settings", was?.Named is { } first ? SharedSettingLevels.NameOf(before, first) : "none", has?.Named is { } second ? SharedSettingLevels.NameOf(after, second) : "none");
			}

			foreach (var (label, one, other) in Values(before, after, schema, was?.Values, has?.Values))
			{
				yield return new($"{name}, {SharedSettingLevels.Lower(label)}", one, other);
			}
		}
	}

	/// <summary>Each value that is another in named settings: "Longest tap: 300 ms → 250 ms".</summary>
	public static IEnumerable<ChangedSetting> CompareNamed(ProfileDocument before, ProfileDocument after, string id, CustomKinds kinds)
	{
		var (was, has) = (before.NamedSettings?.GetValueOrDefault(id), after.NamedSettings?.GetValueOrDefault(id));
		var schema = (has ?? was) is { } one ? SchemaOf(kinds, one.Type, one.Package) : null;
		return Values(before, after, schema, was?.Values, has?.Values).Select(static value => new ChangedSetting(value.Label, value.Before, value.After));
	}

	private static IEnumerable<(string Label, string Before, string After)> Values(ProfileDocument before, ProfileDocument after, CustomSchema? schema, JsonObject? was, JsonObject? has)
	{
		foreach (var setting in (was ?? []).Select(static value => value.Key).Union((has ?? []).Select(static value => value.Key)))
		{
			var (one, other) = (Text(before, schema, setting, was?[setting]), Text(after, schema, setting, has?[setting]));
			if (one != other)
			{
				yield return (LabelOf(schema, setting), one, other);
			}
		}
	}

	/// <summary>All of the defaults in one line, for where there is no table.</summary>
	public static string Text(ProfileDocument document, string? json, CustomKinds? kinds) => string.Join("; ", Read(json).Select(one =>
	{
		var schema = SchemaOf(kinds, one.Type, one.Package);
		string[] values = [..one.Named is { } named ? [SharedSettingLevels.NameOf(document, named)] : Array.Empty<string>(), ..(one.Values ?? []).Select(value => $"{SharedSettingLevels.Lower(LabelOf(schema, value.Key))} {Text(document, schema, value.Key, value.Value)}")];
		return $"{(schema is null ? CustomText.Name(one.Type) : CustomText.Name(schema))}: {string.Join(", ", values)}";
	})) is { Length: > 0 } text ? text : "none";

	/// <summary>The setting of named settings that a path leads to, and its value in words. Null if it is about something else.</summary>
	public static (string Label, CustomSettingSchema? Setting)? NamedSetting(ProfileDocument document, ImmutableArray<string> path, CustomKinds? kinds) =>
		path is ["namedSettings", var id, "values", var setting] && document.NamedSettings?.GetValueOrDefault(id) is { } named && SchemaOf(kinds, named.Type, named.Package) is var schema
			? (LabelOf(schema, setting), schema?.Find(setting)) : null;

	public static string Text(ProfileDocument document, CustomSettingSchema? setting, string? json) =>
		json is null ? NotSet : setting is null ? JsonNode.Parse(json)?.ToString() ?? NotSet : SharedSettingLevels.Text(document, setting, JsonNode.Parse(json));

	private const string NotSet = "not set";

	private static string Text(ProfileDocument document, CustomSchema? schema, string setting, JsonNode? value) =>
		value is null ? NotSet : schema?.Find(setting) is { } known ? SharedSettingLevels.Text(document, known, value) : value.ToString();

	private static CustomSchema? SchemaOf(CustomKinds? kinds, string type, string? package) => kinds?.Find(type, package)?.Schema ?? BuiltInSharedSettings.Find(type, package)?.Schema;

	private static ImmutableArray<DefaultSettingsDto> Read(string? json) => json is null || JsonNode.Parse(json) is not JsonArray all ? []
		: [..all.OfType<JsonObject>().Select(static one => new DefaultSettingsDto
		{
			Type = one["type"]?.GetValue<string>() ?? string.Empty, Package = one["package"]?.GetValue<string>(), Named = one["named"]?.GetValue<string>(), Values = one["values"]?.DeepClone() as JsonObject,
		})];
}
