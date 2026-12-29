using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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

	/// <summary>Ended as asked, with everything released.</summary>
	Stopped,

	/// <summary>
	/// Has given its output devices up for the process that replaces it, with every key and mouse button released. The text
	/// is what the other one needs to go on from here. It waits for <see cref="RunnerMessage.ReclaimCommand"/> or the end.
	/// </summary>
	Released,
}

/// <summary>
/// One status line from a profile's process to <c>ProfileSupervisor</c>. The lines between them are
/// messages for the editor, see <see cref="TelemetryWatch.IsForEditor"/>.
/// </summary>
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

internal sealed record RunnerMessage(RunnerStatus Status, string? Text = null)
{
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
	public static string DeviceLine(ProfileDeviceEvent change)
	{
		using var buffer = new MemoryStream();
		using (var json = new Utf8JsonWriter(buffer))
		{
			json.WriteStartObject();
			// First, as TelemetryWatch.IsForEditor expects it.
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

	public const string DeviceDisconnected = "device.disconnected";
	public const string DeviceReconnected = "device.reconnected";
	public const string DeviceNeedsChoice = "device.needsChoice";

	/// <summary>Whether a line for the editor is one of <see cref="DeviceLine"/>.</summary>
	public static bool IsAboutDevice(string line) => line.StartsWith("{\"type\":\"device.", StringComparison.Ordinal);

	/// <summary>
	/// Starts a line that gives a curve of the running profile other numbers: the rest of it is the JSON of
	/// <see cref="CurveTune"/>. The first one makes the process build the profile for it, as after <see cref="ReloadCommand"/>.
	/// </summary>
	public const string TuneCommand = "tune ";

	/// <summary>
	/// The process gives its output devices up as they are, for another process of the same profile that can't be built in
	/// this one. It answers with <see cref="RunnerStatus.Released"/>.
	/// </summary>
	public const string ReleaseCommand = "release";

	/// <summary>The other process didn't get to run: this one takes its output devices back and goes on.</summary>
	public const string ReclaimCommand = "reclaim";

	/// <summary>The environment variable with what the process before this one has handed over.</summary>
	public const string HandoverVariable = "SHARPSTICKS_HANDOVER";

	public static string ToText(RuntimeHandover handover) => JsonSerializer.Serialize(handover, RunnerMessageContext.Default.RuntimeHandover);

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

	public string ToLine() => JsonSerializer.Serialize(this, RunnerMessageContext.Default.RunnerMessage);

	public static RunnerMessage? FromLine(string line)
	{
		try
		{
			return JsonSerializer.Deserialize(line, RunnerMessageContext.Default.RunnerMessage);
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
