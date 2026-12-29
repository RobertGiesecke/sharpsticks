using System.Text.Json;
using System.Text.Json.Serialization;
// Also a global using of the app, but the test project compiles this file too.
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

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RunnerMessage))]
internal sealed partial class RunnerMessageContext : JsonSerializerContext;
