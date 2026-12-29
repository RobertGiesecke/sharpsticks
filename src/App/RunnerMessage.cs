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
internal sealed record RunnerMessage(RunnerStatus Status, string? Text = null)
{
	/// <summary>Ends the profile. The other lines in this direction are <see cref="TelemetryWatch"/>.</summary>
	public const string StopCommand = "stop";

	/// <summary>
	/// The file of the profile has changed, and the process can go on with it. What <see cref="TelemetryWatch"/> says
	/// after this is for the new state.
	/// </summary>
	public const string ReloadCommand = "reload";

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
