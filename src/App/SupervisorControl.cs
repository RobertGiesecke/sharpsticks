namespace SharpSticks.App;

/// <summary>Lets the editor start and stop profiles. Failures reach the user as the supervisor's notifications.</summary>
internal sealed class SupervisorControl(ProfileStore store, ProfileSupervisor supervisor) : IProfileControl
{
	public bool RestartIfRunning(string profileId)
	{
		if (store.Find(profileId) is { } entry)
		{
			if (entry.IsSameAs(supervisor.Running) || supervisor.IsPaused(entry))
			{
				_ = supervisor.ApplyAsync(entry);
				return true;
			}
		}

		supervisor.RestartWatcher(profileId);
		return false;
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

	public bool Test(string profileId, OutputTest? test) => store.Find(profileId) is { } entry && supervisor.Test(entry, test?.ToJson());
	public bool Send(string profileId, OutputSend? send) => store.Find(profileId) is { } entry && supervisor.Send(entry, send?.ToJson());

	public void Run(string profileId)
	{
		if (store.Find(profileId) is { } entry)
		{
			_ = supervisor.SwitchToAsync(entry);
		}
	}

	public void Stop() => _ = supervisor.StopAsync();
}
