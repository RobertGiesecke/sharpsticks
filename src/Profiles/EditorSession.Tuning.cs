using System.Text.Json;

namespace SharpSticks.Profiles;

// curve.tune (library design, sections 6 and 7): new numbers for a curve of the profile that runs, for feeling a curve in
// the game while its handle is dragged. Only the running values change. Storing them is part of profile.apply.
public sealed partial class EditorSession
{
	private string? Tuning(string type, JsonElement root, long? id)
	{
		if (type != "curve.tune")
		{
			return null;
		}

		if (control is null)
		{
			return Error(id, "run.unavailable", "Profiles can only be started from the SharpSticks icon here.");
		}

		var profileId = ProfileId(root);
		if (Text(root, "curve") is not { } curve || !root.TryGetProperty("values", out var given) || CurveTunes.ReadValues(given) is not { } values)
		{
			return Error(id, "request.invalid", "curve.tune needs the curve and its values, as numbers.");
		}

		lock (Sessions.Gate)
		{
			if (StateOf(store, profileId, null) is not { } state)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			if (!IsRunning(profileId))
			{
				return Error(id, "profile.stopped", "The profile doesn't run.");
			}

			// What runs is what was applied last. Numbers for another state would land on the wrong curve.
			if (!root.TryGetProperty("revision", out var revision) || !revision.TryGetInt32(out var number) || number != state.Revision)
			{
				return Error(id, "revision.stale", "The running profile is another state than the one this page shows.");
			}

			if (SettingTunes.IsFor(curve))
			{
				var running = LoadedProfile.FromDocument(state.Read(), store.ReadDeviceFile) with { DefaultsOfThisPc = DefaultsOfThisPc() };
				if (SettingTunes.With(running, curve, values, Services.Builds?.Get(running).Kinds ?? CustomKinds.Empty, out var why) is null)
				{
					return Error(id, why.Code, why.Message);
				}
			}
			else if (CurveTunes.Find(state.Read(), curve) is not { } current)
			{
				return Error(id, "curve.unknown", $"The running profile has no curve '{curve}' that can be changed while it runs.");
			}

			else if (CurveTunes.With(current, values, out var refusal) is null)
			{
				return Error(id, refusal.Code, refusal.Message);
			}
		}

		return control.Tune(profileId, curve, values)
			? Reply(id, static _ => { })
			: Error(id, "profile.stopped", "The profile doesn't run.");
	}
}
