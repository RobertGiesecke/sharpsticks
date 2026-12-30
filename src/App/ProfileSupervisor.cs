using System.Collections.Immutable;
using System.Text;
using SharpSticks.InputSynthesis;
// Also global usings of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Runs one profile at a time, each in its own process: a crash or hang in a profile doesn't take the
/// tray with it, and the process-wide device registries start empty. Next to it, more processes may watch
/// profiles that don't run, see <see cref="ProfileWatcher"/>. Those are never <see cref="Current"/>.
/// </summary>
/// <param name="launch">Starts a process.</param>
/// <param name="synthesizer">Releases keys that a killed profile may have left down. Null if the system does that.</param>
/// <param name="hosts">Gives the program for a profile with custom code. Without it, such a profile can't run.</param>
internal sealed class ProfileSupervisor(Func<RunnerCommand, IRunnerProcess> launch, IInputSynthesizer? synthesizer, IProfileHosts? hosts = null)
	: IAsyncDisposable, IProfileStatus, IProfileRuns, IRunningDevices
{
	/// <summary>What the profile that runs says about its devices: its id and a message for the editor.</summary>
	public event Action<string, string>? Reported;

	public bool IsRunning(string profileId) => _Current is { Started.IsCompletedSuccessfully: true, Ended.IsCompleted: false } current
		&& string.Equals(current.Entry.Id, profileId, StringComparison.OrdinalIgnoreCase);

	public void Assign(string profileId, string alias, Guid instanceGuid)
	{
		if (_Current is { } current && string.Equals(current.Entry.Id, profileId, StringComparison.OrdinalIgnoreCase))
		{
			current.Assign(alias, instanceGuid);
		}
	}

	/// <summary>Opening devices takes a moment. After this, the profile is considered stuck.</summary>
	private static readonly TimeSpan _StartTimeout = TimeSpan.FromSeconds(15);

	private static readonly TimeSpan _StopTimeout = TimeSpan.FromSeconds(3);

	/// <summary>How long a running profile may take to give its outputs to the process that replaces it. It does that between two frames.</summary>
	private static readonly TimeSpan _ReleaseTimeout = TimeSpan.FromSeconds(2);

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

	private int _Starts;

	/// <summary>How many profiles were started. One that is applied is started again.</summary>
	public int Starts => Volatile.Read(ref _Starts);

	/// <summary><see cref="Current"/> or <see cref="Running"/> has changed. Raised on any thread.</summary>
	public event Action? Changed;

	/// <summary>A profile didn't start or ended by itself. Raised on any thread.</summary>
	public event Action<ProfileEntry, string>? Failed;

	/// <summary>
	/// Gives the editors live values: of the profile that runs, and of those that they show and that don't.
	/// Called once, before a profile is started.
	/// </summary>
	/// <param name="telemetry">Gets the values.</param>
	/// <param name="find">The file of a profile or of one of its branches, by <see cref="WatchKey"/>.</param>
	public void ReportTo(TelemetryHub telemetry, Func<string, ProfileEntry?> find)
	{
		_Telemetry = telemetry;
		_Watcher = new(telemetry, key => find(key) is { } entry ? StartWatcher(key, entry, () => find(key)) : WatchObstacleKind.Missing) { Linger = WatchLinger };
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
			if (_WaitingForHost.RemoveWhere(key => string.Equals(WatchKey.Split(key).ProfileId, report.ProfileId, StringComparison.OrdinalIgnoreCase)) == 0)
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
			if (_Current is { StopRequested: false } current && IsSameFile(current.Entry, entry))
			{
				if (current.FixedPart == FixedPart(entry, profile, host))
				{
					current.Reload();
					if (current.Steering != steering)
					{
						current.Steer(steering);
					}

					return;
				}

				// Its process can't go on with the file, but the outputs are the same: the next process takes them as they are.
				if (current.OutputsPart == OutputsPart(profile)
				    && await ReplaceAsync(current, entry, profile, host, steering).ConfigureAwait(false))
				{
					return;
				}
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

	/// <summary>
	/// Starts another process for the profile that runs, and gives it the output devices as they are: the running one
	/// releases its keys and mouse buttons, says where it is and gives the devices up, and the new one opens them without
	/// resetting them. If the new one doesn't get to run, the old one takes them back and goes on.
	/// </summary>
	/// <returns>False if the running one didn't give anything up. It runs as before then.</returns>
	//TODO: start the new process first and let it open its inputs before the old one gives the outputs up, as the design
	// has it. Now nobody writes the outputs while the new process starts, and a device that is missing shows only then.
	private async Task<bool> ReplaceAsync(RunningProfile current, ProfileEntry entry, LoadedProfile profile, ProfileHost host, RunSteering steering)
	{
		if (await current.ReleaseAsync(_ReleaseTimeout).ConfigureAwait(false) is not { } handover)
		{
			return false;
		}

		RunningProfile next;
		try
		{
			next = Launch(entry, profile, host, isWatch: false, claim: null, steering, handover);
			next.FixedPart = FixedPart(entry, profile, host);
			next.OutputsPart = OutputsPart(profile);
			next.ReloadFailed = text => Failed?.Invoke(entry, text);
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			current.Reclaim();
			Failed?.Invoke(entry, exception.Message);
			return true;
		}

		// Says why, if it ends without getting to run.
		Interlocked.Increment(ref _Starts);
		hosts?.NoteRun(profile.Document.Id, host, ProgramRun.Starting);
		next.OnRunning = () => hosts?.NoteRun(profile.Document.Id, host, ProgramRun.Works);
		_ = WatchAsync(next, profile.Document.Id, host);
		if (await Task.WhenAny(next.Started, Task.Delay(_StartTimeout)).ConfigureAwait(false) != next.Started)
		{
			next.FailureText = "The profile did not start in time.";
			await next.EndAsync(TimeSpan.Zero).ConfigureAwait(false);
		}

		if (!next.HasRun || next.Ended.IsCompleted)
		{
			current.Reclaim();
			return true;
		}

		// The profile is still the one that runs, so it isn't watched in between.
		next.TakeClaimOf(current);
		_Current = next;
		current.StopRequested = true;
		await current.EndAsync(_StopTimeout).ConfigureAwait(false);
		Changed?.Invoke();
		return true;
	}

	/// <summary>Gives a curve of the profile other numbers, if it is the one that runs. Its file stays as it is.</summary>
	/// <returns>Whether it runs.</returns>
	public bool Tune(ProfileEntry entry, CurveTune tune)
	{
		if (_Current is not { StopRequested: false } current || !IsSameFile(current.Entry, entry))
		{
			return false;
		}

		current.Tune(tune);
		return true;
	}

	private static bool IsSameFile(ProfileEntry one, ProfileEntry other) =>
		string.Equals(one.Path, other.Path, StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// Whether the profile runs and its process can go on with what the file says now, so that <see cref="SwitchToAsync(ProfileEntry,RunSteering)"/>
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

	private RunningProfile Launch(ProfileEntry entry, LoadedProfile profile, ProfileHost host, bool isWatch, IDisposable? claim,
		RunSteering steering = default, string? handover = null, string? watchKey = null) =>
		new(entry, launch(new(entry.Path, isWatch) { DeviceFolder = entry.DeviceFolder, Host = host.Program, Steering = steering, Handover = handover }), PressableInputs.Of(profile.Document, host.Kinds),
			ask => _Telemetry?.Start(watchKey ?? profile.Document.Id, ask), claim) 
		{
			Steering = steering,
			// One that is only watched says nothing: the app looks at the devices itself then.
			ReportDevice = isWatch ? null : message => Reported?.Invoke(profile.Document.Id, message),
		};

	private async Task StartAsync(ProfileEntry entry, LoadedProfile profile, ProfileHost host, IDisposable? claim, RunSteering steering)
	{
		RunningProfile running;
		try
		{
			running = Launch(entry, profile, host, isWatch: false, claim, steering);
			running.FixedPart = FixedPart(entry, profile, host);
			running.OutputsPart = OutputsPart(profile);
			running.ReloadFailed = text => Failed?.Invoke(entry, text);
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			claim?.Dispose();
			Failed?.Invoke(entry, exception.Message);
			return;
		}

		Interlocked.Increment(ref _Starts);
		_Current = running;
		_Next = null;
		hosts?.NoteRun(profile.Document.Id, host, ProgramRun.Starting);
		running.OnRunning = () => hosts?.NoteRun(profile.Document.Id, host, ProgramRun.Works);
		Changed?.Invoke();
		_ = WatchAsync(running, profile.Document.Id, host);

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
	private async Task WatchAsync(RunningProfile running, string profileId, ProfileHost host)
	{
		await running.ReadToEndAsync().ConfigureAwait(false);
		hosts?.NoteRun(profileId, host, running.HasSpoken || running.StopRequested ? ProgramRun.Ended : ProgramRun.Broken);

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

	/// <summary>If the profile can't run, that is no failure to report: the editor lists the profile's problems.</summary>
	/// <param name="key">What the editors ask for.</param>
	/// <param name="entry">The file with that.</param>
	/// <param name="findAgain">Where it is when its file has changed.</param>
	private WatchStart StartWatcher(string key, ProfileEntry entry, Func<ProfileEntry?> findAgain)
	{
		RunningProfile watcher;
		try
		{
			if (ReadForWatcher(key, entry) is not var (profile, host))
			{
				return WatchObstacleKind.Code;
			}

			var fixedPart = FixedPart(entry, profile, host);
			watcher = Launch(entry, profile, host, isWatch: true, claim: null, watchKey: key);
			watcher.CanReload = () => findAgain() is { } now && ReadForWatcher(key, now) is var (next, nextHost) && FixedPart(now, next, nextHost) == fixedPart;
		}
		catch (ProfileException)
		{
			return WatchObstacleKind.Problems;
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			return new(null, new(WatchObstacleKind.Failed, exception.Message));
		}

		_ = FollowWatcherAsync(watcher);
		return new(watcher, null);
	}

	/// <summary>Null if its program isn't built yet.</summary>
	/// <exception cref="ProfileException">The profile can't run.</exception>
	private (LoadedProfile Profile, ProfileHost Host)? ReadForWatcher(string key, ProfileEntry entry)
	{
		var profile = LoadedProfile.Load(entry.Path, entry.DeviceFolder);
		if (HostForWatcher(key, profile) is not { } host)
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
			// A program with a version in it goes on with another state too, as long as that needs the same code.
			host.Code?.ToString(),
			entry.Path,
			..DeviceMatching.Declare(profile.Devices, deviceIds, DeviceMatching.CurrentPlatform)
				.Select(static device => $"{device.DeviceId} {device.Identity.ProductGuid} {device.Identity.InstanceGuid} {device.Identity.ProductName}"),
			OutputsPart(profile),
		]);
	}

	/// <summary>The output devices as the profile declares them. With the same ones, another process can take them as they are.</summary>
	private static string OutputsPart(LoadedProfile profile) => string.Join('\n',
		(profile.Document.Outputs?.Values ?? []).Select(static output => $"output {output.DeviceId} {output.ButtonCount} {string.Join(' ', output.Axes ?? [])}"));

	/// <summary>Null while it is being built: a start for real waits for the watcher, so this can't wait. See <see cref="WatchBuilt"/>.</summary>
	private ProfileHost? HostForWatcher(string key, LoadedProfile profile)
	{
		if (hosts is null)
		{
			return ProfileHost.Own;
		}

		// Noted before asking, because the build may end before this goes on.
		lock (_WaitingForHost)
		{
			_WaitingForHost.Add(key);
		}

		var host = hosts.TryGet(profile);
		if (host is not null)
		{
			lock (_WaitingForHost)
			{
				_WaitingForHost.Remove(key);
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
			watcher.FailureText = "The process that reads them did not start in time.";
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

		/// <summary>Called once the profile runs, and always before its end is noticed.</summary>
		public Action? OnRunning { get; set; }

		/// <summary>It has said how it does, also if that was why it can't run.</summary>
		public bool HasSpoken { get; private set; }

		/// <summary>It got as far as running, at least once.</summary>
		public bool HasRun => _HasRun;

		private volatile bool _HasRun;
		private IDisposable? _Claim = claim;

		/// <summary>Completes with what the process hands over when it has given its outputs up, or with null at its end.</summary>
		private volatile TaskCompletionSource<string?>? _Released;

		/// <summary>Asks the process for its output devices, for the one that replaces it.</summary>
		/// <returns>What it hands over. Null if it didn't answer in time or has ended.</returns>
		public async Task<string?> ReleaseAsync(TimeSpan patience)
		{
			var released = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
			_Released = released;
			if (_Ended.Task.IsCompleted || !_HasRun)
			{
				return null;
			}

			_Input.Release();
			var first = await Task.WhenAny(released.Task, _Ended.Task, Task.Delay(patience)).ConfigureAwait(false);
			return first == released.Task ? await released.Task.ConfigureAwait(false) : null;
		}

		/// <summary>The process that was to replace this one doesn't run: this one takes its outputs back and goes on.</summary>
		public void Reclaim() => _Input.Reclaim();

		/// <summary>The other process ends, and this one is the profile from now on.</summary>
		public void TakeClaimOf(RunningProfile other) => _Claim = Interlocked.Exchange(ref other._Claim, null);

		/// <summary>The process said goodbye, or never got to pressing anything.</summary>
		public bool ReleasedEverything { get; private set; } = true;

		public async Task ReadToEndAsync()
		{
			var errors = ReadErrorsAsync();
			// A thread of its own that waits in the read: many live values a second come this way, and waiting for them
			// with await makes garbage each time.
			await Task.Factory.StartNew(ReadFrames, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
			_Telemetry?.Dispose();
			var errorText = await errors.ConfigureAwait(false);
			await process.WaitForExitAsync().ConfigureAwait(false);
			FailureText ??= errorText.Length > 0 ? errorText : null;
		}

		private void ReadFrames()
		{
			var frames = new RunnerFrameReader(process.Frames);
			while (frames.TryRead(out var kind, out var content))
			{
				switch (kind)
				{
					case RunnerFrameKind.Live:
						_Telemetry?.Publish(content);
						break;
					case RunnerFrameKind.Event:
						// Not with the live values: every page is told, whether it shows values or not.
						ReportDevice?.Invoke(Encoding.UTF8.GetString(content));
						break;
					case RunnerFrameKind.Status when RunnerMessage.FromContent(content) is { } message:
						HasSpoken = true;
						Follow(message);
						break;
				}
			}
		}

		private void Follow(RunnerMessage message)
		{
			switch (message)
			{
				case { Status: RunnerStatus.Released }:
					ReleasedEverything = true;
					lock (_TelemetryGate)
					{
						// Until it runs again, if it ever does: the process that replaces it reports under the same name.
						_Telemetry?.Dispose();
						_Telemetry = null;
					}

					_Released?.TrySetResult(message.Text ?? "{}");
					break;
				case { Status: RunnerStatus.Running }:
					ReleasedEverything = false;
					OnRunning?.Invoke();
					_HasRun = true;
					_Started.TrySetResult();
					lock (_TelemetryGate)
					{
						_Telemetry = startTelemetry(_Input.Watch);
					}

					break;
				case { Status: RunnerStatus.ReloadFailed, Text: var text }:
					ReloadFailed?.Invoke(text ?? "The profile could not take its new state.");
					break;
				case { Status: RunnerStatus.Failed, Text: var text }:
					ReleasedEverything = true;
					FailureText ??= text;
					break;
				case { Status: RunnerStatus.Stopped }:
					ReleasedEverything = true;
					break;
			}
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

		/// <summary>Gets what the process says about its devices.</summary>
		public Action<string>? ReportDevice { get; init; }

		public void Assign(string alias, Guid instanceGuid) => _Input.Assign(alias, instanceGuid);

		/// <summary>Whether this process can go on with what the profile's file says now.</summary>
		public Func<bool>? CanReload { get; set; }

		/// <summary>See <see cref="ProfileSupervisor.FixedPart"/>. Null for a watcher, which has <see cref="CanReload"/>.</summary>
		public string? FixedPart { get; set; }

		/// <summary>See <see cref="ProfileSupervisor.OutputsPart"/>. Null for a watcher.</summary>
		public string? OutputsPart { get; set; }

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

		public void Tune(CurveTune tune) => _Input.Tune(tune);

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

			_Claim?.Dispose();
		}
	}
}
