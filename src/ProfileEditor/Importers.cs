using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>An extension on this PC that reads the files of another program.</summary>
public sealed record ListedImporter
{
	public required string Package { get; init; }
	public required string Version { get; init; }
	public required string Type { get; init; }

	/// <summary>The other program.</summary>
	public required string Name { get; init; }

	public string? By { get; init; }

	/// <summary>It is code of the user.</summary>
	public bool IsOwn { get; init; }

	/// <summary>The user has agreed that it runs.</summary>
	public bool IsAllowed { get; init; }

	public ImmutableArray<ImportedFileKind> Files { get; init; } = [];

	/// <summary>The files that are where the other program has them, the newest first.</summary>
	public ImmutableArray<FoundImport> Found { get; init; } = [];

	public IEnumerable<string> Extensions => Files.SelectMany(static kind => kind.Extensions).Distinct(StringComparer.OrdinalIgnoreCase);

	public bool Takes(string file) => Files.Any(kind => kind.Takes(file));

	public static ImmutableArray<ListedImporter> ReadAll(JsonElement reply) =>
	[
		..reply.GetProperty("importers").EnumerateArray().Select(static json => new ListedImporter
		{
			Package = json.GetProperty("package").GetString()!,
			Version = json.GetProperty("version").GetString()!,
			Type = json.GetProperty("type").GetString()!,
			Name = json.GetProperty("name").GetString()!,
			By = json.GetProperty("by").GetString(),
			IsOwn = json.GetProperty("own").GetBoolean(),
			IsAllowed = json.GetProperty("allowed").GetBoolean(),
			Files = ImportedFileKind.ReadAll(json),
			Found = [..json.GetProperty("found").EnumerateArray().Select(static file => new FoundImport { Path = file.GetProperty("path").GetString()!, At = file.GetProperty("at").GetDateTimeOffset() })],
		}),
	];
}

/// <summary>One on nuget.org that isn't here, or is here in an older version.</summary>
public sealed record OfferedImporter
{
	public required string Package { get; init; }
	public required string Version { get; init; }
	public string? By { get; init; }
	public string? About { get; init; }

	/// <summary>The version that is here.</summary>
	public string? Here { get; init; }

	public static ImmutableArray<OfferedImporter> ReadAll(JsonElement reply) =>
	[
		..reply.GetProperty("found").EnumerateArray().Select(static json => new OfferedImporter
		{
			Package = json.GetProperty("package").GetString()!,
			Version = json.GetProperty("version").GetString()!,
			By = json.GetProperty("by").GetString(),
			About = json.GetProperty("about").GetString(),
			Here = json.GetProperty("here").GetString(),
		}),
	];
}
