using System.Text;
using SharpSticks.OutputAbstractions;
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

	/// <summary>A device of the running profile is lost or back, or the user has to choose. Called on any thread.</summary>
	void ReportDevice(ProfileDeviceEvent change)
	{
	}

	/// <summary>Called before the profile runs, with the way to pass on the user's choice of a device.</summary>
	void AssignDevicesWith(Action<string, Guid> assign)
	{
	}

	/// <summary>
	/// Whether the next state is to be built so that its curves can get new numbers while it runs. That costs a
	/// little in every frame, so a profile is only built like this once somebody has tuned a curve.
	/// </summary>
	bool WantsTuning => false;

	/// <summary>Called with each state that runs, after it has taken over: how to give one of its curves new numbers, or null if it wasn't built for that.</summary>
	void OfferTuning(Func<string, IReadOnlyDictionary<string, double>, bool>? tune)
	{
	}

	/// <summary>
	/// What the profile's process before this one has handed over. Then the output devices are opened as they are, and
	/// the first state goes on from it.
	/// </summary>
	RuntimeHandover? Handover => null;

	/// <summary>
	/// Whether the output devices are wanted by the process that replaces this one. <see cref="ReloadAskedAsync"/>
	/// completes for that too.
	/// </summary>
	bool TakeRelease() => false;

	/// <summary>Waits after the output devices were given up.</summary>
	/// <returns>True if the profile is to take them back and go on, false if it is to end.</returns>
	bool WaitForReclaim(CancellationToken stop) => false;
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
	private readonly RunnerFrameWriter _Output = new(output);
	private readonly Lock _TelemetryGate = new();
	private TelemetryReporter? _Telemetry;
	private TelemetryWatch? _Watch;
	private bool _HasEnded;

	private readonly SemaphoreSlim _ReloadAsked = new(0);
	private Action<string, Guid>? _Assign;
	private readonly SemaphoreSlim _ReclaimAsked = new(0);
	private volatile bool _IsReleaseAsked;

	public RuntimeHandover? Handover { get; init; }

	public bool TakeRelease()
	{
		var wasAsked = _IsReleaseAsked;
		_IsReleaseAsked = false;
		return wasAsked;
	}

	public bool WaitForReclaim(CancellationToken stop)
	{
		try
		{
			_ReclaimAsked.Wait(stop);
			return true;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
	}

	/// <summary>Guards the three below.</summary>
	private readonly Lock _TuneGate = new();
	private Func<string, IReadOnlyDictionary<string, double>, bool>? _Tune;
	private bool _WantsTuning;

	/// <summary>What was tuned since the file was read last, by curve. A state that is built in the meantime gets it again.</summary>
	private readonly Dictionary<string, Dictionary<string, double>> _Tuned = new(StringComparer.Ordinal);

	public bool WantsTuning
	{
		get
		{
			lock (_TuneGate)
			{
				return _WantsTuning;
			}
		}
	}

	public void OfferTuning(Func<string, IReadOnlyDictionary<string, double>, bool>? tune)
	{
		lock (_TuneGate)
		{
			_Tune = tune;
			if (tune is null)
			{
				return;
			}

			foreach (var (curve, values) in _Tuned)
			{
				tune(curve, values);
			}
		}
	}

	private void Tune(CurveTune tune)
	{
		bool isFirst;
		lock (_TuneGate)
		{
			if (!_Tuned.TryGetValue(tune.Curve, out var values))
			{
				_Tuned[tune.Curve] = values = new(StringComparer.Ordinal);
			}

			foreach (var (name, value) in tune.Values)
			{
				values[name] = value;
			}

			if (_Tune is { } apply)
			{
				apply(tune.Curve, tune.Values);
				return;
			}

			isFirst = !_WantsTuning;
			_WantsTuning = true;
		}

		if (isFirst)
		{
			// The profile is built once more, now with curves that take new numbers, and takes over like after an Apply.
			AskForReload(isNewFile: false);
		}
	}

	/// <summary>A newer state of the file is wanted than the one that is built or being built.</summary>
	private bool _IsOutdated;

	/// <summary>What was asked last is for a state that hasn't taken over yet.</summary>
	private bool _WatchIsForNext;

	public static SupervisedRunnerHost OnConsole(RunSteering steering = default)
	{
		var commands = Console.In;
		var output = Console.OpenStandardOutput();
		// Only frames for the supervisor belong into stdout. The library writes some messages to the console.
		Console.SetOut(Console.Error);
		return new(commands, output, steering) { Handover = RunnerMessage.ToHandover(Environment.GetEnvironmentVariable(RunnerMessage.HandoverVariable)) };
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

		var content = message.ToContent();
		Task.Run(() => Write(RunnerFrameKind.Status, content)).Wait(_StatusTimeout);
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
			_Telemetry = report(message => Write(RunnerFrameKind.Live, message));
			// If it is outdated already, the values would be given out as those of the newer state.
			_WatchIsForNext = _IsOutdated;
			if (_Watch is { } watch && !_WatchIsForNext)
			{
				_Telemetry.Watch(watch);
			}
		}
	}

	public Task ReloadAskedAsync(CancellationToken cancellation) => _ReloadAsked.WaitAsync(cancellation);

	public void ReportDevice(ProfileDeviceEvent change)
	{
		lock (_TelemetryGate)
		{
			if (_HasEnded)
			{
				return;
			}
		}

		Write(RunnerFrameKind.Event, Encoding.UTF8.GetBytes(RunnerMessage.DeviceEvent(change)));
	}

	public void AssignDevicesWith(Action<string, Guid> assign) => Volatile.Write(ref _Assign, assign);

	public bool TakeReload()
	{
		lock (_TelemetryGate)
		{
			var wasOutdated = _IsOutdated;
			_IsOutdated = false;
			return wasOutdated;
		}
	}

	/// <param name="isNewFile">The file has changed, so what was tuned on the old one is gone.</param>
	private void AskForReload(bool isNewFile = true)
	{
		if (isNewFile)
		{
			lock (_TuneGate)
			{
				_Tuned.Clear();
			}
		}

		lock (_TelemetryGate)
		{
			_IsOutdated = true;
			if (isNewFile)
			{
				// The supervisor asks again for the new state. The same file again shows the same things.
				_WatchIsForNext = true;
				_Watch = null;
			}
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

	private void Write(RunnerFrameKind kind, ReadOnlySpan<byte> content)
	{
		lock (_OutputGate)
		{
			try
			{
				_Output.Write(kind, content);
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
				else if (RunnerMessage.ParseAssign(line) is var (alias, instanceGuid))
				{
					Volatile.Read(ref _Assign)?.Invoke(alias, instanceGuid);
				}
				else if (line == RunnerMessage.ReleaseCommand)
				{
					_IsReleaseAsked = true;
					_ReloadAsked.Release();
				}
				else if (line == RunnerMessage.ReclaimCommand)
				{
					_ReclaimAsked.Release();
				}
				else if (CurveTune.FromLine(line) is { } tune)
				{
					Tune(tune);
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
	private readonly Queue<string> _Assignments = [];

	/// <summary>The newest numbers of each curve that still wait.</summary>
	private readonly Dictionary<string, Dictionary<string, double>> _Tunes = new(StringComparer.Ordinal);
	private bool _ReloadWanted;
	private bool _StopWanted;
	private bool? _PauseWanted;
	private bool? _HoldWanted;
	private string? _Handover;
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
			// They were for the state before.
			_Tunes.Clear();
			StartWriting();
		}
	}

	/// <summary>New numbers for a curve. Only the newest value of each number matters, so they go into what still waits for that curve.</summary>
	public void Tune(CurveTune tune)
	{
		lock (_Gate)
		{
			if (!_Tunes.TryGetValue(tune.Curve, out var waiting))
			{
				_Tunes[tune.Curve] = waiting = new(StringComparer.Ordinal);
			}

			foreach (var (name, value) in tune.Values)
			{
				waiting[name] = value;
			}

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

	/// <summary>The user has said which connected device a device of the profile is.</summary>
	public void Assign(string alias, Guid instanceGuid)
	{
		lock (_Gate)
		{
			_Assignments.Enqueue(RunnerMessage.AssignLine(alias, instanceGuid));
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

	/// <summary>Asks for the output devices, see <see cref="RunnerMessage.ReleaseCommand"/>.</summary>
	public void Release() => Hand(RunnerMessage.ReleaseCommand);

	/// <summary>Gives them back, see <see cref="RunnerMessage.ReclaimCommand"/>.</summary>
	public void Reclaim() => Hand(RunnerMessage.ReclaimCommand);

	private void Hand(string command)
	{
		lock (_Gate)
		{
			_Handover = command;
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

			if (!_IsClosed && _Handover is { } handover)
			{
				_Handover = null;
				return handover;
			}

			if (!_IsClosed && _ReloadWanted)
			{
				_ReloadWanted = false;
				return RunnerMessage.ReloadCommand;
			}

			if (!_IsClosed && _Assignments.TryDequeue(out var assignment))
			{
				return assignment;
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

			if (!_IsClosed && _Tunes.Count > 0)
			{
				var (curve, values) = _Tunes.First();
				_Tunes.Remove(curve);
				return new CurveTune(curve, values).ToLine();
			}

			var line = _IsClosed ? null : _Watch;
			_Watch = null;
			_IsWriting = line is not null;
			return line;
		}
	}
}
