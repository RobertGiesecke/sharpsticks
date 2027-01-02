using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace SharpSticks.Profiles;

/// <summary>A connection that was set up on this PC, as it is stored.</summary>
public sealed record StoredConnection
{
	/// <summary>Stays the same when it gets another name.</summary>
	public required string Id { get; init; }

	/// <summary>The <see cref="CustomSchema.Type"/> of the connection.</summary>
	public required string Type { get; init; }

	/// <inheritdoc cref="CustomSchema.Package"/>
	public string? Package { get; init; }

	/// <summary>What profiles call it. Null for the only one of its type, which has no name yet.</summary>
	public string? Name { get; init; }

	/// <summary>Profiles and versions that were made before it was renamed still find it.</summary>
	public ImmutableArray<string> FormerNames { get; init; } = [];

	/// <summary>The only profile that uses it. That profile then uses no other one of this type.</summary>
	public string? Profile { get; init; }

	/// <summary>Without the secrets.</summary>
	public JsonObject? Settings { get; init; }

	/// <summary>See <see cref="SecretProtection"/>.</summary>
	public ImmutableSortedDictionary<string, string>? Secrets { get; init; }

	internal bool Is(string type, string? package) => Type == type && ProfileIds.Comparer.Equals(Package ?? string.Empty, package ?? string.Empty);
}

/// <summary>A connection as a profile asks for it.</summary>
/// <param name="Type">Its <see cref="CustomSchema.Type"/>.</param>
/// <param name="Package">The package of the type.</param>
/// <param name="Name">Null for the default.</param>
internal readonly record struct UsedConnection(string Type, string? Package, string? Name);

/// <summary>What live values call a connection.</summary>
public static class ConnectionKeys
{
	public static string Of(StoredConnection connection) => connection.Id;

	/// <summary>The default of a type as long as nobody has set anything.</summary>
	public static string OfDefault(string type, string? package) => $"{type}\n{package}";
}

/// <summary>All connections of this PC.</summary>
public sealed record StoredConnections
{
	public const int CurrentVersion = 1;

	public int FormatVersion { get; init; } = CurrentVersion;

	/// <summary>Of each type, the first one that isn't only for one profile is the default.</summary>
	public ImmutableArray<StoredConnection> Connections { get; init; } = [];

	public static StoredConnections Empty { get; } = new();

	/// <summary>The one that a profile uses.</summary>
	/// <param name="type">The type of the connection.</param>
	/// <param name="package">The package of the type.</param>
	/// <param name="name">What the profile says. Null for the default.</param>
	/// <param name="profile">The id of the profile.</param>
	/// <returns>Null if there is none.</returns>
	public StoredConnection? Find(string type, string? package, string? name, string? profile)
	{
		var all = Connections.OrEmpty().Where(connection => connection.Is(type, package)).ToArray();
		if (profile is not null && all.FirstOrDefault(connection => ProfileIds.Comparer.Equals(connection.Profile, profile)) is { } own)
		{
			return own;
		}

		var shared = all.Where(static connection => connection.Profile is null);
		// A name that one has now counts more than one that another had before.
		return name is null ? shared.FirstOrDefault()
			: shared.FirstOrDefault(connection => ProfileIds.Comparer.Equals(connection.Name, name))
			  ?? shared.FirstOrDefault(connection => connection.FormerNames.OrEmpty().Contains(name, ProfileIds.Comparer));
	}
}

/// <summary>
/// Where the connections of this PC are. Every program that runs a profile reads it itself, also one without the app, so no secret is ever
/// handed over. Only the app writes it.
/// </summary>
public static class ConnectionFile
{
	/// <summary>Another place for the file, for tests.</summary>
	public const string PathVariable = "SHARPSTICKS_CONNECTIONS_FILE";

	public static string DefaultPath => Environment.GetEnvironmentVariable(PathVariable) is { Length: > 0 } path
		? path
		: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SharpSticks", "connections.json");

	/// <returns>None if there is no file, and in the browser.</returns>
	/// <exception cref="ProfileException">It can't be read.</exception>
	public static StoredConnections Read(string? path = null)
	{
		if (OperatingSystem.IsBrowser())
		{
			return StoredConnections.Empty;
		}

		path ??= DefaultPath;
		try
		{
			return File.Exists(path) ? Parse(SafeRead.Text(path)) : StoredConnections.Empty;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error, Code = "connections.read", Path = string.Empty,
				Message = $"The connections of this PC can't be read: {exception.Message}",
			});
		}
	}

	/// <exception cref="JsonException">It is something else, or from a later version.</exception>
	public static StoredConnections Parse(string json)
	{
		var stored = JsonSerializer.Deserialize(json, ConnectionJsonContext.Default.StoredConnections) ?? throw new JsonException("The file is empty.");
		return stored.FormatVersion <= StoredConnections.CurrentVersion ? stored : throw new JsonException("The file is from a later version of SharpSticks.");
	}

	public static string ToJson(StoredConnections connections) => JsonSerializer.Serialize(connections, ConnectionJsonContext.Default.StoredConnections);

	/// <summary>All that are secret, for a log that must not have them. One that can't be read here can't get into it either.</summary>
	public static IEnumerable<string> SecretsIn(StoredConnections connections) =>
		connections.Connections.OrEmpty().SelectMany(static connection => connection.Secrets?.Values ?? []).Select(SecretProtection.TryOpen).OfType<string>();

	/// <summary>Its settings with the secrets among them. One that can't be read here is missing.</summary>
	internal static JsonObject WholeSettings(StoredConnection connection)
	{
		var settings = connection.Settings?.DeepClone().AsObject() ?? [];
		foreach (var (name, secret) in connection.Secrets ?? ImmutableSortedDictionary<string, string>.Empty)
		{
			if (SecretProtection.TryOpen(secret) is { } text)
			{
				settings[name] = text;
			}
		}

		return settings;
	}
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(StoredConnections))]
internal sealed partial class ConnectionJsonContext : JsonSerializerContext;
