using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>What this PC lacks for SharpSticks.</summary>
public sealed record PcState
{
	/// <summary>Without that, no profile can run.</summary>
	public required bool CanMakeSticks { get; init; }

	/// <summary>The app can set it up itself, and the system asks for the password in a window.</summary>
	public bool CanSetUp { get; init; }

	/// <summary>Does the same in a terminal, with the whole path of the program.</summary>
	public string Command { get; init; } = string.Empty;

	/// <summary>The .NET SDK isn't there, and the user wants to know it.</summary>
	public bool LacksSdk { get; init; }

	/// <summary>Says how to install it.</summary>
	public string SdkPage { get; init; } = string.Empty;
}

/// <summary>How <see cref="IPcSetup.SetUpAsync"/> has ended.</summary>
public enum PcSetupEnd
{
	Done,

	/// <summary>Nobody has entered the password.</summary>
	Refused,

	Failed,

	/// <summary>All is in place, but it only works after a restart of the PC.</summary>
	NeedsRestart,
}

/// <summary>What has to be done once on a PC, for the editor.</summary>
public interface IPcSetup
{
	/// <param name="isAgain">Also looks again for what was looked for already and takes a moment.</param>
	/// <param name="cancellation">The page is gone.</param>
	Task<PcState> LookAsync(bool isAgain, CancellationToken cancellation);

	/// <summary>Allows virtual sticks. Only for a click of the user. What runs as root is only fixed text of the app.</summary>
	Task<PcSetupEnd> SetUpAsync();

	/// <summary>The user doesn't want to hear of the missing SDK here anymore.</summary>
	/// <exception cref="ProfileException">It can't be stored.</exception>
	void PutOffSdk();
}

public sealed partial class EditorSession
{
	private string? Setup(string type, JsonElement root, long? id)
	{
		if (!type.StartsWith("setup.", StringComparison.Ordinal))
		{
			return null;
		}

		if (Services.Pc is not { } pc)
		{
			return Error(id, "setup.unavailable", "There is nothing to set up on this PC.");
		}

		switch (type)
		{
			case "setup.get":
				var isAgain = root.TryGetProperty("again", out var again) && again.ValueKind == JsonValueKind.True;
				return Later(id, cancellation => AnswerAsync(isAgain, null, cancellation));
			case "setup.sticks":
				return Later(id, async cancellation => await AnswerAsync(false, await pc.SetUpAsync().ConfigureAwait(false), cancellation).ConfigureAwait(false));
			case "setup.noSdk":
				pc.PutOffSdk();
				return Later(id, cancellation => AnswerAsync(false, null, cancellation));
			default:
				return null;
		}

		async Task<string> AnswerAsync(bool looksAgain, PcSetupEnd? end, CancellationToken cancellation)
		{
			var now = await pc.LookAsync(looksAgain, cancellation).ConfigureAwait(false);
			return Reply(id, json =>
			{
				json.WriteBoolean("sticks", now.CanMakeSticks);
				json.WriteBoolean("canSetUp", now.CanSetUp);
				json.WriteString("command", now.Command);
				json.WriteBoolean("noSdk", now.LacksSdk);
				json.WriteString("sdkPage", now.SdkPage);
				if (end is { } ended)
				{
					json.WriteString("end", ended switch { PcSetupEnd.Done => "done", PcSetupEnd.Refused => "refused", PcSetupEnd.NeedsRestart => "restart", _ => "failed" });
				}
			});
		}
	}
}
