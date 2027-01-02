using System.Collections.Concurrent;
using SharpSticks.InputSynthesis;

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
	public ImmutableArray<ProfileEntry> Paused { get; private set; } = [];

	/// <summary>Whether the button that pauses the running profile is on. Null: never.</summary>
	public Func<bool>? HasPauseButtonOn { get; init; }

	public bool IsPausedByButton => _Current is not null && HasPauseButtonOn?.Invoke() == true;

	/// <summary>Why no profile starts, as its process says it. Null if they do.</summary>
	public Func<ProfileEntry, RunObstacle?>? WhyNot { get; init; }

	private RunObstacle? _Obstacle;

	public RunObstacle? ObstacleOf(ProfileEntry entry) => _Obstacle;

	public event Action<ProfileEntry, string>? Failed;

	event Action<ProfileEntry, string>? IProfileRuns.StateLost
	{
		add { }
		remove { }
	}

	public Task<string?> PauseAndSwitchToAsync(ProfileEntry entry, RunSteering steering)
	{
		if (_Current is { } current && current.Path != entry.Path)
		{
			Paused = [current, ..Paused];
		}

		_ = SwitchToAsync(entry, steering);
		return Task.FromResult<string?>(null);
	}

	public Task StopAsync(ProfileEntry entry)
	{
		if (_Current?.Path == entry.Path)
		{
			return StopAsync();
		}

		Paused = Paused.RemoveAll(paused => paused.Path == entry.Path);
		Changed?.Invoke();
		return Task.CompletedTask;
	}

	public Task<string?> SwitchToAsync(ProfileEntry entry, RunSteering steering)
	{
		if (WhyNot?.Invoke(entry) is { } why)
		{
			_Obstacle = why;
			Set(null);
			Failed?.Invoke(entry, why.ToText());
			return Task.FromResult<string?>(null);
		}

		Steering = steering;
		Paused = Paused.RemoveAll(paused => paused.Path == entry.Path);
		Set(entry);
		return Task.FromResult<string?>(null);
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

	private readonly ConcurrentDictionary<string, int> _Starts = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>As <see cref="ProfileSupervisor.StartsOf"/>.</summary>
	public int StartsOf(string path) => _Starts.GetValueOrDefault(path);

	private void NoteStart(ProfileEntry entry) => _Starts.AddOrUpdate(entry.Path, 1, static (_, count) => count + 1);

	public bool RestartIfRunning(string profileId)
	{
		if (((ImmutableArray<ProfileEntry?>)[_Current, ..Paused]).FirstOrDefault(entry => string.Equals(entry?.Id, profileId, StringComparison.OrdinalIgnoreCase)) is not { } applied)
		{
			return false;
		}

		NoteStart(applied);
		return true;
	}

	public bool Tune(string profileId, string curve, IReadOnlyDictionary<string, double> values) =>
		string.Equals(_Current?.Id, profileId, StringComparison.OrdinalIgnoreCase);

	public bool Test(string profileId, OutputTest? test) => string.Equals(_Current?.Id, profileId, StringComparison.OrdinalIgnoreCase);
	public bool Send(string profileId, OutputSend? send) => string.Equals(_Current?.Id, profileId, StringComparison.OrdinalIgnoreCase);

	public void Run(string profileId) => Set(catalog.Read().FirstOrDefault(entry => string.Equals(entry.Id, profileId, StringComparison.OrdinalIgnoreCase)));

	public void Stop() => Set(null);

	private void Set(ProfileEntry? entry)
	{
		if (entry is not null)
		{
			NoteStart(entry);
		}

		_Current = entry;
		Changed?.Invoke();
	}
}
