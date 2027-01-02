using System.Text.Json;

namespace SharpSticks.Profiles;

// output.test: "Hold to test" of an output with values of its own. The page says it again and again while the button is held,
// and once without an output when it is let go.
// output.send: "Send it in 3 s" of a control of a virtual stick. Said once, and once without anything to end it.
public sealed partial class EditorSession
{
	private string? Testing(string type, JsonElement root, long? id)
	{
		if (type is not ("output.test" or "output.send"))
		{
			return null;
		}

		if (control is null)
		{
			return Error(id, "run.unavailable", "Profiles can only be started from the SharpSticks icon here.");
		}

		var profileId = ProfileId(root);
		var isSend = type == "output.send";
		OutputSend? send = null;
		if (isSend && root.TryGetProperty("send", out var sent) && sent.ValueKind != JsonValueKind.Null && (send = OutputSend.FromJson(sent.GetRawText())) is null)
		{
			return Error(id, "request.invalid", "output.send needs an output and one of its axes, buttons or directions of a hat.");
		}

		OutputTest? test = null;
		if (!isSend && root.TryGetProperty("test", out var given) && given.ValueKind != JsonValueKind.Null && (test = OutputTest.FromJson(given.GetRawText())) is null)
		{
			return Error(id, "request.invalid", "output.test needs an output and a value.");
		}

		lock (Sessions.Gate)
		{
			if (StateOf(store, profileId, null) is null)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			if (!IsRunning(profileId))
			{
				return Error(id, "profile.stopped", "The profile doesn't run.");
			}
		}

		return (isSend ? control.Send(profileId, send) : control.Test(profileId, test))
			? Reply(id, static _ => { })
			: Error(id, "profile.stopped", "The profile doesn't run.");
	}
}
