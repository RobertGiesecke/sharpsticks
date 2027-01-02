using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace SharpSticks.Profiles;

/// <summary>What the user has set for all profiles on this PC.</summary>
public sealed record StoredDefaults
{
	public int FormatVersion { get; init; } = SettingsFile.CurrentVersion;

	/// <summary>Not a profile, although it is in the same folder.</summary>
	public string FileKind { get; init; } = DefaultsFile.Kind;

	/// <summary>One for each type. They name no <see cref="DefaultSettingsDto.Named"/>, because those belong to a profile.</summary>
	public ImmutableArray<DefaultSettingsDto> Defaults { get; init; } = [];

	public static StoredDefaults Empty { get; } = new();

	public DefaultSettingsDto? Find(string type, string? package) => Defaults.OrEmpty().FirstOrDefault(one => one.IsFor(type, package));

	/// <summary>The same with another value. Null takes it away, so that the usual one counts again.</summary>
	public StoredDefaults With(string type, string? package, string setting, JsonNode? value)
	{
		var found = Find(type, package);
		var values = found?.Values?.DeepClone().AsObject() ?? [];
		if (value is null)
		{
			values.Remove(setting);
		}
		else
		{
			values[setting] = value.DeepClone();
		}

		var rest = Defaults.OrEmpty().RemoveAll(one => one.IsFor(type, package));
		return this with { Defaults = values.Count == 0 ? rest : rest.Add((found ?? new() { Type = type, Package = package }) with { Values = values }) };
	}

	public bool Equals(StoredDefaults? other) => other is not null && FormatVersion == other.FormatVersion && Defaults.OrEmpty().SequenceEqual(other.Defaults.OrEmpty());
	public override int GetHashCode() => Defaults.OrEmpty().Length;
}

/// <summary>
/// Where the defaults of this PC are: beside the library of devices. Every program that runs a profile reads it itself, and a script does too if
/// it asks for that, see <see cref="SharedSettings.ReadThisPc"/>. Only the app writes it.
/// </summary>
public static class DefaultsFile
{
	public const string FileName = SettingsFile.FileName;

	internal const string Kind = "defaults";

	/// <inheritdoc cref="SettingsFile.PathVariable"/>
	public const string PathVariable = SettingsFile.PathVariable;

	public static string DefaultPath => SettingsFile.DefaultPath;

	/// <returns>None if there is no file, and in the browser.</returns>
	/// <exception cref="ProfileException">It can't be read.</exception>
	public static StoredDefaults Read(string? path = null)
	{
		if (OperatingSystem.IsBrowser())
		{
			return StoredDefaults.Empty;
		}

		path ??= DefaultPath;
		try
		{
			return File.Exists(path) ? Parse(SafeRead.Text(path)) : StoredDefaults.Empty;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error, Code = "defaults.read", Path = string.Empty,
				Message = $"The defaults of this PC can't be read: {exception.Message}",
			});
		}
	}

	/// <exception cref="JsonException">It is something else, or from a later version.</exception>
	public static StoredDefaults Parse(string json)
	{
		var stored = JsonSerializer.Deserialize(json, DefaultsJsonContext.Default.StoredDefaults) ?? throw new JsonException("The file is empty.");
		return stored.FormatVersion <= SettingsFile.CurrentVersion ? stored : throw new JsonException("The file is from a later version of SharpSticks.");
	}

	public static string ToJson(StoredDefaults defaults) => JsonSerializer.Serialize(defaults, DefaultsJsonContext.Default.StoredDefaults);

	/// <summary>
	/// The profile with them, for a program that runs it. A file that can't be read is no reason not to run: the usual values count then, and the
	/// settings of the app say what is wrong with it.
	/// </summary>
	public static LoadedProfile WithThisPc(this LoadedProfile profile, string? path = null)
	{
		try
		{
			return profile with { DefaultsOfThisPc = Read(path) };
		}
		catch (ProfileException exception)
		{
			Console.Error.WriteLine(exception.Message);
			return profile;
		}
	}
}

/// <summary>The defaults of this PC, for the editor.</summary>
public interface IEditorDefaults
{
	/// <exception cref="ProfileException">They can't be read.</exception>
	StoredDefaults Read();

	/// <exception cref="ProfileException">They can't be read or stored. A file that can't be read is not overwritten.</exception>
	void Change(Func<StoredDefaults, StoredDefaults> change);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(StoredDefaults))]
internal sealed partial class DefaultsJsonContext : JsonSerializerContext;
