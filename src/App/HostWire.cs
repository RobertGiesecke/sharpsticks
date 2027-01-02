using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.App;

// What the app and the program with the user's code say to each other over the program's stdin and stdout: frames as in
// RunnerFrames.cs, with one JSON object in each. Only steps and sweeps are something else, see PartMessageKind. Each side may send at any time. A question has an id and gets one answer
// with it; a message without an id is an event of the program. Pipes to a child process work the same on Windows and
// Linux, need no name that another user could take, and end with either side. This file is compiled into both.

/// <summary>A question to the program.</summary>
internal sealed record HostRequest
{
	/// <summary>Starts the program for questions instead of a profile. It opens no device then.</summary>
	public const string ProxyVerb = "proxy";

	/// <summary>Lets go of the outputs of extensions that the profiles on stdin may have left on, and ends. See <see cref="ExtensionOutputRelease"/>.</summary>
	public const string ReleaseOutputsVerb = "release-outputs";

	/// <summary>Between two profiles on stdin.</summary>
	public const char ProfileSeparator = '\0';

	/// <summary>The descriptions of its custom types.</summary>
	public const string Kinds = "kinds";

	/// <summary>Checks <see cref="Document"/> with the code, so it also tells what a constructor refuses.</summary>
	public const string Validate = "validate";

	/// <summary>
	/// Makes the modifier, computed input or macro step of <see cref="Document"/> and keeps it as <see cref="Instance"/>, in
	/// place of an older one. What it is follows from the document, see <see cref="SimulatedPart.KindOf"/>.
	/// </summary>
	public const string Open = "open";

	/// <summary>Gives an open one the settings in <see cref="Document"/>.</summary>
	public const string Set = "set";

	public const string Close = "close";

	/// <summary>How the tiles of <see cref="Grid"/> look.</summary>
	public const string Preview = "preview";

	/// <summary>What the types offer for each of <see cref="Devices"/>.</summary>
	public const string Entries = "entries";

	/// <summary>An importer reads <see cref="Import"/>. The app ends the program after that.</summary>
	public const string ImportFile = "import";

	/// <summary>Nobody waits for the answer to <see cref="Target"/> any more. Has no answer itself.</summary>
	public const string Cancel = "cancel";

	public long Id { get; init; }
	public required string Type { get; init; }

	/// <summary>
	/// A profile with its devices in it: the program reads no other file. For something open it is
	/// one from <see cref="ModifierSimulator"/>.
	/// </summary>
	public JsonElement? Document { get; init; }

	/// <summary>The app gives the numbers. They start at 1.</summary>
	public long Instance { get; init; }

	public long Target { get; init; }

	public GridQuestion? Grid { get; init; }

	/// <summary>By alias.</summary>
	public ImmutableSortedDictionary<string, DeviceDescription>? Devices { get; init; }

	public ProfileImportRequest? Import { get; init; }

	/// <summary>The importer that reads it, and its package.</summary>
	public string? Importer { get; init; }

	/// <inheritdoc cref="Importer"/>
	public string? Package { get; init; }

	public static JsonElement ToElement(LoadedProfile profile)
	{
		using var json = JsonDocument.Parse(ProfileJson.Write(profile.Document with { DeviceFile = null, Devices = profile.Devices }));
		return json.RootElement.Clone();
	}
}

/// <summary>An answer of the program, or an event.</summary>
internal sealed record HostMessage
{
	/// <summary>The program takes questions.</summary>
	public const string Ready = "ready";

	/// <summary>The user's code wrote <see cref="Text"/> to the console, for <see cref="Instance"/> if that is known.</summary>
	public const string Log = "log";

	/// <summary><see cref="Instance"/> threw <see cref="Failure"/> and is gone. Comes before the answer.</summary>
	public const string Died = "died";

	/// <summary>The question that this answers. Null for an event.</summary>
	public long? Id { get; init; }

	public string? Event { get; init; }
	public long? Instance { get; init; }
	public string? Text { get; init; }

	public JsonElement? Kinds { get; init; }

	/// <summary>From <see cref="CustomEntries.WriteFor"/>.</summary>
	public JsonElement? Entries { get; init; }

	/// <summary>The answer to <see cref="HostRequest.Validate"/>, or why another question can't be answered.</summary>
	public ImmutableArray<HostProblem>? Problems { get; init; }

	public bool IsContinuous { get; init; }

	/// <summary>See <see cref="SimulatedPart.Inputs"/>.</summary>
	public ImmutableArray<string>? Inputs { get; init; }

	public SimulatedState? State { get; init; }

	/// <summary>The answer to <see cref="HostRequest.Preview"/>.</summary>
	public GridAnswer? Grid { get; init; }

	public ProfileImportResult? Imported { get; init; }

	/// <summary>The code threw something unexpected.</summary>
	public HostFailure? Failure { get; init; }
}

/// <summary>An exception of the user's code.</summary>
internal sealed record HostFailure
{
	public required string Type { get; init; }
	public required string Message { get; init; }

	/// <summary>The places in the trace that have a file, the innermost first. The app knows which of them are the user's.</summary>
	public ImmutableArray<HostFrame> Frames { get; init; } = [];
}

internal sealed record HostFrame
{
	public required string File { get; init; }
	public int Line { get; init; }
}

internal sealed record HostProblem
{
	public bool IsError { get; init; }
	public required string Code { get; init; }
	public required string Path { get; init; }
	public required string Message { get; init; }
	public ImmutableArray<string>? Ids { get; init; }

	public static ImmutableArray<HostProblem> From(ImmutableArray<ProfileProblem> problems) =>
	[
		..problems.Select(static problem => new HostProblem
		{
			IsError = problem.Severity == ProblemSeverity.Error,
			Code = problem.Code,
			Path = problem.Path,
			Message = problem.Message,
			Ids = problem.Ids.IsDefaultOrEmpty ? null : problem.Ids,
		}),
	];

	public ProfileProblem ToProblem() => new()
	{
		Severity = IsError ? ProblemSeverity.Error : ProblemSeverity.Warning,
		Code = Code,
		Path = Path,
		Message = Message,
		Ids = Ids ?? [],
	};
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HostRequest))]
[JsonSerializable(typeof(HostMessage))]
internal sealed partial class HostWireContext : JsonSerializerContext;
