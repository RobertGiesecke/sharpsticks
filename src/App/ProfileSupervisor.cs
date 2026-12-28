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
internal sealed class ProfileSupervisor(Func<RunnerCommand, IRunnerProcess> launch, IInputSynthesizer? synthesizer)
	: IAsyncDisposable, IProfileStatus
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

	/// <summary>The profile that is running or starting.</summary>
	public ProfileEntry? Current => _Current?.Entry;

	/// <summary><see cref="Current"/> has changed. Raised on any thread.</summary>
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
		_Watcher = new(telemetry, profileId => find(profileId) is { } entry ? StartWatcher(entry) : null) { Linger = WatchLinger };
	}

	/// <summary>See <see cref="ProfileWatcher.Linger"/>.</summary>
	internal TimeSpan WatchLinger { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>
	/// Stops the running profile and starts another one. A profile with errors is refused before
	/// the running one is touched.
	/// </summary>
	public async Task SwitchToAsync(ProfileEntry entry)
	{
		await _Gate.WaitAsync().ConfigureAwait(false);
		try
		{
			LoadedProfile profile;
			try
			{
				profile = LoadedProfile.Load(entry.Path);
				ThrowOnErrors(profile);
			}
			catch (ProfileException exception)
			{
				Failed?.Invoke(entry, exception.Message);
				return;
			}

			// Before the old one ends: if it is the same profile, it would be watched until it is back.
			var claim = _Watcher is { } watcher ? await watcher.ClaimAsync(profile.Document.Id).ConfigureAwait(false) : null;

			// First the old one ends: only one process can own an output device.
			await StopCurrentAsync().ConfigureAwait(false);
			await StartAsync(entry, profile, claim).ConfigureAwait(false);
		}
		finally
		{
			_Gate.Release();
		}
	}

	public async Task StopAsync()
	{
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

	/// <summary>The file of a profile that doesn't run was replaced. If an editor watches it, it sees the new one from now on.</summary>
	public void RestartWatcher(string profileId) => _Watcher?.Restart(profileId);

	public async ValueTask DisposeAsync()
	{
		if (_Watcher is { } watcher)
		{
			await watcher.DisposeAsync().ConfigureAwait(false);
		}

		await StopAsync().ConfigureAwait(false);
	}

	private static void ThrowOnErrors(LoadedProfile profile)
	{
		ImmutableArray<ProfileProblem> errors =
		[
			..ProfileValidator.Validate(profile).Where(static problem => problem.Severity == ProblemSeverity.Error),
		];
		if (!errors.IsEmpty)
		{
			throw new ProfileException(errors);
		}
	}

	private RunningProfile Launch(ProfileEntry entry, LoadedProfile profile, bool isWatch, IDisposable? claim) =>
		new(entry, launch(new(entry.Path, isWatch)), PressableInputs.Of(profile.Document),
			ask => _Telemetry?.Start(profile.Document.Id, ask), claim);

	private async Task StartAsync(ProfileEntry entry, LoadedProfile profile, IDisposable? claim)
	{
		RunningProfile running;
		try
		{
			running = Launch(entry, profile, isWatch: false, claim);
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			claim?.Dispose();
			Failed?.Invoke(entry, exception.Message);
			return;
		}

		_Current = running;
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
	private RunningProfile? StartWatcher(ProfileEntry entry)
	{
		RunningProfile watcher;
		try
		{
			var profile = LoadedProfile.Load(entry.Path);
			ThrowOnErrors(profile);
			watcher = Launch(entry, profile, isWatch: true, claim: null);
		}
		catch (Exception exception) when (exception is ProfileException or System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			return null;
		}

		_ = FollowWatcherAsync(watcher);
		return watcher;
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

		/// <summary>The process said goodbye, or never got to pressing anything.</summary>
		public bool ReleasedEverything { get; private set; } = true;

		public async Task ReadToEndAsync()
		{
			var errors = ReadErrorsAsync();
			TelemetryHub.RunningProfile? telemetry = null;
			while (await process.Output.ReadLineAsync().ConfigureAwait(false) is { } line)
			{
				if (TelemetryWatch.IsForEditor(line))
				{
					telemetry?.Publish(line);
					continue;
				}

				switch (RunnerMessage.FromLine(line))
				{
					case { Status: RunnerStatus.Running }:
						ReleasedEverything = false;
						_Started.TrySetResult();
						telemetry = startTelemetry(_Input.Watch);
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

			telemetry?.Dispose();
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
