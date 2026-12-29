using System.Text;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>How a running profile talks to whoever started it.</summary>
internal interface IRunnerHost
{
	void Report(RunnerMessage message);
	IDisposable StopWhenAsked(CancellationTokenSource stop);

	/// <summary>
	/// Called before the profile runs, with the way to get its live values. Again for each state that takes over:
	/// then the values of the one before have ended.
	/// </summary>
	void OfferTelemetry(Func<TelemetrySink, TelemetryReporter> report);

	/// <summary>Completes when the profile's file may have changed. Only asked for a profile that is watched.</summary>
	Task ReloadAskedAsync(CancellationToken cancellation) => Task.Delay(Timeout.Infinite, cancellation);

	/// <summary>Called before the file is read. What was asked for until now is done with that.</summary>
	/// <returns>Whether there was anything.</returns>
	bool TakeReload() => false;

	/// <summary>How this host steers the profile. Null if it doesn't.</summary>
	ProfileRunOptions? Options => null;

	/// <summary>Called for each state of the profile before it runs, with the way to hold its keys and mouse actions back.</summary>
	void OfferHoldBack(Action<bool> holdBack)
	{
	}
}

/// <summary>
/// The profile's end of the pipes to <c>ProfileSupervisor</c>: status and messages for the editor go out,
/// <c>stop</c> and what the editor wants to see come in.
/// </summary>
internal sealed class SupervisedRunnerHost(TextReader commands, Stream output, RunSteering steering = default) : IRunnerHost, IDisposable
{
	private readonly PauseSwitch _Pause = new() { IsOn = steering.IsPaused };
	private readonly Lock _HoldGate = new();
	private bool _HoldsBack = steering.HoldsInputBack;
	private Action<bool>? _HoldBack;

	public ProfileRunOptions Options => new() { Pause = _Pause };

	public void OfferHoldBack(Action<bool> holdBack)
	{
		lock (_HoldGate)
		{
			_HoldBack = holdBack;
			holdBack(_HoldsBack);
		}
	}

	private void HoldBack(bool holdsBack)
	{
		lock (_HoldGate)
		{
			_HoldsBack = holdsBack;
			_HoldBack?.Invoke(holdsBack);
		}
	}

	public void Dispose() => _Pause.Dispose();

	/// <summary>Shorter than the supervisor waits before it kills the process.</summary>
	private static readonly TimeSpan _StatusTimeout = TimeSpan.FromSeconds(2);

	private readonly Lock _OutputGate = new();
	private readonly Lock _TelemetryGate = new();
	private TelemetryReporter? _Telemetry;
	private TelemetryWatch? _Watch;
	private bool _HasEnded;

	private readonly SemaphoreSlim _ReloadAsked = new(0);

	/// <summary>A newer state of the file is wanted than the one that is built or being built.</summary>
	private bool _IsOutdated;

	/// <summary>What was asked last is for a state that hasn't taken over yet.</summary>
	private bool _WatchIsForNext;

	public static SupervisedRunnerHost OnConsole(RunSteering steering = default)
	{
		var commands = Console.In;
		var output = Console.OpenStandardOutput();
		// Only lines for the supervisor may reach stdout. The library writes some messages to the console.
		Console.SetOut(Console.Error);
		return new(commands, output, steering);
	}

	/// <summary>
	/// Returns even if nobody empties the pipe: the frame loop starts after the first status, and the
	/// process ends after the last one.
	/// </summary>
	public void Report(RunnerMessage message)
	{
		if (message.Status is RunnerStatus.Failed or RunnerStatus.Stopped)
		{
			EndTelemetry();
		}

		var line = Encoding.UTF8.GetBytes(message.ToLine() + "\n");
		Task.Run(() => WriteLine(line)).Wait(_StatusTimeout);
	}

	public void OfferTelemetry(Func<TelemetrySink, TelemetryReporter> report)
	{
		lock (_TelemetryGate)
		{
			if (_HasEnded)
			{
				return;
			}

			_Telemetry?.Dispose();
			_Telemetry = report(WriteLine);
			// If it is outdated already, the values would be given out as those of the newer state.
			_WatchIsForNext = _IsOutdated;
			if (_Watch is { } watch && !_WatchIsForNext)
			{
				_Telemetry.Watch(watch);
			}
		}
	}

	public Task ReloadAskedAsync(CancellationToken cancellation) => _ReloadAsked.WaitAsync(cancellation);

	public bool TakeReload()
	{
		lock (_TelemetryGate)
		{
			var wasOutdated = _IsOutdated;
			_IsOutdated = false;
			return wasOutdated;
		}
	}

	private void AskForReload()
	{
		lock (_TelemetryGate)
		{
			_IsOutdated = _WatchIsForNext = true;
			_Watch = null;
		}

		_ReloadAsked.Release();
	}

	private void EndTelemetry()
	{
		lock (_TelemetryGate)
		{
			_HasEnded = true;
			_Telemetry?.Dispose();
		}
	}

	private void Watch(TelemetryWatch watch)
	{
		lock (_TelemetryGate)
		{
			// Kept for a profile that is still being built. Until then an older state goes on with what it was asked for.
			_Watch = watch;
			if (!_HasEnded && !_WatchIsForNext)
			{
				_Telemetry?.Watch(watch);
			}
		}
	}

	private void WriteLine(ReadOnlySpan<byte> line)
	{
		lock (_OutputGate)
		{
			try
			{
				output.Write(line);
				output.Flush();
			}
			catch (Exception exception) when (exception is IOException or ObjectDisposedException)
			{
				// The parent is gone. Its closed stdin stops the profile.
			}
		}
	}

	public IDisposable StopWhenAsked(CancellationTokenSource stop)
	{
		// Reading a pipe can't be cancelled, so this thread is left behind when the process ends.
		new Thread(() =>
		{
			// A closed pipe means the parent is gone, even if it crashed.
			while (commands.ReadLine() is { } line && line != RunnerMessage.StopCommand)
			{
				if (line == RunnerMessage.ReloadCommand)
				{
					AskForReload();
				}
				else if (line is RunnerMessage.PauseCommand or RunnerMessage.ResumeCommand)
				{
					_Pause.IsOn = line == RunnerMessage.PauseCommand;
				}
				else if (line is RunnerMessage.HoldCommand or RunnerMessage.SendCommand)
				{
					HoldBack(line == RunnerMessage.HoldCommand);
				}
				else if (TelemetryWatch.FromLine(line) is { } watch)
				{
					Watch(watch);
				}
			}

			try
			{
				stop.Cancel();
			}
			catch (ObjectDisposedException)
			{
				// The profile ended by itself in the meantime.
			}
		}) { IsBackground = true, Name = "Commands" }.Start();
		return EmptyDisposable.Instance;
	}

	private sealed class EmptyDisposable : IDisposable
	{
		public static readonly EmptyDisposable Instance = new();
		public void Dispose() { }
	}
}

/// <summary>
/// The supervisor's end of a profile's stdin. Never makes its caller wait, because a profile that hangs
/// doesn't read and still has to be killed.
/// </summary>
internal sealed class RunnerInput(TextWriter input)
{
	private readonly Lock _Gate = new();
	private string? _Watch;
	private bool _ReloadWanted;
	private bool _StopWanted;
	private bool? _PauseWanted;
	private bool? _HoldWanted;
	private bool _IsWriting;
	private bool _IsClosed;

	/// <summary>Only the newest one matters, so an older one that still waits is dropped.</summary>
	public void Watch(string line)
	{
		lock (_Gate)
		{
			_Watch = line;
			StartWriting();
		}
	}

	/// <summary>
	/// The profile's file has changed. What is asked with <see cref="Watch"/> after this is for its new state, so an
	/// older question that still waits is dropped.
	/// </summary>
	public void Reload()
	{
		lock (_Gate)
		{
			_ReloadWanted = true;
			_Watch = null;
			StartWriting();
		}
	}

	/// <summary>Only the newest wish matters.</summary>
	public void Steer(RunSteering steering)
	{
		lock (_Gate)
		{
			_PauseWanted = steering.IsPaused;
			_HoldWanted = steering.HoldsInputBack;
			StartWriting();
		}
	}

	/// <summary>Asks the profile to end and closes the pipe.</summary>
	public void Stop()
	{
		lock (_Gate)
		{
			_StopWanted = true;
			StartWriting();
		}
	}

	private void StartWriting()
	{
		if (!_IsWriting && !_IsClosed)
		{
			_IsWriting = true;
			_ = Task.Run(WriteAll);
		}
	}

	private void WriteAll()
	{
		try
		{
			while (Next() is { } line)
			{
				input.WriteLine(line);
				input.Flush();
				if (line == RunnerMessage.StopCommand)
				{
					input.Close();
				}
			}
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
		{
			// It ended just now.
			lock (_Gate)
			{
				_IsClosed = true;
				_IsWriting = false;
			}
		}
	}

	private string? Next()
	{
		lock (_Gate)
		{
			if (!_IsClosed && _StopWanted)
			{
				_IsClosed = true;
				return RunnerMessage.StopCommand;
			}

			if (!_IsClosed && _ReloadWanted)
			{
				_ReloadWanted = false;
				return RunnerMessage.ReloadCommand;
			}

			// Held back first: a profile that goes on must not send a key before it knows that it shouldn't.
			if (!_IsClosed && _HoldWanted is { } hold)
			{
				_HoldWanted = null;
				return hold ? RunnerMessage.HoldCommand : RunnerMessage.SendCommand;
			}

			if (!_IsClosed && _PauseWanted is { } pause)
			{
				_PauseWanted = null;
				return pause ? RunnerMessage.PauseCommand : RunnerMessage.ResumeCommand;
			}

			var line = _IsClosed ? null : _Watch;
			_Watch = null;
			_IsWriting = line is not null;
			return line;
		}
	}
}
