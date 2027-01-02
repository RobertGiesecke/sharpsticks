using System.Text.Json;
using System.Text.Json.Serialization;
using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.Profiles;

/// <summary>What the user of this PC has said about a command that a profile wants to start. It counts for just this command in just this profile.</summary>
public sealed record ProgramPermission
{
	/// <summary>The <see cref="ProfileDocument.Id"/>. A profile from somebody else can't use what another one was allowed.</summary>
	public required string Profile { get; init; }

	public required string Program { get; init; }
	public string? Arguments { get; init; }
	public string? WorkingFolder { get; init; }

	/// <summary>False: the user doesn't want it, and isn't asked again.</summary>
	public bool IsAllowed { get; init; }

	public static ProgramPermission Of(string profile, StartProgramDto step, bool isAllowed = false) => new()
	{
		Profile = profile, Program = step.Program, Arguments = Given(step.Arguments), WorkingFolder = Given(step.WorkingFolder), IsAllowed = isAllowed,
	};

	internal static ProgramPermission Of(string profile, StartProgramCall call) => new()
	{
		Profile = profile, Program = call.Program, Arguments = Given(call.Arguments), WorkingFolder = Given(call.Folder),
	};

	/// <summary>The whole command, as somebody would type it.</summary>
	[JsonIgnore]
	public string Command => new StartProgramCall { Program = Program, Arguments = Arguments ?? string.Empty }.Command;

	/// <summary>Letter by letter: what looks like the same command may be another one.</summary>
	public bool IsFor(ProgramPermission other) => ProfileIds.Comparer.Equals(Profile, other.Profile)
		&& Program == other.Program && (Arguments ?? string.Empty) == (other.Arguments ?? string.Empty) && (WorkingFolder ?? string.Empty) == (other.WorkingFolder ?? string.Empty);

	/// <summary>Why a program can't be started, whoever allows it. Null if it can.</summary>
	public static string? WhyNot(string program) => InputSynthesis.Calls.ProgramCall.WhyNot(new() { Program = program });

	/// <summary>All commands of a profile, each once.</summary>
	public static ImmutableArray<ProgramPermission> In(ProfileDocument document) =>
		[..DocumentParts.Of(document).OfType<StartProgramDto>().Where(static step => !string.IsNullOrWhiteSpace(step.Program)).Select(step => Of(document.Id, step)).Distinct()];

	private static string? Given(string? text) => string.IsNullOrEmpty(text) ? null : text;
}

/// <summary>The commands that were allowed or refused on this PC.</summary>
public interface IProgramPermissions
{
	/// <returns>Null if nobody has said anything yet.</returns>
	/// <exception cref="ProfileException">Nobody knows, because they can't be read.</exception>
	bool? Find(ProgramPermission command);
}

/// <summary>The same for the app, which asks the user. Nothing that runs a profile gets this one.</summary>
public interface IProgramPermissionStore : IProgramPermissions
{
	/// <summary>Only for what the user has clicked.</summary>
	/// <exception cref="ProfileException">It can't be stored.</exception>
	void Set(ProgramPermission command);
}

/// <summary>
/// The file with them, beside the packages that were allowed. Each program that runs a profile reads it itself before it starts something, so
/// that nobody has to be trusted to pass it on. Only the app writes it, and no profile has anything of it.
/// </summary>
public sealed class ProgramPermissionFile(string path) : IProgramPermissions
{
	/// <summary>In the folder of the packages that were allowed, which SHARPSTICKS_CACHE can move.</summary>
	public static string DefaultPath => Path.Combine(
		Environment.GetEnvironmentVariable("SHARPSTICKS_CACHE") is { Length: > 0 } folder
			? folder
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SharpSticks", "custom-builds"),
		"allowed-programs.json");

	public bool? Find(ProgramPermission command)
	{
		foreach (var known in Read())
		{
			if (known.IsFor(command))
			{
				return known.IsAllowed;
			}
		}

		return null;
	}

	/// <summary>The file with another answer.</summary>
	/// <exception cref="ProfileException">It can't be read, so nobody knows what would get lost.</exception>
	internal string With(ProgramPermission command) => JsonSerializer.Serialize([..Read().Where(known => !known.IsFor(command)), command], ProgramPermissionJsonContext.Default.ImmutableArrayProgramPermission);

	private ImmutableArray<ProgramPermission> Read()
	{
		try
		{
			return File.Exists(path) ? JsonSerializer.Deserialize(SafeRead.Text(path), ProgramPermissionJsonContext.Default.ImmutableArrayProgramPermission).OrEmpty() : [];
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			throw Problem($"Which programs may start on this PC can't be read: {exception.Message}");
		}
	}

	internal static ProfileException Problem(string message) => new(new ProfileProblem { Severity = ProblemSeverity.Error, Code = "programs.file", Path = string.Empty, Message = message });
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ImmutableArray<ProgramPermission>))]
internal sealed partial class ProgramPermissionJsonContext : JsonSerializerContext;
