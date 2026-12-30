using System.Buffers;
using System.Text;
using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>Why a profile that doesn't run has no live values.</summary>
public enum WatchObstacleKind
{
	/// <summary>It has problems that keep it from running. The page lists them.</summary>
	Problems,

	/// <summary>Its program with the user's code isn't there: it is being built, or that failed. The page knows which.</summary>
	Code,

	/// <summary>The process that reads the inputs didn't get as far as reading them.</summary>
	Failed,

	/// <summary>That process has read them and ended by itself.</summary>
	Stopped,

	/// <summary>Editors show more profiles than can be watched at a time, and other ones were asked for later.</summary>
	Limit,

	/// <summary>There is no file with this profile anymore, or it can't be read.</summary>
	Missing,
}

/// <summary>
/// Why a profile that doesn't run has no live values, for the editors that wait for them (library design, section 7):
/// <c>{ "type": "telemetry.state", "profile": "f18", "reason": "failed", "text": "…" }</c>. With <c>"retried": true</c>, it
/// is the outcome of another try, and not the reason that was known already.
/// </summary>
/// <param name="Kind">The <c>reason</c>. It is null once there is none anymore.</param>
/// <param name="Text">What the process or the system says about it. Only for <see cref="WatchObstacleKind.Failed"/> and <see cref="WatchObstacleKind.Stopped"/>, and not always there.</param>
public sealed record WatchObstacle(WatchObstacleKind Kind, string? Text = null)
{
	/// <summary>What a message says. Null if there is no reason anymore.</summary>
	internal static WatchObstacle? Read(JsonElement message) => message.GetProperty("reason"u8).GetString() is not { } reason ? null : new(
		reason switch
		{
			"problems" => WatchObstacleKind.Problems,
			"code" => WatchObstacleKind.Code,
			"stopped" => WatchObstacleKind.Stopped,
			"limit" => WatchObstacleKind.Limit,
			"missing" => WatchObstacleKind.Missing,
			_ => WatchObstacleKind.Failed,
		},
		message.TryGetProperty("text"u8, out var text) ? text.GetString() : null);

	/// <param name="key">See <see cref="WatchKey"/>. The message has a <c>branch</c> if it isn't about the one that runs.</param>
	/// <param name="obstacle">Null if there is none anymore.</param>
	/// <param name="isRetried">Whether this is what came of a <c>telemetry.retry</c>.</param>
	internal static string ToLine(string key, WatchObstacle? obstacle, bool isRetried = false)
	{
		var (profileId, branch) = WatchKey.Split(key);
		var buffer = new ArrayBufferWriter<byte>();
		using (var json = new Utf8JsonWriter(buffer))
		{
			json.WriteStartObject();
			json.WriteString("type"u8, "telemetry.state"u8);
			json.WriteString("profile"u8, profileId);
			if (branch is not null)
			{
				json.WriteString("branch"u8, branch);
			}

			if (obstacle is null)
			{
				json.WriteNull("reason"u8);
			}
			else
			{
				json.WriteString("reason"u8, obstacle.Kind switch
				{
					WatchObstacleKind.Problems => "problems"u8,
					WatchObstacleKind.Code => "code"u8,
					WatchObstacleKind.Stopped => "stopped"u8,
					WatchObstacleKind.Limit => "limit"u8,
					WatchObstacleKind.Missing => "missing"u8,
					_ => "failed"u8,
				});
				if (obstacle.Text is { } text)
				{
					json.WriteString("text"u8, text);
				}

				if (isRetried)
				{
					json.WriteBoolean("retried"u8, true);
				}
			}

			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(buffer.WrittenSpan);
	}
}