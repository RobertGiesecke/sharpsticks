namespace SharpSticks.App;

/// <summary>
/// Pretends to run a profile, for the values of <see cref="SimulatedTelemetry"/>: the editor then holds edits back
/// until Apply, and can start and stop it. No process is started and no device is touched. At first, the first profile of the
/// list runs.
/// </summary>
internal sealed class SimulatedRun(ProfileCatalog catalog) : IProfileControl, IProfileStatus
{
	private volatile ProfileEntry? _Current = catalog.Read().FirstOrDefault(static entry => entry is { IsReadable: true, Id: not null });

	public ProfileEntry? Current => _Current;

	public event Action? Changed;

	public bool RestartIfRunning(string profileId) => string.Equals(_Current?.Id, profileId, StringComparison.OrdinalIgnoreCase);

	public void Run(string profileId) => Set(catalog.Read().FirstOrDefault(entry => string.Equals(entry.Id, profileId, StringComparison.OrdinalIgnoreCase)));

	public void Stop() => Set(null);

	private void Set(ProfileEntry? entry)
	{
		_Current = entry;
		Changed?.Invoke();
	}
}
