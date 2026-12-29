namespace SharpSticks.App;

/// <summary>Lets the editor start and stop profiles. Failures reach the user as the supervisor's notifications.</summary>
internal sealed class SupervisorControl(ProfileStore store, ProfileSupervisor supervisor) : IProfileControl
{
	public bool RestartIfRunning(string profileId)
	{
		if (store.Find(profileId) is not { } entry
		    || !string.Equals(entry.Path, supervisor.Running?.Path, StringComparison.OrdinalIgnoreCase))
		{
			supervisor.RestartWatcher(profileId);
			return false;
		}

		_ = supervisor.SwitchToAsync(entry);
		return true;
	}

	public ProfileApplied ApplyIfRunning(string profileId)
	{
		// Asked before the switch, which answers nothing: it only has the notifications.
		var takesOver = store.Find(profileId) is { } entry && supervisor.CanTakeOver(entry);
		return !RestartIfRunning(profileId) ? ProfileApplied.NotRunning
			: takesOver ? ProfileApplied.TakenOver
			: ProfileApplied.Restarted;
	}

	public bool Tune(string profileId, string curve, IReadOnlyDictionary<string, double> values) =>
		store.Find(profileId) is { } entry && supervisor.Tune(entry, new(curve, new(values)));

	public void Run(string profileId)
	{
		if (store.Find(profileId) is { } entry)
		{
			_ = supervisor.SwitchToAsync(entry);
		}
	}

	public void Stop() => _ = supervisor.StopAsync();
}
