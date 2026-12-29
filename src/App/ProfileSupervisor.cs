using System.Collections.Immutable;
using SharpSticks.InputSynthesis;
// Also global usings of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Runs one profile at a time, each in its own process: a crash or hang in a profile doesn't take the
/// tray with it, and the process-wide device registries start empty. Next to it, one more process may watch
/// a profile that doesn't run, see <see cref="ProfileWatcher"/>. That one is never <see cref="Current"/>.
/// </summary>
/// <param name="launch">Starts a process.</param>
/// <param name="synthesizer">Releases keys that a killed profile may have left down. Null if the system does that.</param>
/// <param name="hosts">Gives the program for a profile with custom code. Without it, such a profile can't run.</param>
internal sealed class ProfileSupervisor(Func<RunnerCommand, IRunnerProcess> launch, IInputSynthesizer? synthesizer, IProfileHosts? hosts = null)
	: IAsyncDisposable, IProfileStatus, IProfileRuns
{
	/// <summary>Opening devices takes a moment. After this, the profile is considered stuck.</summary>
	private static readonly TimeSpan _StartTimeout = TimeSpan.FromSeconds(15);

	private static readonly TimeSpan _StopTimeout = TimeSpan.FromSeconds(3);

	/// <summary>Shorter, because a watcher holds nothing down that it would have to release.</summary>
	private static readonly TimeSpan _WatchStopTimeout = TimeSpan.FromSeconds(1);

	private readonly SemaphoreSlim _Gate = new(1, 1);
	private volatile RunningProfile? _Current;
	private TelemetryHub? _Telemetry;
	private ProfileWatcher? _Watcher;

	/// <summary>Counts the starts and stops that were asked for.</summary>
	private int _LastRequest;

	/// <summary>The profiles that an editor watches as soon as their program is built.</summary>
	private readonly HashSet<string> _WaitingForHost = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>The profile that is running or starting.</summary>
	public ProfileEntry? Current => _Current?.Entry;

	private volatile ProfileEntry? _Next;

	/// <summary>
	/// As <see cref="Current"/>, but also the one that is about to start while the old process ends. For the editor, a profile
	/// that starts again with an Apply has never stopped.
	/// </summary>
	public ProfileEntry? Running => _Current?.Entry ?? _Next;

	/// <summary><see cref="Current"/> or <see cref="Running"/> has changed. Raised on any thread.</summary>
	public event Action? Changed;

	/// <summary>A profile didn't start or ended by itself. Raised on any thread.</summary>
	public event Action<ProfileEntry, string>? Failed;

	/// <summary>
	/// Gives the editors live values: of the profile that runs, and of one that they show and that doesn't.
	/// Called once, before a profile is started.
	/// </summary>
	/// <param name="telemetry">Gets the values.</param>
	/// <param name="find">The file of a profile id.</param>
	public void ReportTo(TelemetryHub telemetry, Func<string, ProfileEntry?> find)
	{
		_Telemetry = telemetry;
		_Watcher = new(telemetry, profileId => find(profileId) is { } entry ? StartWatcher(entry, () => find(profileId)) : null) { Linger = WatchLinger };
		if (hosts is not null)
		{
			hosts.Changed += WatchBuilt;
		}
	}

	private void WatchBuilt(CustomBuildReport report)
	{
		if (report.State.Status != CustomBuildStatus.Ok)
		{
			return;
		}

		lock (_WaitingForHost)
		{
			// A watcher that runs goes on: saving code changes nothing before an Apply.
			if (!_WaitingForHost.Remove(report.ProfileId))
			{
				return;
			}
		}

		RestartWatcher(report.ProfileId);
	}

	/// <summary>See <see cref="ProfileWatcher.Linger"/>.</summary>
	internal TimeSpan WatchLinger { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>
	/// Stops the running profile and starts another one. A profile with errors is refused before
	/// the running one is touched. The same goes for one whose custom code can't be built.
	/// </summary>
	public Task SwitchToAsync(ProfileEntry entry) => SwitchToAsync(entry, _Current?.Entry.Path == entry.Path ? Steering : default);

	/// <summary>How the running profile was told to run last. Nothing special if none runs.</summary>
	public RunSteering Steering => _Current?.Steering ?? default;

	/// <summary>Pauses the running profile or lets it go on, and holds its keys back or not. It keeps its process either way.</summary>
	public void Steer(RunSteering steering) => _Current?.Steer(steering);

	/// <inheritdoc cref="SwitchToAsync(ProfileEntry)"/>
	/// <param name="entry">The profile.</param>
	/// <param name="steering">How it starts.</param>
	public async Task SwitchToAsync(ProfileEntry entry, RunSteering steering)
	{
		var request = Interlocked.Increment(ref _LastRequest);
		if (await BuildFirstAsync(entry, request).ConfigureAwait(false) is not { } host)
		{
			return;
		}

		await _Gate.WaitAsync().ConfigureAwait(false);
		try
		{
			LoadedProfile profile;
			try
			{
				profile = LoadedProfile.Load(entry.Path);
				ThrowOnErrors(profile, host.Kinds);
			}
			catch (ProfileException exception)
			{
				Failed?.Invoke(entry, exception.Message);
				return;
			}

			// The same profile again, as after an Apply: its process builds the new state next to the running one and lets
			// it take over the outputs, so nothing is released in between.
			if (_Current is { StopRequested: false } current && IsSameFile(current.Entry, entry)
			    && current.FixedPart == FixedPart(entry, profile, host))
			{
				current.Reload();
				if (current.Steering != steering)
				{
					current.Steer(steering);
				}

				return;
			}

			// Before the old one ends: if it is the same profile, it would be watched until it is back.
			var claim = _Watcher is { } watcher ? await watcher.ClaimAsync(profile.Document.Id).ConfigureAwait(false) : null;

			// First the old one ends: only one process can own an output device.
			_Next = entry;
			await StopCurrentAsync().ConfigureAwait(false);
			await StartAsync(entry, profile, host, claim, steering).ConfigureAwait(false);
		}
		finally
		{
			if (_Next is not null)
			{
				// It has no process, so nothing else says that it doesn't run.
				_Next = null;
				Changed?.Invoke();
			}

			_Gate.Release();
		}
	}

	private static bool IsSameFile(ProfileEntry one, ProfileEntry other) =>
		string.Equals(one.Path, other.Path, StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// Whether the profile runs and its process can go on with what the file says now, so that <see cref="SwitchToAsync"/>
	/// lets go of no output. False also while its program is still being built.
	/// </summary>
	public bool CanTakeOver(ProfileEntry entry)
	{
		if (_Current is not { StopRequested: false } current || !IsSameFile(current.Entry, entry))
		{
			return false;
		}

		try
		{
			var profile = LoadedProfile.Load(entry.Path);
			var host = hosts is null ? ProfileHost.Own : hosts.TryGet(profile);
			return host is not null && current.FixedPart == FixedPart(entry, profile, host);
		}
		catch (ProfileException)
		{
			return false;
		}
	}

	/// <summary>
	/// The program for a profile. A first build takes a while, in which the running profile goes on and can
	/// be stopped. Null if there is none, or if something else was started or stopped in the meantime.
	/// </summary>
	private async Task<ProfileHost?> BuildFirstAsync(ProfileEntry entry, int request)
	{
		if (hosts is null)
		{
			return ProfileHost.Own;
		}

		var hasWaited = false;
		try
		{
			var building = hosts.GetAsync(LoadedProfile.Load(entry.Path));
			hasWaited = !building.IsCompleted;
			var host = await building.ConfigureAwait(false);
			return IsOutdated() ? null : host;
		}
		catch (ProfileException exception)
		{
			if (!IsOutdated())
			{
				Failed?.Invoke(entry, exception.Message);
			}

			return null;
		}

		bool IsOutdated() => hasWaited && Volatile.Read(ref _LastRequest) != request;
	}

	public async Task StopAsync()
	{
		Interlocked.Increment(ref _LastRequest);
		await _Gate.WaitAsync().ConfigureAwait(false);
		try
		{
			await StopCurrentAsync().ConfigureAwait(false);
		}
		finally
		{
			_Gate.Release();
		}
	}

	/// <summary>
	/// The file of a profile that doesn't run was replaced. If an editor watches it, it sees the new one from now on. The
	/// process that watches it goes on if it can, see <see cref="FixedPart"/>.
	/// </summary>
	public void RestartWatcher(string profileId) => _Watcher?.Restart(profileId);

	public async ValueTask DisposeAsync()
	{
		if (_Watcher is { } watcher)
		{
			if (hosts is not null)
			{
				hosts.Changed -= WatchBuilt;
			}

			await watcher.DisposeAsync().ConfigureAwait(false);
		}

		await StopAsync().ConfigureAwait(false);
	}

	private static void ThrowOnErrors(LoadedProfile profile, CustomKinds kinds)
	{
		ImmutableArray<ProfileProblem> errors =
		[
			..ProfileValidator.Validate(profile, kinds).Where(static problem => problem.Severity == ProblemSeverity.Error),
		];
		if (!errors.IsEmpty)
		{
			throw new ProfileException(errors);
		}
	}

	private RunningProfile Launch(ProfileEntry entry, LoadedProfile profile, ProfileHost host, bool isWatch, IDisposable? claim, RunSteering steering = default) =>
		new(entry, launch(new(entry.Path, isWatch) { Host = host.Program, Steering = steering }), PressableInputs.Of(profile.Document, host.Kinds),
			ask => _Telemetry?.Start(profile.Document.Id, ask), claim) { Steering = steering };

	private async Task StartAsync(ProfileEntry entry, LoadedProfile profile, ProfileHost host, IDisposable? claim, RunSteering steering)
	{
		RunningProfile running;
		try
		{
			running = Launch(entry, profile, host, isWatch: false, claim, steering);
			running.FixedPart = FixedPart(entry, profile, host);
			running.ReloadFailed = text => Failed?.Invoke(entry, text);
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			claim?.Dispose();
			Failed?.Invoke(entry, exception.Message);
			return;
		}

		_Current = running;
		_Next = null;
		Changed?.Invoke();
		_ = WatchAsync(running);

		if (await Task.WhenAny(running.Started, Task.Delay(_StartTimeout)).ConfigureAwait(false) != running.Started)
		{
			running.FailureText = "The profile did not start in time.";
			await running.EndAsync(TimeSpan.Zero).ConfigureAwait(false);
		}
	}

	private async Task StopCurrentAsync()
	{
		if (_Current is not { } running)
		{
			return;
		}

		running.StopRequested = true;
		await running.EndAsync(_StopTimeout).ConfigureAwait(false);
	}

	/// <summary>Follows a process to its end, whoever ends it.</summary>
	private async Task WatchAsync(RunningProfile running)
	{
		await running.ReadToEndAsync().ConfigureAwait(false);

		if (!running.ReleasedEverything && synthesizer is not null)
		{
			running.Inputs.Release(synthesizer);
		}

		Interlocked.CompareExchange(ref _Current, null, running);
		running.SetEnded();
		Changed?.Invoke();
		if (!running.StopRequested)
		{
			Failed?.Invoke(running.Entry, running.FailureText ?? "The profile ended unexpectedly.");
		}

		// Last, so that the editors know that it has stopped before they get values of a watcher.
		running.Dispose();
	}

	/// <summary>Null if the profile can't run. That is no failure to report: the editor lists the profile's problems.</summary>
	/// <param name="entry">The profile.</param>
	/// <param name="findAgain">Where it is when its file has changed.</param>
	private RunningProfile? StartWatcher(ProfileEntry entry, Func<ProfileEntry?> findAgain)
	{
		RunningProfile watcher;
		try
		{
			if (ReadForWatcher(entry) is not var (profile, host))
			{
				return null;
			}

			var fixedPart = FixedPart(entry, profile, host);
			watcher = Launch(entry, profile, host, isWatch: true, claim: null);
			watcher.CanReload = () => findAgain() is { } now && ReadForWatcher(now) is var (next, nextHost) && FixedPart(now, next, nextHost) == fixedPart;
		}
		catch (Exception exception) when (exception is ProfileException or System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			return null;
		}

		_ = FollowWatcherAsync(watcher);
		return watcher;
	}

	/// <summary>Null if its program isn't built yet.</summary>
	/// <exception cref="ProfileException">The profile can't run.</exception>
	private (LoadedProfile Profile, ProfileHost Host)? ReadForWatcher(ProfileEntry entry)
	{
		var profile = LoadedProfile.Load(entry.Path);
		if (HostForWatcher(profile) is not { } host)
		{
			return null;
		}

		ThrowOnErrors(profile, host.Kinds);
		return (profile, host);
	}

	/// <summary>
	/// What a process can't change anymore: its program, its file, and the devices that it has declared, because the registries
	/// for them are process-wide. Everything else, also how the axes are read, it can take from the file again.
	/// </summary>
	private static string FixedPart(ProfileEntry entry, LoadedProfile profile, ProfileHost host)
	{
		var deviceIds = DeviceMatching.AssignIds(profile.Devices, DeviceMatching.CurrentPlatform);
		return string.Join('\n',
		[
			host.Program?.ToString(),
			entry.Path,
			..DeviceMatching.Declare(profile.Devices, deviceIds, DeviceMatching.CurrentPlatform)
				.Select(static device => $"{device.DeviceId} {device.Identity.ProductGuid} {device.Identity.InstanceGuid} {device.Identity.ProductName}"),
			..(profile.Document.Outputs?.Values ?? []).Select(static output => $"output {output.DeviceId} {output.ButtonCount} {string.Join(' ', output.Axes ?? [])}"),
		]);
	}

	/// <summary>Null while it is being built: a start for real waits for the watcher, so this can't wait. See <see cref="WatchBuilt"/>.</summary>
	private ProfileHost? HostForWatcher(LoadedProfile profile)
	{
		if (hosts is null)
		{
			return ProfileHost.Own;
		}

		// Noted before asking, because the build may end before this goes on.
		lock (_WaitingForHost)
		{
			_WaitingForHost.Add(profile.Document.Id);
		}

		var host = hosts.TryGet(profile);
		if (host is not null)
		{
			lock (_WaitingForHost)
			{
				_WaitingForHost.Remove(profile.Document.Id);
			}
		}

		return host;
	}

	// Its status changes nothing for anybody else, and there is nothing it could have left pressed.
	private static async Task FollowWatcherAsync(RunningProfile watcher)
	{
		var reading = watcher.ReadToEndAsync();
		if (await Task.WhenAny(reading, watcher.Started, Task.Delay(_StartTimeout)).ConfigureAwait(false) is var first
		    && first != reading && first != watcher.Started)
		{
			_ = watcher.EndAsync(TimeSpan.Zero);
		}

		await reading.ConfigureAwait(false);
		watcher.SetEnded();
		watcher.Dispose();
	}

	/// <param name="entry">Which one.</param>
	/// <param name="process">Its process.</param>
	/// <param name="inputs">What it can press.</param>
	/// <param name="startTelemetry">Connects the editors once it runs. Gets the way to send it a line.</param>
	/// <param name="claim">Keeps it from being watched while it runs.</param>
	private sealed class RunningProfile(ProfileEntry entry, IRunnerProcess process, PressableInputs inputs,
		Func<Action<string>, TelemetryHub.RunningProfile?> startTelemetry, IDisposable? claim) : IWatchProcess, IDisposable
	{
		private const int ErrorLinesToKeep = 5;

		private readonly RunnerInput _Input = new(process.Input);

		/// <summary>So that a process that has just started isn't told to reload between its first question and the news of it.</summary>
		private readonly Lock _TelemetryGate = new();

		/// <summary>Null until it runs.</summary>
		private TelemetryHub.RunningProfile? _Telemetry;

		private readonly TaskCompletionSource _Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly TaskCompletionSource _Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly Lock _ProcessLock = new();
		private bool _Disposed;

		public ProfileEntry Entry => entry;
		public PressableInputs Inputs => inputs;

		/// <summary>Completes when the profile runs, and also when it has ended without getting there.</summary>
		public Task Started => _Started.Task;

		public Task Ended => _Ended.Task;

		public volatile bool StopRequested;
		public string? FailureText { get; set; }

		/// <summary>What it was told last.</summary>
		public RunSteering Steering { get; set; }

		public void Steer(RunSteering steering)
		{
			Steering = steering;
			_Input.Steer(steering);
		}

		/// <summary>The process said goodbye, or never got to pressing anything.</summary>
		public bool ReleasedEverything { get; private set; } = true;

		public async Task ReadToEndAsync()
		{
			var errors = ReadErrorsAsync();
			while (await process.Output.ReadLineAsync().ConfigureAwait(false) is { } line)
			{
				if (TelemetryWatch.IsForEditor(line))
				{
					_Telemetry?.Publish(line);
					continue;
				}

				switch (RunnerMessage.FromLine(line))
				{
					case { Status: RunnerStatus.Running }:
						ReleasedEverything = false;
						_Started.TrySetResult();
						lock (_TelemetryGate)
						{
							_Telemetry = startTelemetry(_Input.Watch);
						}

						break;
					case { Status: RunnerStatus.ReloadFailed } message:
						ReloadFailed?.Invoke(message.Text ?? "The profile could not take its new state.");
						break;
					case { Status: RunnerStatus.Failed } message:
						ReleasedEverything = true;
						FailureText ??= message.Text;
						break;
					case { Status: RunnerStatus.Stopped }:
						ReleasedEverything = true;
						break;
				}
			}

			_Telemetry?.Dispose();
			var errorText = await errors.ConfigureAwait(false);
			await process.WaitForExitAsync().ConfigureAwait(false);
			FailureText ??= errorText.Length > 0 ? errorText : null;
		}

		private async Task<string> ReadErrorsAsync()
		{
			var lines = new Queue<string>();
			while (await process.Errors.ReadLineAsync().ConfigureAwait(false) is { } line)
			{
				if (lines.Count == ErrorLinesToKeep)
				{
					lines.Dequeue();
				}

				lines.Enqueue(line);
			}

			return string.Join(Environment.NewLine, lines);
		}

		Task IWatchProcess.StopAsync() => EndAsync(_WatchStopTimeout);

		/// <summary>Whether this process can go on with what the profile's file says now.</summary>
		public Func<bool>? CanReload { get; set; }

		/// <summary>See <see cref="ProfileSupervisor.FixedPart"/>. Null for a watcher, which has <see cref="CanReload"/>.</summary>
		public string? FixedPart { get; set; }

		/// <summary>The process goes on as it was, because the new state of the file couldn't be built.</summary>
		public Action<string>? ReloadFailed { get; set; }

		public bool TryReload()
		{
			try
			{
				if (CanReload?.Invoke() != true)
				{
					return false;
				}
			}
			catch (ProfileException)
			{
				return false;
			}

			Reload();
			return true;
		}

		/// <summary>Tells the process that its file has changed.</summary>
		public void Reload()
		{
			lock (_TelemetryGate)
			{
				if (_Telemetry is { } telemetry)
				{
					telemetry.Renew(_Input.Reload);
				}
				else
				{
					// It hasn't been asked for anything yet, and will be for the new state then.
					_Input.Reload();
				}
			}
		}

		/// <summary>Asks the process to stop, kills it after <paramref name="patience"/>, and waits for its end.</summary>
		public async Task EndAsync(TimeSpan patience)
		{
			_Input.Stop();

			if (await Task.WhenAny(_Ended.Task, Task.Delay(patience)).ConfigureAwait(false) != _Ended.Task)
			{
				OnProcess(static process => process.Kill());
			}

			await _Ended.Task.ConfigureAwait(false);
		}

		public void SetEnded()
		{
			_Started.TrySetResult();
			_Ended.TrySetResult();
		}

		private void OnProcess(Action<IRunnerProcess> action)
		{
			lock (_ProcessLock)
			{
				if (_Disposed)
				{
					return;
				}

				try
				{
					action(process);
				}
				catch (Exception exception) when (exception is IOException or InvalidOperationException
					                                  or System.ComponentModel.Win32Exception)
				{
					// It ended just now.
				}
			}
		}

		public void Dispose()
		{
			lock (_ProcessLock)
			{
				_Disposed = true;
				process.Dispose();
			}

			claim?.Dispose();
		}
	}
}
