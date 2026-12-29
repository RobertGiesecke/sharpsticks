namespace SharpSticks.App;

/// <summary>
/// Pretends to run a profile, for the values of <see cref="SimulatedTelemetry"/>: the editor then holds edits back
/// until Apply, and can start and stop it. No process is started and no device is touched. At first, the first profile of the
/// list runs.
/// </summary>
/// <param name="catalog">The profiles.</param>
/// <param name="startsFirst">False where programs decide what runs (<see cref="SimulatedPrograms"/>).</param>
internal sealed class SimulatedRun(ProfileCatalog catalog, bool startsFirst = true) : IProfileControl, IProfileStatus, IProfileRuns
{
	private volatile ProfileEntry? _Current = startsFirst ? catalog.Read().FirstOrDefault(static entry => entry is { IsReadable: true, Id: not null }) : null;

	public ProfileEntry? Running => _Current;
	public RunSteering Steering { get; private set; }

	// Nothing fails that doesn't run.
	event Action<ProfileEntry, string>? IProfileRuns.Failed
	{
		add { }
		remove { }
	}

	public Task SwitchToAsync(ProfileEntry entry, RunSteering steering)
	{
		Steering = steering;
		Set(entry);
		return Task.CompletedTask;
	}

	public Task StopAsync()
	{
		Steering = default;
		Set(null);
		return Task.CompletedTask;
	}

	public void Steer(RunSteering steering) => Steering = steering;

	public ProfileEntry? Current => _Current;

	public event Action? Changed;

	private int _Starts;

	/// <summary>As <see cref="ProfileSupervisor.Starts"/>.</summary>
	public int Starts => Volatile.Read(ref _Starts);

	public bool RestartIfRunning(string profileId)
	{
		if (!string.Equals(_Current?.Id, profileId, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		Interlocked.Increment(ref _Starts);
		return true;
	}

	public bool Tune(string profileId, string curve, IReadOnlyDictionary<string, double> values) =>
		string.Equals(_Current?.Id, profileId, StringComparison.OrdinalIgnoreCase);

	public void Run(string profileId) => Set(catalog.Read().FirstOrDefault(entry => string.Equals(entry.Id, profileId, StringComparison.OrdinalIgnoreCase)));

	public void Stop() => Set(null);

	private void Set(ProfileEntry? entry)
	{
		Interlocked.Increment(ref _Starts);
		_Current = entry;
		Changed?.Invoke();
	}
}
