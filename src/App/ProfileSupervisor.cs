namespace SharpSticks.App;

/// <summary>
/// Runs one profile at a time, each in its own process: a crash or hang in a profile doesn't take the
/// tray with it, and the process-wide device registries start empty.
/// </summary>
/// <param name="executable">This program, which runs a profile when asked to.</param>
/// <param name="synthesizer">Releases keys that a killed profile may have left down. Null if the system does that.</param>
internal sealed class ProfileSupervisor(string executable, IInputSynthesizer? synthesizer) : IAsyncDisposable
{
	/// <summary>Opening devices takes a moment. After this, the profile is considered stuck.</summary>
	private static readonly TimeSpan _StartTimeout = TimeSpan.FromSeconds(15);

	private static readonly TimeSpan _StopTimeout = TimeSpan.FromSeconds(3);

	private readonly SemaphoreSlim _Gate = new(1, 1);
	private volatile RunningProfile? _Current;

	/// <summary>The profile that is running or starting.</summary>
	public ProfileEntry? Current => _Current?.Entry;

	/// <summary><see cref="Current"/> has changed. Raised on any thread.</summary>
	public event Action? Changed;

	/// <summary>A profile didn't start or ended by itself. Raised on any thread.</summary>
	public event Action<ProfileEntry, string>? Failed;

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

			// First the old one ends: only one process can own an output device.
			await StopCurrentAsync().ConfigureAwait(false);
			await StartAsync(entry, profile).ConfigureAwait(false);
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

	public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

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

	private async Task StartAsync(ProfileEntry entry, LoadedProfile profile)
	{
		Process process;
		try
		{
			process = Process.Start(new ProcessStartInfo(executable, ["run", entry.Path, ProfileRunner.SupervisedOption])
			{
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				CreateNoWindow = true,
			})!;
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			Failed?.Invoke(entry, exception.Message);
			return;
		}

		var running = new RunningProfile(entry, process, PressableInputs.Of(profile.Document));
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

		running.Dispose();
	}

	private sealed class RunningProfile(ProfileEntry entry, Process process, PressableInputs inputs) : IDisposable
	{
		private const int ErrorLinesToKeep = 5;

		private readonly TaskCompletionSource _Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly TaskCompletionSource _Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly Lock _ProcessLock = new();
		private bool _Disposed;

		public ProfileEntry Entry => entry;
		public PressableInputs Inputs => inputs;

		/// <summary>Completes when the profile runs, and also when it has ended without getting there.</summary>
		public Task Started => _Started.Task;

		public volatile bool StopRequested;
		public string? FailureText { get; set; }

		/// <summary>The process said goodbye, or never got to pressing anything.</summary>
		public bool ReleasedEverything { get; private set; } = true;

		public async Task ReadToEndAsync()
		{
			var errors = ReadErrorsAsync();
			while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
			{
				switch (RunnerMessage.FromLine(line))
				{
					case { Status: RunnerStatus.Running }:
						ReleasedEverything = false;
						_Started.TrySetResult();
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

			var errorText = await errors.ConfigureAwait(false);
			await process.WaitForExitAsync().ConfigureAwait(false);
			FailureText ??= errorText.Length > 0 ? errorText : null;
		}

		private async Task<string> ReadErrorsAsync()
		{
			var lines = new Queue<string>();
			while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
			{
				if (lines.Count == ErrorLinesToKeep)
				{
					lines.Dequeue();
				}

				lines.Enqueue(line);
			}

			return string.Join(Environment.NewLine, lines);
		}

		/// <summary>Asks the process to stop, kills it after <paramref name="patience"/>, and waits for its end.</summary>
		public async Task EndAsync(TimeSpan patience)
		{
			OnProcess(static process =>
			{
				process.StandardInput.WriteLine(RunnerMessage.StopCommand);
				process.StandardInput.Close();
			});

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

		private void OnProcess(Action<Process> action)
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
		}
	}
}
