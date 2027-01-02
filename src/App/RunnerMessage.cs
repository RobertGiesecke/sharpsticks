using System.Globalization;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SharpSticks.InputSynthesis;
using SharpSticks.OutputAbstractions;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.App;

internal enum RunnerStatus
{
	Running,
	Failed,

	/// <summary>The new state of its file can't be built. The profile goes on as it was.</summary>
	ReloadFailed,

	/// <summary>It can't start, because somebody else has one of its output devices. Nothing is wrong with it. The text says which one.</summary>
	OutputsTaken,

	/// <summary>Ended as asked, with everything released.</summary>
	Stopped,

	/// <summary>
	/// Has given its output devices up for the process that replaces it, with every key and mouse button released. The text
	/// is what the other one needs to go on from here. It waits for <see cref="RunnerMessage.ReclaimCommand"/> or the end.
	/// </summary>
	Released,

	/// <summary>
	/// Was asked to give some of its output devices up, and will do that after the frame that runs. The text is the id of
	/// the mode it is in. It comes also if the frame never ends, and then it is all that is known.
	/// </summary>
	Yielding,

	/// <summary>
	/// Is paused, with every key and mouse button released, and has given the output devices up that it was asked for. The
	/// text is as for <see cref="Released"/>. It goes on waiting, and can be told anything that a paused profile can be told.
	/// </summary>
	Yielded,

	/// <summary>Has the output devices again that it was told to take back, and is still paused unless it was told to go on with them.</summary>
	Regained,

	/// <summary>The answer to <see cref="RunnerMessage.WhereCommand"/>. The text is as for <see cref="Released"/>.</summary>
	Where,

	/// <summary>Couldn't take them back, all or none. It is still paused, and can be told to try again. The text says why.</summary>
	RegainFailed,

	/// <summary>A step says that this profile is to end. It runs until the app has stopped it.</summary>
	WantsToStop,

	/// <summary>A step says that another profile is to run in place of this one. The text is its id.</summary>
	WantsOther,

	/// <summary>The button that pauses the profile does so now, and everything is let go.</summary>
	PausedByButton,

	/// <summary>That button no longer pauses it.</summary>
	PauseButtonOff,
}

/// <summary>What a profile's process is to do with some of its output devices, for another profile.</summary>
/// <param name="IsBack">It takes them back. Otherwise it pauses and gives them up.</param>
/// <param name="DeviceIds">Which ones. Without any, it only pauses, and says when it has.</param>
internal sealed record OutputsRequest(bool IsBack, ImmutableHashSet<uint> DeviceIds)
{
	private const string On = " on";
	private const string Held = " held";

	/// <summary>
	/// It has everything back with this and goes on at once, like this. An axis would jump otherwise: to its value of the pause, and from
	/// there to where it belongs. Null: it stays paused.
	/// </summary>
	public RunSteering? GoesOnAs { get; init; }

	public string ToLine() => (IsBack ? RunnerMessage.RegainCommand : RunnerMessage.YieldCommand)
	                          + string.Join(',', DeviceIds.Order().Select(static id => id.ToString(CultureInfo.InvariantCulture)))
	                          + (GoesOnAs is { } steering ? steering.HoldsInputBack ? Held : On : string.Empty);

	/// <summary>Null if the line is something else.</summary>
	public static OutputsRequest? FromLine(string line)
	{
		var isBack = line.StartsWith(RunnerMessage.RegainCommand, StringComparison.Ordinal);
		if (!isBack && !line.StartsWith(RunnerMessage.YieldCommand, StringComparison.Ordinal))
		{
			return null;
		}

		RunSteering? goesOnAs = !isBack ? null
			: line.EndsWith(On, StringComparison.Ordinal) ? new RunSteering()
			: line.EndsWith(Held, StringComparison.Ordinal) ? new RunSteering { HoldsInputBack = true }
			: null;
		if (goesOnAs is { } steering)
		{
			line = line[..^(steering.HoldsInputBack ? Held : On).Length];
		}

		var ids = ImmutableHashSet.CreateBuilder<uint>();
		foreach (var part in line[(isBack ? RunnerMessage.RegainCommand : RunnerMessage.YieldCommand).Length..].Split(',', StringSplitOptions.RemoveEmptyEntries))
		{
			if (!uint.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
			{
				return null;
			}

			ids.Add(id);
		}

		return new(isBack, ids.ToImmutable()) { GoesOnAs = goesOnAs };
	}
}

/// <summary>What whoever started a profile tells it while it runs.</summary>
/// <param name="IsPaused">Its program is not in front.</param>
/// <param name="HoldsInputBack">It runs only because its editor is in front.</param>
internal readonly record struct RunSteering(bool IsPaused, bool HoldsInputBack)
{
	/// <summary>Null if the options are not all of this kind.</summary>
	public static RunSteering? FromOptions(ReadOnlySpan<string> options)
	{
		var steering = new RunSteering();
		foreach (var option in options)
		{
			switch (option)
			{
				case RunnerCommand.PausedOption:
					steering = steering with { IsPaused = true };
					break;
				case RunnerCommand.HeldBackOption:
					steering = steering with { HoldsInputBack = true };
					break;
				default:
					return null;
			}
		}

		return steering;
	}
}

/// <summary>What a profile's process says about itself to <c>ProfileSupervisor</c>, in a frame of its own.</summary>
internal sealed record RunnerMessage(RunnerStatus Status, string? Text = null)
{
	/// <summary>The output device that another program has. Null if it is something else that keeps the profile from running.</summary>
	public uint? TakenDevice { get; init; }

	/// <summary>The parts of <see cref="Text"/>, if it has any. An older process with the user's own code only has the text.</summary>
	public RunObstacle? Obstacle { get; init; }

	/// <summary>Ends the profile. The other lines in this direction are <see cref="TelemetryWatch"/>.</summary>
	public const string StopCommand = "stop";

	/// <summary>
	/// The file of the profile has changed, and the process can go on with it. What <see cref="TelemetryWatch"/> says
	/// after this is for the new state.
	/// </summary>
	public const string ReloadCommand = "reload";

	/// <summary>Everything is let go, without anything happening because of it, and the mode stays.</summary>
	public const string PauseCommand = "pause";

	public const string ResumeCommand = "resume";

	/// <summary>Keys and mouse actions are worked out and shown, and not sent.</summary>
	public const string HoldCommand = "hold";

	public const string SendCommand = "send";

	/// <summary>
	/// Followed by a device of the profile and the instance of a connected one, separated by spaces: the user has said
	/// that this is the device. See <see cref="AssignLine"/>.
	/// </summary>
	public const string AssignCommand = "assign";

	public static string AssignLine(string alias, Guid instanceGuid) => $"{AssignCommand} {instanceGuid:D} {alias}";

	/// <summary>Null for any other line.</summary>
	public static (string Alias, Guid InstanceGuid)? ParseAssign(string line) =>
		line.Split(' ', 3) is [AssignCommand, var instance, { Length: > 0 } alias] && Guid.TryParseExact(instance, "D", out var instanceGuid)
			? (alias, instanceGuid)
			: null;

	/// <summary>
	/// What a running profile says about its devices, as the message for the editor that it is (library design,
	/// section 6b): <c>device.disconnected</c>, <c>device.reconnected</c> or <c>device.needsChoice</c>.
	/// </summary>
	public static string DeviceEvent(ProfileDeviceEvent change)
	{
		using var buffer = new MemoryStream();
		using (var json = new Utf8JsonWriter(buffer))
		{
			json.WriteStartObject();
			json.WriteString("type", change.Kind switch
			{
				DeviceEventKind.Lost => DeviceDisconnected,
				DeviceEventKind.Reconnected => DeviceReconnected,
				_ => DeviceNeedsChoice,
			});
			if (change.Kind == DeviceEventKind.NeedsChoice)
			{
				json.WriteStartArray("aliases");
				foreach (var alias in change.Aliases)
				{
					json.WriteStringValue(alias);
				}

				json.WriteEndArray();
				json.WriteStartArray("candidates");
				foreach (var candidate in change.Candidates)
				{
					json.WriteStartObject();
					json.WriteString("productName", candidate.ProductName);
					json.WriteString("productGuid", candidate.ProductGuid);
					json.WriteString("instanceGuid", candidate.InstanceGuid);
					json.WriteEndObject();
				}

				json.WriteEndArray();
			}
			else
			{
				json.WriteString("alias", change.Aliases[0]);
			}

			if (change.Match is { } match)
			{
				json.WriteString("match", match switch
				{
					DeviceRebind.Exact => "exact",
					DeviceRebind.Product => "product",
					_ => "chosen",
				});
			}

			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
	}

	/// <summary>
	/// The app has ended the process of a profile, or couldn't, and the profile has lost where it was: a message for the editor, like
	/// <see cref="DeviceEvent"/>.
	/// </summary>
	/// <param name="text">What the user is told.</param>
	public static string EndedEvent(string text) => Event(ProfileEnded, text);

	/// <summary>The process of a profile can't be ended: a message for the editor, like <see cref="EndedEvent"/>.</summary>
	/// <param name="text">What the user is told. Null: it is gone after all, and what was told before is over.</param>
	public static string StuckEvent(string? text) => Event(ProfileStuck, text);

	private static string Event(string type, string? text)
	{
		using var buffer = new MemoryStream();
		using (var json = new Utf8JsonWriter(buffer))
		{
			json.WriteStartObject();
			json.WriteString("type", type);
			if (text is not null)
			{
				json.WriteString("text", text);
			}

			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
	}

	public const string ProfileEnded = "profile.ended";
	public const string ProfileStuck = "profile.stuck";
	public const string DeviceDisconnected = "device.disconnected";
	public const string DeviceReconnected = "device.reconnected";
	public const string DeviceNeedsChoice = "device.needsChoice";

	/// <summary>
	/// Starts a line that gives a curve of the running profile other numbers: the rest of it is the JSON of
	/// <see cref="CurveTune"/>. The first one makes the process build the profile for it, as after <see cref="ReloadCommand"/>.
	/// </summary>
	public const string TuneCommand = "tune ";

	/// <summary>
	/// Starts a line that shows a value at an output of the running profile, whatever its rules say: the rest of it is the JSON of
	/// <see cref="OutputTest"/>, or nothing to end that. It also ends by itself if the line isn't said again within <see cref="TestLasts"/>.
	/// </summary>
	public const string TestCommand = "test ";

	/// <summary>
	/// Starts a line that uses an output of the running profile in three seconds as if somebody pressed it: the rest of it is the JSON of
	/// <see cref="OutputSend"/>, or nothing to end that.
	/// </summary>
	public const string PressCommand = "press ";

	/// <summary>How long a test goes on without anybody saying that the button is still held.</summary>
	public static readonly TimeSpan TestLasts = TimeSpan.FromSeconds(1);

	/// <summary>
	/// The process gives its output devices up as they are, for another process of the same profile that can't be built in
	/// this one. It answers with <see cref="RunnerStatus.Released"/>.
	/// </summary>
	public const string ReleaseCommand = "release";

	/// <summary>The other process didn't get to run: this one takes its output devices back and goes on.</summary>
	public const string ReclaimCommand = "reclaim";

	/// <summary>
	/// Another profile is about to run: this one pauses and gives the output devices up whose numbers follow, "1,3", see
	/// <see cref="OutputsRequest"/>. It answers with <see cref="RunnerStatus.Yielded"/>. It keeps its process and its state,
	/// and doesn't go on before <see cref="RegainCommand"/>, whatever it is told.
	/// </summary>
	public const string YieldCommand = "yield ";

	/// <summary>
	/// Takes such output devices back, without going on, or with "1,3 on" to go on at once, and "1,3 held" for its editor. It answers
	/// with <see cref="RunnerStatus.Regained"/> or <see cref="RunnerStatus.RegainFailed"/>.
	/// </summary>
	public const string RegainCommand = "regain ";

	/// <summary>A paused profile is asked where it is, for its editor and for a process that shows it. It answers with <see cref="RunnerStatus.Where"/>.</summary>
	public const string WhereCommand = "where";

	/// <summary>The environment variable with what the process before this one has handed over.</summary>
	public const string HandoverVariable = "SHARPSTICKS_HANDOVER";

	public static string ToText(RuntimeHandover handover) => JsonSerializer.Serialize(handover, RunnerMessageContext.Default.RuntimeHandover);

	/// <summary>The same for a process that starts later: another profile may have had the output devices since.</summary>
	public static string? WithSharedOutputs(string? text) => ToHandover(text) is { } handover ? ToText(handover with { OutputsWereShared = true }) : null;

	/// <summary>Null without a text, and for one that can't be read: the profile then starts as if it were the first.</summary>
	public static RuntimeHandover? ToHandover(string? text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return null;
		}

		try
		{
			return JsonSerializer.Deserialize(text, RunnerMessageContext.Default.RuntimeHandover);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	public byte[] ToContent() => JsonSerializer.SerializeToUtf8Bytes(this, RunnerMessageContext.Default.RunnerMessage);

	/// <summary>Null for something else.</summary>
	public static RunnerMessage? FromContent(ReadOnlySpan<byte> content)
	{
		try
		{
			return JsonSerializer.Deserialize(content, RunnerMessageContext.Default.RunnerMessage);
		}
		catch (JsonException)
		{
			return null;
		}
	}
}

/// <summary>New numbers for one curve of the running profile.</summary>
/// <param name="Curve">Its name, see <see cref="CurveTunes"/>.</param>
/// <param name="Values">The numbers that change, by the names they have in a profile.</param>
internal sealed record CurveTune(string Curve, Dictionary<string, double> Values)
{
	public string ToLine() => RunnerMessage.TuneCommand + JsonSerializer.Serialize(this, RunnerMessageContext.Default.CurveTune);

	/// <summary>Null if the line is something else.</summary>
	public static CurveTune? FromLine(string line)
	{
		if (!line.StartsWith(RunnerMessage.TuneCommand, StringComparison.Ordinal))
		{
			return null;
		}

		try
		{
			return JsonSerializer.Deserialize(line.AsSpan(RunnerMessage.TuneCommand.Length), RunnerMessageContext.Default.CurveTune) is { Curve: not null, Values: not null } tune
				? tune
				: null;
		}
		catch (JsonException)
		{
			return null;
		}
	}
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RunnerMessage))]
[JsonSerializable(typeof(CurveTune))]
[JsonSerializable(typeof(RuntimeHandover))]
internal sealed partial class RunnerMessageContext : JsonSerializerContext;
