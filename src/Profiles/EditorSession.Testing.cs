using System.Text.Json;

namespace SharpSticks.Profiles;

// output.test: "Hold to test" of an output with values of its own. The page says it again and again while the button is held,
// and once without an output when it is let go.
public sealed partial class EditorSession
{
	private string? Testing(string type, JsonElement root, long? id)
	{
		if (type != "output.test")
		{
			return null;
		}

		if (control is null)
		{
			return Error(id, "run.unavailable", "Profiles can only be started from the SharpSticks icon here.");
		}

		var profileId = ProfileId(root);
		OutputTest? test = null;
		if (root.TryGetProperty("test", out var given) && given.ValueKind != JsonValueKind.Null && (test = OutputTest.FromJson(given.GetRawText())) is null)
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

		return control.Test(profileId, test)
			? Reply(id, static _ => { })
			: Error(id, "profile.stopped", "The profile doesn't run.");
	}
}
