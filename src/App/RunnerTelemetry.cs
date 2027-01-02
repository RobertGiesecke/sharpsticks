using System.Collections.Concurrent;
using System.Collections.Immutable;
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

	/// <summary>Called instead of <see cref="OfferTelemetry"/> if the file says nothing new for what runs. Its live values go on, and are those of the new state.</summary>
	void GoesOnAsItIs()
	{
	}

	/// <summary>How this host steers the profile. Null if it doesn't.</summary>
	ProfileRunOptions? Options => null;

	/// <summary>Called for each state of the profile before it runs, with the way to hold its keys and mouse actions back.</summary>
	void OfferHoldBack(Action<bool> holdBack)
	{
	}

	/// <summary>Called once after the profile has started, if devices that it reads aren't there yet. <see cref="ReportDevice"/> says when they are.</summary>
	/// <param name="names">What the user calls them.</param>
	void WaitsFor(ImmutableArray<string> names)
	{
	}

	/// <summary>Called once after the profile has started, if something that runs beside it doesn't work. An editor hears of it with the live values.</summary>
	/// <param name="texts">A sentence for each.</param>
	void ReportProblems(ImmutableArray<string> texts)
	{
	}

	/// <summary>A device of the running profile is lost or back, or the user has to choose. Called on any thread.</summary>
	void ReportDevice(ProfileDeviceEvent change)
	{
	}

	/// <summary>Called for each state of the profile before it runs, with the way to pass on the user's choice of a device.</summary>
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

	/// <summary>Called with each state that runs, after it has taken over: how to show a value at one of its outputs, see <see cref="RunnerMessage.TestCommand"/>.</summary>
	void OfferOutputTest(Func<OutputTest?, bool>? test)
	{
	}

	/// <summary>Called with each state that runs, after it has taken over: how to send one of its outputs in a while, see <see cref="RunnerMessage.PressCommand"/>.</summary>
	void OfferSend(Func<OutputSend?, bool>? send)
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

	/// <summary>
	/// What the profile is to do with some of its output devices, the oldest request first, or null.
	/// <see cref="ReloadAskedAsync"/> completes for each of them too.
	/// </summary>
	OutputsRequest? TakeOutputsRequest() => null;

	/// <summary>Whether somebody has asked where the profile is. <see cref="ReloadAskedAsync"/> completes for that too.</summary>
	bool TakeWhere() => false;

	/// <summary>Whether the profile is to go on in the moment in which it has these output devices again.</summary>
	bool GoesOnWith(OutputsRequest request) => false;

	/// <summary>The profile has these output devices again. It may go on once it has all of them.</summary>
	void OutputsAreBack(OutputsRequest request)
	{
	}

	/// <summary>Called for each state of the profile, with the way to ask for the id of its mode from any thread.</summary>
	void OfferMode(Func<string?> mode)
	{
	}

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
	/// <summary>Guards the four below, and <see cref="_Pause"/>.</summary>
	private readonly Lock _PauseGate = new();

	/// <summary>What the supervisor said last.</summary>
	private bool _IsPauseWanted = steering.IsPaused;

	/// <summary>It made room for another profile. Until it has everything back, it stays paused, whatever it is told.</summary>
	private bool _HasYielded;

	/// <summary>The output devices that it was asked to give up and doesn't have back.</summary>
	private ImmutableHashSet<uint> _Lent = [];

	/// <summary>
	/// Its file has changed while it was paused. It goes on with what is new, and not for a moment with what the user has just replaced.
	/// </summary>
	private bool _WaitsForFile;

	private readonly ConcurrentQueue<OutputsRequest> _OutputsRequests = [];
	private Func<string?>? _Mode;

	private readonly Lock _HoldGate = new();
	private bool _HoldsBack = steering.HoldsInputBack;
	private Action<bool>? _HoldBack;

	/// <summary>
	/// A step that ends the profile or starts another one only tells the app. If the process ended by itself, the app would start it again,
	/// because its program still runs.
	/// </summary>
	public ProfileRunOptions Options => new()
	{
		Pause = _Pause, Stop = () => Report(new(RunnerStatus.WantsToStop)), StartProfile = id => Report(new(RunnerStatus.WantsOther, id)),
	};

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

	public void OfferMode(Func<string?> mode) => Volatile.Write(ref _Mode, mode);

	public OutputsRequest? TakeOutputsRequest() => _OutputsRequests.TryDequeue(out var request) ? request : null;

	public bool GoesOnWith(OutputsRequest request)
	{
		lock (_PauseGate)
		{
			return request.GoesOnAs is not null && !_WaitsForFile && _Lent.Except(request.DeviceIds).IsEmpty;
		}
	}

	public void OutputsAreBack(OutputsRequest request)
	{
		lock (_PauseGate)
		{
			_Lent = _Lent.Except(request.DeviceIds);
			if (_Lent.IsEmpty)
			{
				_HasYielded = false;
				_IsPauseWanted &= request.GoesOnAs is null;
				FollowPause();
			}
		}
	}

	/// <summary>Under the gate.</summary>
	private void FollowPause() => _Pause.IsOn = _IsPauseWanted || _HasYielded || _WaitsForFile;

	/// <summary>A paused profile has read its new file, or can't.</summary>
	private void HasFile()
	{
		lock (_PauseGate)
		{
			_WaitsForFile = false;
			FollowPause();
		}
	}

	private void Pause(bool isWanted)
	{
		lock (_PauseGate)
		{
			_IsPauseWanted = isWanted;
			FollowPause();
		}
	}

	private void AskForOutputs(OutputsRequest request)
	{
		if (!request.IsBack)
		{
			lock (_PauseGate)
			{
				// At once, also if the next state of the profile is being built right now.
				_HasYielded = true;
				_Lent = _Lent.Union(request.DeviceIds);
				_IsPauseWanted = true;
				FollowPause();
			}
		}
		else if (request.GoesOnAs is { } steering)
		{
			// It is still paused, so nothing is let go or pressed by this.
			HoldBack(steering.HoldsInputBack);
		}

		_OutputsRequests.Enqueue(request);
		_ReloadAsked.Release();
		if (!request.IsBack)
		{
			Report(new(RunnerStatus.Yielding, Volatile.Read(ref _Mode)?.Invoke()));
		}
	}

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

	private volatile bool _IsWhereAsked;

	public bool TakeWhere()
	{
		var wasAsked = _IsWhereAsked;
		_IsWhereAsked = false;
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

	/// <summary>Guards the four below.</summary>
	private readonly Lock _TestGate = new();
	private Func<OutputTest?, bool>? _ShowTest;
	private OutputTest? _Test;
	private bool _IsShowingTest;
	private Timer? _TestEnd;

	public void OfferOutputTest(Func<OutputTest?, bool>? test)
	{
		lock (_TestGate)
		{
			_ShowTest = test;
		}
	}

	private volatile Func<OutputSend?, bool>? _Send;

	public void OfferSend(Func<OutputSend?, bool>? send) => _Send = send;

	/// <param name="test">Null ends the one that is shown.</param>
	private void Test(OutputTest? test)
	{
		lock (_TestGate)
		{
			if (test is null && _Test is null)
			{
				return;
			}

			_Test = test;
			if (test is not null)
			{
				// Whoever holds the button says so again and again. If that stops, the page is gone.
				(_TestEnd ??= new(_ => Test(null))).Change(RunnerMessage.TestLasts, Timeout.InfiniteTimeSpan);
			}

			if (_IsShowingTest)
			{
				return;
			}

			_IsShowingTest = true;
		}

		// Opening an output can take a moment, and whoever reads the commands must not wait for that.
		ThreadPool.UnsafeQueueUserWorkItem(static host => host.ShowTests(), this, preferLocal: false);
	}

	/// <summary>The newest one, until there is no newer one. A state of the profile that takes over hears of it when the button is said to be held again.</summary>
	private void ShowTests()
	{
		OutputTest? shown = null;
		var isFirst = true;
		while (true)
		{
			Func<OutputTest?, bool>? show;
			lock (_TestGate)
			{
				if (!isFirst && ReferenceEquals(shown, _Test))
				{
					_IsShowingTest = false;
					return;
				}

				(isFirst, shown, show) = (false, _Test, _ShowTest);
			}

			show?.Invoke(shown);
		}
	}

	/// <summary>A newer state of the file is wanted than the one that is built or being built.</summary>
	private bool _IsOutdated;

	/// <summary>What was asked last is for a state that hasn't taken over yet.</summary>
	private bool _WatchIsForNext;

	/// <summary>
	/// Ends the process if a frame hangs and the profile can't stop. Usually the app does that. If it is gone itself, nobody else would,
	/// and the output devices would stay taken. Null where the process has other things to do.
	/// </summary>
	//TODO: release the keys and the buttons of the output devices first. They stay as they are when it ends like this.
	internal Action? EndAnyway { get; init; }

	/// <summary>Longer than the app waits before it kills the process.</summary>
	internal TimeSpan EndAnywayAfter { get; init; } = TimeSpan.FromSeconds(5);

	public static SupervisedRunnerHost OnConsole(RunSteering steering = default)
	{
		var commands = Console.In;
		var output = Console.OpenStandardOutput();
		// Only frames for the supervisor belong into stdout. The library writes some messages to the console.
		Console.SetOut(Console.Error);
		return new(commands, output, steering) { Handover = RunnerMessage.ToHandover(Environment.GetEnvironmentVariable(RunnerMessage.HandoverVariable)), EndAnyway = static () => Environment.Exit(1) };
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
		else if (message.Status is RunnerStatus.ReloadFailed && !IsOutdated)
		{
			HasFile();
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
			FollowState();
		}
	}

	public void GoesOnAsItIs()
	{
		lock (_TelemetryGate)
		{
			if (!_HasEnded)
			{
				FollowState();
			}
		}
	}

	/// <summary>The profile runs what the file said when it was read last. Under the gate.</summary>
	private void FollowState()
	{
		// If it is outdated already, the values would be given out as those of the newer state.
		_WatchIsForNext = _IsOutdated;
		if (_Watch is { } watch && !_WatchIsForNext)
		{
			_Telemetry?.Watch(watch);
		}

		if (!_IsOutdated)
		{
			HasFile();
		}
	}

	private bool IsOutdated
	{
		get
		{
			lock (_TelemetryGate)
			{
				return _IsOutdated;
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
				lock (_PauseGate)
				{
					_WaitsForFile |= _Pause.IsOn;
				}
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

	private string? Next()
	{
		try
		{
			return commands.ReadLine();
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException)
		{
			// On Linux, a pipe that closes just as a read comes back from it is an error and no end.
			return null;
		}
	}

	public IDisposable StopWhenAsked(CancellationTokenSource stop)
	{
		// Reading a pipe can't be cancelled, so this thread is left behind when the process ends.
		new Thread(() =>
		{
			// A closed pipe means the parent is gone, even if it crashed.
			while (Next() is { } line && line != RunnerMessage.StopCommand)
			{
				if (line == RunnerMessage.ReloadCommand)
				{
					AskForReload();
				}
				else if (line is RunnerMessage.PauseCommand or RunnerMessage.ResumeCommand)
				{
					Pause(line == RunnerMessage.PauseCommand);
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
				else if (line == RunnerMessage.WhereCommand)
				{
					_IsWhereAsked = true;
					_ReloadAsked.Release();
				}
				else if (line == RunnerMessage.ReclaimCommand)
				{
					_ReclaimAsked.Release();
				}
				else if (OutputsRequest.FromLine(line) is { } request)
				{
					AskForOutputs(request);
				}
				else if (CurveTune.FromLine(line) is { } tune)
				{
					Tune(tune);
				}
				else if (line.StartsWith(RunnerMessage.TestCommand, StringComparison.Ordinal))
				{
					Test(OutputTest.FromJson(line[RunnerMessage.TestCommand.Length..]));
				}
				else if (line.StartsWith(RunnerMessage.PressCommand, StringComparison.Ordinal))
				{
					// The next frame does it, so nobody waits for anything here.
					_Send?.Invoke(OutputSend.FromJson(line[RunnerMessage.PressCommand.Length..]));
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

			if (EndAnyway is { } end)
			{
				// This thread doesn't keep the process alive.
				Thread.Sleep(EndAnywayAfter);
				end();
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
	private string? _Test;
	private string? _Send;
	private bool _ReloadWanted;
	private bool _StopWanted;
	private bool? _PauseWanted;
	private bool? _HoldWanted;
	private bool _WhereWanted;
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

	/// <summary>Only the newest one matters.</summary>
	/// <param name="test">The JSON of <see cref="OutputTest"/>. Null ends the test.</param>
	public void Test(string? test)
	{
		lock (_Gate)
		{
			_Test = RunnerMessage.TestCommand + test;
			StartWriting();
		}
	}

	/// <summary>Only the newest one matters: it takes the place of the one before anyway.</summary>
	/// <param name="send">The JSON of <see cref="OutputSend"/>. Null ends it.</param>
	public void Send(string? send)
	{
		lock (_Gate)
		{
			_Send = RunnerMessage.PressCommand + send;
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
			// Where it is when it goes on is of no use to anybody.
			_WhereWanted = steering.IsPaused;
			StartWriting();
		}
	}

	/// <summary>Asks a paused profile where it is, see <see cref="RunnerMessage.WhereCommand"/>. <see cref="Steer"/> does that by itself.</summary>
	public void AskWhere()
	{
		lock (_Gate)
		{
			_WhereWanted = true;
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

	/// <summary>Pauses the profile and asks for some of its output devices, or lets it take them back. See <see cref="OutputsRequest"/>.</summary>
	public void Ask(OutputsRequest request)
	{
		lock (_Gate)
		{
			if (!request.IsBack)
			{
				// It is paused with this. What it was told before and still waits is outdated.
				_PauseWanted = null;
				// Its answer says that too.
				_WhereWanted = false;
			}

			_Handover = request.ToLine();
			StartWriting();
		}
	}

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

			if (!_IsClosed && _WhereWanted)
			{
				_WhereWanted = false;
				return RunnerMessage.WhereCommand;
			}

			if (!_IsClosed && _Tunes.Count > 0)
			{
				var (curve, values) = _Tunes.First();
				_Tunes.Remove(curve);
				return new CurveTune(curve, values).ToLine();
			}

			if (!_IsClosed && _Test is { } test)
			{
				_Test = null;
				return test;
			}

			if (!_IsClosed && _Send is { } send)
			{
				_Send = null;
				return send;
			}

			var line = _IsClosed ? null : _Watch;
			_Watch = null;
			_IsWriting = line is not null;
			return line;
		}
	}
}
