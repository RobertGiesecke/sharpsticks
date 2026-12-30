using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SharpSticks.Profiles;

public enum UnreadableKind
{
	/// <summary>It is no profile, or something in it is wrong.</summary>
	Damaged,

	/// <summary>It says itself that a newer SharpSticks wrote it: by its format, or with a kind of something that is unknown here.</summary>
	Newer,

	/// <summary>Another program has it open, or the user has no access to it.</summary>
	NoAccess,
}

/// <summary>A file in the profile folder that can't be opened. It is listed all the same, so that it doesn't seem lost. Nobody writes to it.</summary>
public sealed partial record UnreadableProfile
{
	private const string JsonCode = "format.json";

	/// <summary>The file name only. No other one has it.</summary>
	public required string File { get; init; }

	/// <summary>The whole path, for the user to find it. It goes only to the editor's page, and into no log.</summary>
	public required string Path { get; init; }

	/// <summary>What the file says, if that can still be read. Otherwise the name of the file, without its extension.</summary>
	public required string Name { get; init; }

	public required UnreadableKind Kind { get; init; }

	/// <summary>What the file says, or what it was when it could still be read. Null if that isn't known, or if another file has it too.</summary>
	public string? ProfileId { get; init; }

	/// <summary>What is wrong with it and on which line, as a sentence. Null where the kind says all.</summary>
	public string? Reason { get; init; }

	/// <summary>What the reader of the file says about that, for whoever wants to know more. Null if that is no more.</summary>
	public string? Detail { get; init; }

	/// <summary>For the page: which version can take its place, see <see cref="IProfileStore.VersionFor"/>. Null if none can.</summary>
	public StoredVersion? Version { get; init; }

	/// <summary>For the page: the folder where the file is kept then, seen from the profile folder.</summary>
	public string? AsideFolder { get; init; }

	/// <summary>Names it among all profiles, in an address too.</summary>
	public string Id => ProfileId ?? File;

	/// <summary>Finds out why a file can't be read.</summary>
	/// <param name="path">Where it is.</param>
	/// <param name="json">Its text.</param>
	/// <param name="problem">What <see cref="ProfileJson.Parse"/> says about it.</param>
	public static UnreadableProfile Of(string path, string json, ProfileProblem problem)
	{
		var (id, name) = Head(json);
		var found = new UnreadableProfile
		{
			File = System.IO.Path.GetFileName(path),
			Path = path,
			Name = string.IsNullOrWhiteSpace(name) ? NameOf(path) : name,
			Kind = UnreadableKind.Damaged,
			ProfileId = string.IsNullOrEmpty(id) ? null : id,
		};
		if (string.IsNullOrWhiteSpace(json))
		{
			return found with { Reason = "The file is empty." };
		}

		try
		{
			using (JsonDocument.Parse(json))
			{
			}
		}
		catch (JsonException exception)
		{
			// It counts from 0. What it stumbles over is often right, and the comma before it is missing.
			return found with { Reason = $"There is a mistake in line {(exception.LineNumber ?? 0) + 1} or just before it.", Detail = Said(exception.Message) };
		}

		return problem switch
		{
			{ Code: "format.version", Path.Length: > 0 } => found with { Kind = UnreadableKind.Newer, Reason = problem.Message },
			{ Code: JsonCode, Path.Length: > 0 } when IsOnlyNewer(json, problem) => found with { Kind = UnreadableKind.Newer, Reason = NotUnderstood(problem.Path) },
			_ => ReasonOf(json, problem) is var reason && Said(problem.Message) is var said && reason != said
				? found with { Reason = reason, Detail = said }
				: found with { Reason = reason },
		};
	}

	/// <summary>Without the place, which the reader puts at the end of its sentence.</summary>
	private static string Said(string message) => PositionPart().Replace(message, string.Empty);

	/// <param name="path">Where it is.</param>
	/// <param name="id">As it was known before. Null if it wasn't.</param>
	/// <param name="name">As above.</param>
	public static UnreadableProfile WithoutAccess(string path, string? id = null, string? name = null) => new()
	{
		File = System.IO.Path.GetFileName(path), Path = path, Name = name ?? NameOf(path), Kind = UnreadableKind.NoAccess, ProfileId = id,
	};

	private static string NameOf(string path) => System.IO.Path.GetFileNameWithoutExtension(path);

	private static string NotUnderstood(string path) => $"There is something at {path} that this version doesn’t understand.";

	private static string ReasonOf(string json, ProfileProblem problem)
	{
		var isNull = problem.Code == "format.null";
		if (problem.Code != JsonCode && !isNull)
		{
			return problem.Message;
		}

		// The one with pictures can be imported, which its message says.
		if (problem.Path == ProfileExport.PicturesKey)
		{
			return Said(problem.Message);
		}

		var line = LineOf(json, problem.Path);
		var before = line is null ? null : $"Line {line}: ";
		if (MissingPart().Match(problem.Message) is { Success: true } missing)
		{
			return $"{before}“{missing.Groups[1].Value}” is missing{(problem.Path.Length == 0 ? null : $" at {problem.Path}")}.";
		}

		if (problem.Path.Length == 0)
		{
			return Said(problem.Message);
		}

		// An unknown setting or kind has a value that may be right. Otherwise it is the value of the last name in the path.
		return line is not null && !UnknownPart().IsMatch(problem.Message) && Steps(problem.Path)[^1].Name is { } name ? $"The value of “{name}” in line {line} can’t be used."
			: before + (isNull ? $"There is null instead of a value at {problem.Path}." : NotUnderstood(problem.Path));
	}

	/// <summary>
	/// Whether nothing is wrong with the file but kinds of routes, sources and such that are unknown here. Those are taken out,
	/// one after the other, until the rest can be read or something else is wrong with it.
	/// </summary>
	private static bool IsOnlyNewer(string json, ProfileProblem problem)
	{
		JsonNode? root;
		try
		{
			root = JsonNode.Parse(json, documentOptions: new() { AllowDuplicateProperties = false });
		}
		catch (JsonException)
		{
			return false;
		}

		// Each round reads all of the rest again. So many of them say it clearly enough.
		for (var rounds = 0; rounds < 20; rounds++)
		{
			if (!IsUnknownKind(root, problem))
			{
				return false;
			}

			if (!TakeOut(root, problem.Path))
			{
				return true;
			}

			try
			{
				ProfileJson.Parse(root!.ToJsonString());
				return true;
			}
			catch (ProfileException exception)
			{
				problem = exception.Problems[0];
			}
		}

		return true;
	}

	private static bool IsUnknownKind(JsonNode? root, ProfileProblem problem) =>
		problem.Code == JsonCode && Find(root, Steps(problem.Path)) switch
		{
			JsonObject item => item[ProfileJson.Discriminator]?.GetValueKind() == JsonValueKind.String && problem.Message.Contains("type discriminator", StringComparison.Ordinal),
			JsonValue => IsKind(problem.Path) && problem.Message.Contains("could not be converted", StringComparison.Ordinal),
			_ => false,
		};

	private static bool IsKind(string path) => path.EndsWith("." + ProfileJson.Discriminator, StringComparison.Ordinal);

	/// <summary>
	/// Removes the entry of the innermost list that the path goes through, because a route without its source would be damaged
	/// too. Without a list, the thing itself.
	/// </summary>
	private static bool TakeOut(JsonNode? root, string path)
	{
		var steps = Steps(path);
		var last = steps.FindLastIndex(static step => step.Index is not null);
		if (last < 0)
		{
			last = steps.Count - (IsKind(path) ? 2 : 1);
		}

		switch (last < 0 ? null : Find(root, steps[..last]))
		{
			case JsonArray list when steps[last].Index is { } index && index < list.Count:
				list.RemoveAt(index);
				return true;
			case JsonObject item when steps[last].Name is { } name:
				return item.Remove(name);
			default:
				return false;
		}
	}

	private static JsonNode? Find(JsonNode? node, List<(string? Name, int? Index)> steps)
	{
		foreach (var (name, index) in steps)
		{
			node = node switch
			{
				JsonObject item when name is not null => item[name],
				JsonArray list when index < list.Count => list[index.Value],
				_ => null,
			};
		}

		return node;
	}

	/// <summary>The parts of a path such as <c>routes[3].source</c>. The reader puts names with other letters into brackets.</summary>
	private static List<(string? Name, int? Index)> Steps(string path) =>
	[
		..StepPart().Matches(path).Select(static match =>
			match.Groups["index"] is { Success: true } index ? ((string?)null, (int?)int.Parse(index.Value, CultureInfo.InvariantCulture))
			: match.Groups["quoted"] is { Success: true } quoted ? (quoted.Value, null)
			: (match.Value.TrimStart('.'), null)),
	];

	/// <summary>The line on which something begins. Null if there is no such thing.</summary>
	private static int? LineOf(string json, string path)
	{
		if (path.Length == 0)
		{
			return null;
		}

		var bytes = Encoding.UTF8.GetBytes(json);
		var reader = new Utf8JsonReader(bytes);
		reader.Read();
		foreach (var (name, index) in Steps(path))
		{
			if (!(name is null ? ToEntry(ref reader, index!.Value) : ToProperty(ref reader, name)))
			{
				return null;
			}
		}

		return bytes.AsSpan(0, (int)reader.TokenStartIndex).Count((byte)'\n') + 1;
	}

	private static bool ToEntry(ref Utf8JsonReader reader, int index)
	{
		if (reader.TokenType != JsonTokenType.StartArray)
		{
			return false;
		}

		while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
		{
			if (index-- == 0)
			{
				return true;
			}

			reader.Skip();
		}

		return false;
	}

	private static bool ToProperty(ref Utf8JsonReader reader, string name)
	{
		if (reader.TokenType != JsonTokenType.StartObject)
		{
			return false;
		}

		while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
		{
			var isIt = reader.ValueTextEquals(name);
			reader.Read();
			if (isIt)
			{
				return true;
			}

			reader.Skip();
		}

		return false;
	}

	/// <summary>The id and the name. They are at the start, so they are known too if the file is broken further down.</summary>
	private static (string? Id, string? Name) Head(string json)
	{
		string? id = null, name = null;
		try
		{
			var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
			if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
			{
				return default;
			}

			while ((id is null || name is null) && reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
			{
				var (isId, isName) = (reader.ValueTextEquals("id"u8), reader.ValueTextEquals("name"u8));
				reader.Read();
				if (reader.TokenType == JsonTokenType.String && (isId || isName))
				{
					var text = reader.GetString();
					(id, name) = isId ? (text, name) : (id, text);
				}

				reader.Skip();
			}
		}
		catch (Exception exception) when (exception is JsonException or InvalidOperationException)
		{
			// What came before that is known.
		}

		return (id, name);
	}

	[GeneratedRegex(@"\s*(Path: \S+ \| )?LineNumber: \d+ \| BytePositionInLine: \d+\.")]
	private static partial Regex PositionPart();

	[GeneratedRegex("could not be mapped to|type discriminator")]
	private static partial Regex UnknownPart();

	[GeneratedRegex("missing required properties including: '([^']+)'")]
	private static partial Regex MissingPart();

	[GeneratedRegex(@"\[(?<index>\d+)\]|\['(?<quoted>[^']*)'\]|\.?[^.\[\]]+")]
	private static partial Regex StepPart();
}
