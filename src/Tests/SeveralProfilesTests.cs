using System.Collections.Concurrent;
using System.Collections.Immutable;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>
/// Several profiles with a process each, of which one runs and the others are paused. The processes are played here, so that
/// one can answer late, never, or die at the worst moment. No driver is asked, and no output device exists: a list
/// says who has which, and remembers everything that must never happen.
/// </summary>
public sealed partial class SeveralProfilesTests : IAsyncDisposable
{
	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly Driver _Driver = new();
	private readonly FakeInputSynthesizer _Keys = new();
	private readonly ConcurrentQueue<string> _Failures = [];
	private readonly ConcurrentQueue<string> _Lost = [];
	private readonly List<Played> _Processes = [];

	/// <summary>How the next process of a profile behaves.</summary>
	private readonly Dictionary<string, Action<Played>> _Next = [];

	private ProfileSupervisor? _Started;

	private ProfileSupervisor Supervisor => _Started ??= Create(canLend: true);

	/// <param name="canLend">False: as on Linux.</param>
	/// <param name="patience">Long, where nothing is to run out of time.</param>
	private ProfileSupervisor Create(bool canLend, TimeSpan? patience = null)
	{
		var supervisor = new ProfileSupervisor(Launch, _Keys) { CanLendOutputs = canLend, LendTimeout = patience ?? Patience.Short, ReleaseButtons = CleanAsync, Clock = _Clock };
		supervisor.Failed += (entry, message) => _Failures.Enqueue($"{entry.Name}: {message}");
		supervisor.ApplyFailed += (entry, message) => _Failures.Enqueue($"{entry.Name}: {message}");
		supervisor.StateLost += (_, message) => _Lost.Enqueue(message);
		return _Started = supervisor;
	}

	public async ValueTask DisposeAsync()
	{
		if (_Started is { } supervisor)
		{
			await supervisor.DisposeAsync().AsTask().WaitAsync(Patience.Short);
		}

		Directory.Delete(_Folder, recursive: true);
		Assert.Empty(_Driver.Wrong);
		Assert.All(_Processes, static process => Assert.True(process.HasEnded, "A process was left running."));
	}

	/// <summary>Who has which output device, and who sends.</summary>
	private sealed class Driver
	{
		private readonly Dictionary<uint, object> _Owners = [];
		private Played? _Sender;

		/// <summary>What must never happen.</summary>
		public ConcurrentQueue<string> Wrong { get; } = [];

		/// <summary>Another program, which takes this device as soon as nobody has it.</summary>
		public uint? Wanted { get; set; }

		public object Foreign { get; } = new();

		/// <summary>The one of these that another program has.</summary>
		public uint Taken(IEnumerable<uint> ids)
		{
			lock (_Owners)
			{
				return ids.Cast<uint?>().FirstOrDefault(id => _Owners.GetValueOrDefault(id!.Value) == Foreign) ?? ids.First(_Owners.ContainsKey);
			}
		}

		/// <summary>Another program has it, or a process that was killed and is still there.</summary>
		public bool IsOutOfReach(uint id)
		{
			lock (_Owners)
			{
				return _Owners.GetValueOrDefault(id) is { } owner && (owner == Foreign || owner is Played { IsKilled: true });
			}
		}

		public bool IsFree(uint id)
		{
			lock (_Owners)
			{
				return !_Owners.ContainsKey(id);
			}
		}

		/// <summary>All or none.</summary>
		/// <returns>Null, or who has one of them.</returns>
		public string? Claim(IEnumerable<uint> ids, object owner)
		{
			lock (_Owners)
			{
				foreach (var id in ids)
				{
					if (_Owners.TryGetValue(id, out var other) && other != owner)
					{
						if (other is Played && owner is Played)
						{
							Wrong.Enqueue($"{owner} wants {id}, which {other} still has.");
						}

						return $"vJoy device {id} is already in use by another feeder.";
					}
				}

				foreach (var id in ids)
				{
					_Owners[id] = owner;
				}

				return null;
			}
		}

		public void Release(IEnumerable<uint> ids, object owner)
		{
			lock (_Owners)
			{
				foreach (var id in ids.Where(id => _Owners.GetValueOrDefault(id) == owner))
				{
					_Owners.Remove(id);
					if (id == Wanted)
					{
						_Owners[id] = Foreign;
					}
				}
			}
		}

		public void Send(Played process, bool sends)
		{
			lock (_Owners)
			{
				if (sends && _Sender is { } other && other != process)
				{
					Wrong.Enqueue($"{process} sends while {other} does.");
				}

				_Sender = sends ? process : _Sender == process ? null : _Sender;
			}
		}

		/// <summary>The devices that a process has: "1 2".</summary>
		public string Of(object owner)
		{
			lock (_Owners)
			{
				return string.Join(' ', _Owners.Where(pair => pair.Value == owner).Select(static pair => pair.Key).Order());
			}
		}

		public Played? Sender
		{
			get
			{
				lock (_Owners)
				{
					return _Sender;
				}
			}
		}
	}

	private enum Answer
	{
		Normal,

		/// <summary>It hangs: nothing is given up and nothing is said, except for the mode.</summary>
		Never,

		/// <summary>As <see cref="Never"/>, and also the thread that reads the commands hangs.</summary>
		NotEvenTheMode,

		/// <summary>The answer comes when the process is being ended.</summary>
		TooLate,

		/// <summary>It crashes while it is paused and still has its outputs.</summary>
		Dies,

		/// <summary>It crashes right after its answer.</summary>
		DiesAfterwards,
	}

	/// <summary>A profile's process as its parent sees it.</summary>
	private sealed class Played : IRunnerProcess
	{
		private readonly System.IO.Pipelines.Pipe _Said = new();
		private readonly TaskCompletionSource _End = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly Driver _Driver;
		private readonly Lock _Gate = new();
		private readonly uint[] _Ids;

		/// <summary>It does nothing anymore, not even end.</summary>
		private bool _Hangs;

		/// <summary>It may be told before it runs.</summary>
		private bool _IsPaused;

		public Played(RunnerCommand command, Driver driver)
		{
			Command = command;
			_IsPaused = command.Steering.IsPaused;
			_Driver = driver;
			Name = Path.GetFileName(command.Path).Split('.')[0];
			_Ids = [..LoadedProfile.Load(command.Path).Document.Outputs!.Values.Select(static output => output.DeviceId)];
			Output = new StreamReader(_Said.Reader.AsStream());
			Input = new Commands(this);
		}

		public string Name { get; }
		public RunnerCommand Command { get; }
		public ConcurrentQueue<string> Told { get; } = [];
		public Answer ToYield { get; set; }
		public Answer ToRegain { get; set; }

		/// <summary>It says that it runs only when the test lets it.</summary>
		public bool StartsLater { get; set; }

		public string Mode { get; set; } = "landing";

		/// <summary>None of its code runs anymore, but it is still there.</summary>
		public bool IsKilled { get; private set; }

		public void StayKilled()
		{
			IsKilled = true;
			_Hangs = true;
			_Driver.Send(this, false);
		}

		public override string ToString() => Name;

		/// <summary>Not anymore while another process of the profile is to take its place.</summary>
		private bool _HasStarted;

		/// <summary>Opens its outputs and runs.</summary>
		public void Start()
		{
			if (_Driver.Claim(_Ids, this) is { } obstacle)
			{
				Say(new(RunnerStatus.OutputsTaken, obstacle) { TakenDevice = _Driver.Taken(_Ids) });
				End();
				return;
			}

			_HasStarted = true;
			_Driver.Send(this, !_IsPaused);
			Say(new(RunnerStatus.Running));
		}

		public void Fail(string why)
		{
			Say(new(RunnerStatus.Failed, why));
			End();
		}

		public void PauseButton(bool isOn) => Say(new(isOn ? RunnerStatus.PausedByButton : RunnerStatus.PauseButtonOff));

		private void Say(RunnerMessage message)
		{
			lock (_Gate)
			{
				if (!HasEnded)
				{
					new RunnerFrameWriter(_Said.Writer.AsStream(leaveOpen: true)).Write(RunnerFrameKind.Status, message.ToContent());
				}
			}
		}

		public void End()
		{
			_Driver.Send(this, false);
			_Driver.Release(_Ids, this);
			lock (_Gate)
			{
				_Said.Writer.Complete();
				_End.TrySetResult();
			}
		}

		private void Hear(string line)
		{
			Told.Enqueue(line);
			if (_Hangs || HasEnded)
			{
				return;
			}

			switch (line)
			{
				case RunnerMessage.StopCommand:
					Say(new(RunnerStatus.Stopped));
					End();
					return;
				case RunnerMessage.PauseCommand:
					_IsPaused = true;
					_Driver.Send(this, false);
					return;
				case RunnerMessage.ResumeCommand:
					_IsPaused = false;
					_Driver.Send(this, _HasStarted);
					return;
				case RunnerMessage.ReleaseCommand:
					_HasStarted = false;
					_Driver.Send(this, false);
					_Driver.Release(_Ids, this);
					Say(new(RunnerStatus.Released, RunnerMessage.ToText(new() { Layers = ["main", Mode] })));
					return;
				case RunnerMessage.WhereCommand:
					Say(new(RunnerStatus.Where, RunnerMessage.ToText(new() { Layers = ["main", Mode], IsPaused = true })));
					return;
				case RunnerMessage.ReclaimCommand:
					Start();
					return;
			}

			if (OutputsRequest.FromLine(line) is not { } request)
			{
				return;
			}

			var answer = request.IsBack ? ToRegain : ToYield;
			if (!request.IsBack && answer != Answer.NotEvenTheMode)
			{
				Say(new(RunnerStatus.Yielding, Mode));
			}

			switch (answer)
			{
				case Answer.Never or Answer.NotEvenTheMode or Answer.TooLate:
					_Hangs = true;
					return;
				case Answer.Dies:
					End();
					return;
			}

			if (request.IsBack)
			{
				var obstacle = _Driver.Claim(request.DeviceIds, this);
				if (obstacle is null && request.GoesOnAs is not null)
				{
					_Driver.Send(this, true);
				}

				Say(obstacle is null ? new(RunnerStatus.Regained) : new(RunnerStatus.RegainFailed, obstacle) { TakenDevice = _Driver.Taken(request.DeviceIds) });
			}
			else
			{
				_Driver.Send(this, false);
				_Driver.Release(request.DeviceIds, this);
				Say(new(RunnerStatus.Yielded, RunnerMessage.ToText(new() { Layers = ["main", Mode], IsPaused = true })));
			}

			if (answer == Answer.DiesAfterwards)
			{
				End();
			}
		}

		private sealed class Commands(Played process) : StringWriter
		{
			public override void WriteLine(string? value) => process.Hear(value!);
		}

		public bool HasEnded => _End.Task.IsCompleted;
		public TextWriter Input { get; }
		public TextReader Output { get; }
		public TextReader Errors { get; } = new StringReader(string.Empty);
		public Task WaitForExitAsync() => _End.Task;

		public void Kill()
		{
			if (ToYield == Answer.TooLate)
			{
				Say(new(RunnerStatus.Yielded, RunnerMessage.ToText(new() { Layers = ["main", Mode], IsPaused = true })));
			}

			End();
		}

		public void Dispose()
		{
		}
	}

	private IRunnerProcess Launch(RunnerCommand command)
	{
		var process = new Played(command, _Driver);
		lock (_Processes)
		{
			_Processes.Add(process);
		}

		if (_Next.Remove(process.Name, out var prepare))
		{
			prepare(process);
		}

		if (!process.StartsLater && !process.HasEnded)
		{
			process.Start();
		}

		return process;
	}

	/// <summary>Those that were started for a profile, in this order.</summary>
	private Played[] Of(string name)
	{
		lock (_Processes)
		{
			return [.._Processes.Where(process => process.Name == name)];
		}
	}

	/// <param name="name">Also its id.</param>
	/// <param name="outputs">The numbers of its output devices.</param>
	private ProfileEntry Save(string name, params uint[] outputs)
	{
		var path = Path.Combine(_Folder, name + ".sharpsticks.json");
		File.WriteAllText(path, Text(name, outputs));
		return new(path, name, IsReadable: true, name);
	}

	private static string Text(string name, uint[] outputs)
	{
		const string Key =
			"""
			{ "kind": "button", "id": "key", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 2 },
			  "target": { "kind": "key", "key": "A" } }
			""";
		var devices = string.Join(", ", outputs.Select(static id => $$""" "out{{id}}": { "name": "VJoy{{id}}", "deviceId": {{id}}, "buttonCount": 16, "axes": ["x"] } """));
		return Json(Key, """{ "id": "landing", "name": "Landing" }""")
			.Replace("""
			         "vjoy": { "deviceId": 1, "buttonCount": 16, "axes": ["x", "y", "z", "rx", "ry", "rz"] }
			         """, devices)
			.Replace("\"id\": \"test\"", $"\"id\": \"{name}\"");
	}

	private async Task<string?> RunAsync(ProfileEntry entry, RunSteering steering = default) =>
		await Supervisor.PauseAndSwitchToAsync(entry, steering).WaitAsync(Patience.Short, TestContext.Current.CancellationToken);

	/// <summary>A line is written by another thread than the one that asks for it.</summary>
	private static void Until(Func<bool> isDone, string what) => Assert.True(SpinWait.SpinUntil(isDone, Patience.Short), what);

	private void AssertSends(Played process) => Until(() => _Driver.Sender == process, $"{process} does not send.");

	/// <summary>The one that runs, and the paused ones: "Landing, paused: Combat".</summary>
	private string State() => $"{Supervisor.Current?.Name ?? "none"}, paused: {string.Join(' ', Supervisor.Paused.Select(static entry => entry.Name))}";

	private string[] KeyEvents() => [.._Keys.Events.Select(static e => $"{e.Kind} {e.Key}")];

	[Fact]
	public async Task APausedProfile_KeepsItsProcess_AndTheOutputsThatNobodyNeeds()
	{
		var (combat, other) = (Save("Combat", 1, 2), Save("Landing", 1));
		await RunAsync(combat);
		await RunAsync(other);
		var (first, second) = (Assert.Single(Of("Combat")), Assert.Single(Of("Landing")));
		AssertSends(second);
		Assert.Equal(("2", "1"), (_Driver.Of(first), _Driver.Of(second)));
		Assert.Equal("Landing, paused: Combat", State());
		Assert.True(Supervisor.IsRunning("combat"));

		Assert.Null(await RunAsync(combat));
		AssertSends(first);
		Assert.Equal(("1 2", ""), (_Driver.Of(first), _Driver.Of(second)));
		Assert.Equal("Combat, paused: Landing", State());
		// It sends already with the second line, before it hears the others.
		Until(() => first.Told.Count == 4, "Not everything was said.");
		Assert.Equal(["yield 1", "regain 1 on", "send", "resume"], first.Told);
		Assert.Equal(2, _Processes.Count);
		Assert.Empty(_Failures);
		Assert.Empty(_Lost);
		Assert.Empty(KeyEvents());
	}

	/// <summary>A button of its own pauses a profile: it stays the one that runs. The next one doesn't have that from it.</summary>
	[Fact]
	public async Task AButtonThatPauses_IsKnown_AndBelongsToItsProfile()
	{
		await RunAsync(Save("Combat", 1));
		var changes = 0;
		Supervisor.Changed += () => Interlocked.Increment(ref changes);
		Of("Combat")[0].PauseButton(true);
		Until(() => Supervisor.IsPausedByButton && Volatile.Read(ref changes) > 0, "Nobody heard of it.");
		Assert.Equal("Combat, paused: ", State());

		await RunAsync(Save("Landing", 1));
		Assert.False(Supervisor.IsPausedByButton);
		Of("Landing")[0].PauseButton(true);
		Until(() => Supervisor.IsPausedByButton, "Nobody heard of the second one.");
		Of("Landing")[0].PauseButton(false);
		Until(() => !Supervisor.IsPausedByButton, "Nobody heard of its end.");
	}

	/// <summary>Also without a device in common, the one that pauses has to say so before the other one sends.</summary>
	[Fact]
	public async Task ProfilesWithoutACommonOutput_StillWaitForEachOther()
	{
		await RunAsync(Save("Combat", 2));
		await RunAsync(Save("Landing", 1));
		Assert.Equal(["yield "], Of("Combat")[0].Told);
		Assert.Equal("2", _Driver.Of(Of("Combat")[0]));
		AssertSends(Of("Landing")[0]);
	}

	/// <summary>The next one may need what a profile holds that has been paused for a long time.</summary>
	[Fact]
	public async Task AThirdProfile_GetsItsOutputsFromBoth()
	{
		var (combat, landing, docking) = (Save("Combat", 1), Save("Landing", 2), Save("Docking", 1, 2));
		await RunAsync(combat);
		await RunAsync(landing);
		await RunAsync(docking);
		Assert.Equal("1 2", _Driver.Of(Of("Docking")[0]));
		Assert.Equal([landing, combat], Supervisor.Paused);

		await RunAsync(combat);
		Assert.Equal(("1", "", "2"), (_Driver.Of(Of("Combat")[0]), _Driver.Of(Of("Landing")[0]), _Driver.Of(Of("Docking")[0])));
		await RunAsync(landing);
		AssertSends(Of("Landing")[0]);
		Assert.Equal(3, _Processes.Count);
	}

	[Theory]
	[InlineData(nameof(Answer.Never), "“Combat” didn’t let go of VJoy1 and was ended. It goes on in Main, not in Landing.")]
	[InlineData(nameof(Answer.TooLate), "“Combat” didn’t let go of VJoy1 and was ended. It goes on in Main, not in Landing.")]
	[InlineData(nameof(Answer.NotEvenTheMode), "“Combat” didn’t let go of VJoy1 and was ended. It goes on in Main.")]
	public async Task AProfileThatDoesNotLetGo_IsEnded_BeforeTheNextOneStarts(string answer, string expected)
	{
		Create(canLend: true, patience: 100.Milliseconds);
		var (combat, landing) = (Save("Combat", 1, 2), Save("Landing", 1));
		_Next["Combat"] = process => process.ToYield = Enum.Parse<Answer>(answer);
		// Its keys are released before the next one starts, unless it has said at last that it did so itself.
		string[] released = answer == nameof(Answer.TooLate) ? [] : ["KeyUp A"];
		_Next["Landing"] = _ =>
		{
			Assert.True(Of("Combat")[0].HasEnded);
			Assert.Equal(released, KeyEvents());
		};
		await RunAsync(combat);
		await RunAsync(landing);

		AssertSends(Of("Landing")[0]);
		Assert.Equal(expected, Assert.Single(_Lost));
		Assert.Empty(_Failures);
		Assert.Equal("Landing, paused: Combat", State());

		// It still counts as paused, and starts at its beginning when its turn comes.
		await RunAsync(combat);
		Assert.Equal(2, Of("Combat").Length);
		Assert.Null(Of("Combat")[1].Command.Handover);
		AssertSends(Of("Combat")[1]);
		Assert.Equal([landing], Supervisor.Paused);
	}

	[Fact]
	public async Task AProfileThatDiesBetweenPausedAndGivenUp_IsReportedAsACrash()
	{
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		_Next["Combat"] = static process => process.ToYield = Answer.Dies;
		_Next["Landing"] = _ => Assert.Equal("KeyUp A", Assert.Single(KeyEvents()));
		await RunAsync(combat);
		await RunAsync(landing);

		AssertSends(Of("Landing")[0]);
		Until(() => !_Failures.IsEmpty, "Nobody was told.");
		Assert.Equal("Combat: The profile ended unexpectedly.", Assert.Single(_Failures));
		Assert.Empty(Supervisor.Paused);
		Assert.Empty(_Lost);
	}

	/// <summary>It had released everything, so nothing is released in the middle of what the other one presses.</summary>
	[Fact]
	public async Task AProfileThatDiesWhileItIsPaused_LeavesTheOtherOneAlone()
	{
		_Next["Combat"] = static process => process.ToYield = Answer.DiesAfterwards;
		await RunAsync(Save("Combat", 1));
		await RunAsync(Save("Landing", 1));

		Until(() => !_Failures.IsEmpty && Supervisor.Paused.IsEmpty, "The end was not noticed.");
		AssertSends(Of("Landing")[0]);
		Assert.Empty(KeyEvents());
	}

	/// <summary>Alt+Tab there and back at once: the one that is starting has everything it needs before it is asked for it.</summary>
	[Fact]
	public async Task GoingBack_WhileTheOtherOneIsJustStarting_WaitsForIt()
	{
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		_Next["Landing"] = static process => process.StartsLater = true;
		await RunAsync(combat);
		var there = RunAsync(landing);
		Until(() => Of("Landing").Length == 1, "Nothing was started.");
		var back = RunAsync(combat);
		Assert.Equal(["yield 1"], Of("Combat")[0].Told);

		Of("Landing")[0].Start();
		await there;
		Assert.Null(await back);

		AssertSends(Of("Combat")[0]);
		Assert.Equal(combat, Supervisor.Current);
		Assert.Equal(["yield 1"], Of("Landing")[0].Told);
		Assert.Equal(2, _Processes.Count);
	}

	[Fact]
	public async Task IfTheNextOneDoesNotStart_TheOldOneHasItsOutputsBack_AndStaysPaused()
	{
		var (combat, landing) = (Save("Combat", 1, 2), Save("Landing", 1));
		await RunAsync(combat);
		_Next["Landing"] = static process =>
		{
			process.StartsLater = true;
			process.Fail("The stick is missing.");
		};
		await RunAsync(landing);

		Assert.Equal("1 2", _Driver.Of(Of("Combat")[0]));
		Assert.Null(_Driver.Sender);
		Assert.Equal("none, paused: Combat", State());
		Until(() => !_Failures.IsEmpty, "Nobody was told.");
		Assert.Equal("Landing: The stick is missing.", Assert.Single(_Failures));

		await RunAsync(combat);
		AssertSends(Of("Combat")[0]);
	}

	/// <summary>Another program took the slot in the moment in which nobody had it.</summary>
	[Fact]
	public async Task AProfileThatCannotHaveItsOutputBack_StaysPaused_AndCanTryAgain()
	{
		var (combat, landing) = (Save("Combat", 1, 2), Save("Landing", 1));
		await RunAsync(combat);
		await RunAsync(landing);
		var first = Of("Combat")[0];
		_Driver.Wanted = 1;
		await Supervisor.StopAsync(landing).WaitAsync(Patience.Short, TestContext.Current.CancellationToken);

		for (var attempt = 0; attempt < 3; attempt++)
		{
			Assert.Equal("vJoy device 1 is already in use by another feeder.", await RunAsync(combat));
		}

		Assert.Null(_Driver.Sender);
		Assert.Equal("2", _Driver.Of(first));
		Assert.Equal("none, paused: Combat", State());
		// One claim when the other one stopped and one each time, and nothing else.
		Assert.Equal(["yield 1", "regain 1", "regain 1", "regain 1", "regain 1"], first.Told);
		Assert.Equal(2, _Processes.Count);
		Assert.Empty(_Failures);

		_Driver.Wanted = null;
		_Driver.Release([1], _Driver.Foreign);
		Assert.Null(await RunAsync(combat));
		AssertSends(first);
	}

	/// <summary>A game would see how a device is given up and taken back, so nobody is asked for that in vain.</summary>
	[Fact]
	public async Task WhileAnotherProgramHasOneOutput_NoPausedProfileIsAskedForTheOther()
	{
		var (combat, landing, docking) = (Save("Combat", 1, 2), Save("Landing", 1), Save("Docking", 2));
		await RunAsync(combat);
		await RunAsync(docking);
		await RunAsync(landing);
		_Driver.Wanted = 1;
		await Supervisor.StopAsync(landing).WaitAsync(Patience.Short, TestContext.Current.CancellationToken);
		for (var attempt = 0; attempt < 3; attempt++)
		{
			Assert.NotNull(await RunAsync(combat));
		}

		Assert.Equal(["yield "], Of("Docking")[0].Told);
		Assert.Equal("2", _Driver.Of(Of("Docking")[0]));

		_Driver.Wanted = null;
		_Driver.Release([1], _Driver.Foreign);
		Assert.Null(await RunAsync(combat));
		AssertSends(Of("Combat")[0]);
		Assert.Equal(["yield ", "yield 2"], Of("Docking")[0].Told);
	}

	/// <summary>What a profile says about its outputs while it is paused counts as long as no other one needs them.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task WhenTheRunningOneIsGone_ThePausedOnesHaveTheirOutputsAgain(bool crashes)
	{
		await RunAsync(Save("Combat", 1));
		await RunAsync(Save("Docking", 2));
		await RunAsync(Save("Landing", 1, 2));
		if (crashes)
		{
			Of("Landing")[0].End();
		}
		else
		{
			await Supervisor.StopAsync().WaitAsync(Patience.Short, TestContext.Current.CancellationToken);
		}

		Until(() => (_Driver.Of(Of("Combat")[0]), _Driver.Of(Of("Docking")[0])) == ("1", "2"), "They were not given back.");
		Assert.Null(_Driver.Sender);
		Assert.Equal("none, paused: Docking Combat", State());
	}

	/// <summary>It said where it was when it paused, so another process can go on from there.</summary>
	[Fact]
	public async Task APausedProfileThatDoesNotAnswerAnymore_GoesOnInANewProcess_InItsMode()
	{
		// Before that it has to answer within this time, also while builds keep every core busy.
		Create(canLend: true, patience: 500.Milliseconds);
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		_Next["Combat"] = static process => process.ToRegain = Answer.Never;
		await RunAsync(combat);
		await RunAsync(landing);
		await RunAsync(combat);

		var processes = Of("Combat");
		Assert.True(processes[0].HasEnded);
		Assert.Equal(["main", "landing"], RunnerMessage.ToHandover(processes[1].Command.Handover)!.Layers);
		AssertSends(processes[1]);
		Assert.Empty(_Lost);
		Assert.Empty(_Failures);
	}

	/// <summary>A uinput device can't be given up and taken back.</summary>
	[Fact]
	public async Task OnLinux_AProfileWhoseOutputIsNeeded_EndsAndGoesOnInANewProcess()
	{
		Create(canLend: false);
		var (combat, landing, docking) = (Save("Combat", 1), Save("Landing", 1), Save("Docking", 2));
		await RunAsync(combat);
		await RunAsync(landing);
		Assert.True(Of("Combat")[0].HasEnded);
		Assert.Equal([combat], Supervisor.Paused);
		Assert.Equal([landing], Supervisor.Open);

		await RunAsync(docking);
		Assert.False(Of("Landing")[0].HasEnded);

		await RunAsync(combat, new(IsPaused: true, HoldsInputBack: false));
		var second = Of("Combat")[1];
		Assert.Equal((true, "landing"), (second.Command.Steering.IsPaused, RunnerMessage.ToHandover(second.Command.Handover)!.Layers[^1]));
		Assert.True(Of("Landing")[0].HasEnded);
		Assert.Empty(_Lost);
		Assert.Empty(_Failures);
	}

	[Fact]
	public async Task AFileThatChangedWhileItsProfileWasPaused_IsReadWhenItGoesOn()
	{
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		await RunAsync(combat);
		await RunAsync(landing);
		File.WriteAllText(combat.Path, File.ReadAllText(combat.Path).Replace("\"key\": \"A\"", "\"key\": \"B\""));
		await RunAsync(combat);
		Until(() => Of("Combat")[0].Told.Count == 5, "Not everything was said.");
		Assert.Equal(["yield 1", "regain 1", "reload", "send", "resume"], Of("Combat")[0].Told);

		// Another device: its process can't go on with that, but the profile can.
		await RunAsync(landing);
		File.WriteAllText(combat.Path, File.ReadAllText(combat.Path).Replace("00000001-0000", "00000005-0000"));
		await RunAsync(combat);
		Assert.True(Of("Combat")[0].HasEnded);
		Assert.Equal("landing", RunnerMessage.ToHandover(Of("Combat")[1].Command.Handover)!.Layers[^1]);
		AssertSends(Of("Combat")[1]);
		Assert.Empty(_Failures);
	}

	/// <summary>The new version takes its place, paused. What another profile has now is not touched.</summary>
	[Fact]
	public async Task Apply_ToAPausedProfile_GivesItsProcessTheNewVersion()
	{
		var (combat, landing) = (Save("Combat", 1, 2), Save("Landing", 1));
		await RunAsync(combat);
		await RunAsync(landing);
		File.WriteAllText(combat.Path, File.ReadAllText(combat.Path).Replace("\"key\": \"A\"", "\"key\": \"B\""));
		Assert.True(Supervisor.CanTakeOver(combat));
		await Supervisor.ApplyAsync(combat).WaitAsync(Patience.Short, TestContext.Current.CancellationToken);

		var process = Assert.Single(Of("Combat"));
		Until(() => process.Told.Count == 2, "It wasn't told.");
		Assert.Equal(["yield 1", "reload"], process.Told);
		AssertSends(Of("Landing")[0]);
		Assert.Equal("Landing, paused: Combat", State());

		// Once: it has the file when it goes on.
		await RunAsync(combat);
		Until(() => process.Told.Count == 5, "It didn't go on.");
		Assert.Equal(["yield 1", "reload", "regain 1 on", "send", "resume"], process.Told);
		Assert.Equal(1, Supervisor.StartsOf(combat.Path));
	}

	/// <summary>Another device or output: the process ends, and the next one goes on where it was.</summary>
	[Fact]
	public async Task Apply_WithOtherDevices_ToAPausedProfile_KeepsWhereItWas()
	{
		var (combat, landing) = (Save("Combat", 1, 2), Save("Landing", 1));
		await RunAsync(combat);
		await RunAsync(landing);
		File.WriteAllText(combat.Path, File.ReadAllText(combat.Path).Replace("00000001-0000", "00000005-0000"));
		Assert.False(Supervisor.CanTakeOver(combat));
		await Supervisor.ApplyAsync(combat).WaitAsync(Patience.Short, TestContext.Current.CancellationToken);

		Assert.True(Assert.Single(Of("Combat")).HasEnded);
		AssertSends(Of("Landing")[0]);
		Assert.Equal("Landing, paused: Combat", State());
		Assert.Equal([landing], Supervisor.Open);
		// Without a process, there is no output that an Apply could let go of.
		Assert.True(Supervisor.CanTakeOver(combat));

		await RunAsync(combat);
		Assert.Equal("landing", RunnerMessage.ToHandover(Of("Combat")[1].Command.Handover)!.Layers[^1]);
		Assert.Equal(2, Supervisor.StartsOf(combat.Path));
		Assert.Empty(_Failures);
		Assert.Empty(_Lost);
	}

	/// <summary>The page looks at the file first, so this is one that somebody else has changed.</summary>
	[Fact]
	public async Task Apply_OfAFileWithProblems_LeavesThePausedProfileAsItIs()
	{
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		await RunAsync(combat);
		await RunAsync(landing);
		var good = File.ReadAllText(combat.Path);
		File.WriteAllText(combat.Path, good.Replace("\"layer\": \"main\"", "\"layer\": \"nowhere\""));
		await Supervisor.ApplyAsync(combat).WaitAsync(Patience.Short, TestContext.Current.CancellationToken);
		Assert.Single(_Failures);
		Assert.Equal(["yield 1"], Of("Combat")[0].Told);
		Assert.Equal([combat], Supervisor.Paused);
	}

	/// <summary>The user goes back to the program while the Apply waits for its turn.</summary>
	[Fact]
	public async Task Apply_WhileTheProfileGoesOn_StillArrives()
	{
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		_Next["Landing"] = static process => process.StartsLater = true;
		await RunAsync(combat);
		var there = RunAsync(landing);
		Until(() => Of("Landing").Length == 1, "Nothing was started.");
		var back = RunAsync(combat);
		File.WriteAllText(combat.Path, File.ReadAllText(combat.Path).Replace("\"key\": \"A\"", "\"key\": \"B\""));
		var applied = Supervisor.ApplyAsync(combat);
		Of("Landing")[0].Start();
		await Task.WhenAll(there, back, applied).WaitAsync(Patience.Short, TestContext.Current.CancellationToken);
		AssertSends(Of("Combat")[0]);
		Until(() => Of("Combat")[0].Told.Contains("reload"), "It has the old version.");
	}

	[Fact]
	public async Task TheListOfProfiles_CountsAPausedOneAsRunning_SoThatItsEditsWaitForApply()
	{
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		var docking = Save("Docking", 2);
		var store = new ProfileStore(new(_Folder), () => Supervisor.Running) { Paused = () => Supervisor.Paused, Starts = Supervisor.StartsOf };
		await RunAsync(combat);
		await RunAsync(landing);
		Assert.Equal(["Combat", "Landing"], store.List().Where(static profile => profile.IsRunning).Select(static profile => profile.Id).Order());

		Assert.True(Supervisor.Tune(combat, new("curve", new Dictionary<string, double>())));
		Assert.False(Supervisor.Tune(docking, new("curve", new Dictionary<string, double>())));
		await Supervisor.StopAsync(combat).WaitAsync(Patience.Short, TestContext.Current.CancellationToken);
		Assert.Equal(["Landing"], store.List().Where(static profile => profile.IsRunning).Select(static profile => profile.Id));
	}

	[Fact]
	public async Task StopOne_LeavesTheOthers_AndStopAllStopsAll()
	{
		var (combat, landing, docking) = (Save("Combat", 1), Save("Landing", 2), Save("Docking", 3));
		await RunAsync(combat);
		await RunAsync(landing);
		await RunAsync(docking);

		await Supervisor.StopAsync(combat).WaitAsync(Patience.Short, TestContext.Current.CancellationToken);
		Assert.Equal("Docking, paused: Landing", State());
		Assert.Equal([true, false, false], _Processes.Select(static process => process.HasEnded));

		await Supervisor.StopAsync().WaitAsync(Patience.Short, TestContext.Current.CancellationToken);
		Assert.Equal("none, paused: Landing", State());

		await RunAsync(docking);
		await Supervisor.StopAllAsync().WaitAsync(Patience.Short, TestContext.Current.CancellationToken);
		Assert.Equal("none, paused: ", State());
		Assert.All(_Processes, static process => Assert.True(process.HasEnded));
		Assert.Empty(_Failures);
	}

	/// <summary>As the app does it today: the old one ends.</summary>
	[Fact]
	public async Task SwitchTo_StillStopsTheOldOne()
	{
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		await RunAsync(combat);
		await Supervisor.SwitchToAsync(landing, default).WaitAsync(Patience.Short, TestContext.Current.CancellationToken);
		Assert.Equal([RunnerMessage.StopCommand], Of("Combat")[0].Told);
		Assert.Empty(Supervisor.Paused);
	}

	[Fact]
	public async Task TheDriverIsNotAskedAboutWhatAPausedProfileHolds()
	{
		var clock = new ManualTimers();
		using var outputs = new RunningOutputs(Supervisor, clock);
		await RunAsync(Save("Combat", 1, 2));
		await RunAsync(Save("Landing", 1, 3));
		clock.Pass(RunningOutputs.Pause + 1.Milliseconds);
		Assert.Equal([1u, 2u, 3u], outputs.NotToAsk!.Order());
	}

	[Theory]
	[InlineData(new uint[0], "landing", false, "“Combat” didn’t let go of its outputs and was ended. It goes on in Main, not in Landing.")]
	[InlineData(new uint[] { 7 }, "main", false, "“Combat” didn’t let go of its outputs and was ended.")]
	[InlineData(new uint[] { 1, 2 }, "main", false, "“Combat” didn’t let go of VJoy1 and VJoy2 and was ended.")]
	[InlineData(new uint[] { 1, 2, 3 }, "landing", true, "“Combat” didn’t let go of VJoy1, VJoy2 and VJoy3 and was ended.")]
	public void TheNotice_SaysWhatWasLost(uint[] ids, string mode, bool keepsState, string expected) =>
		Assert.Equal(expected, ProfileSupervisor.WhyEnded("Combat", ProfileJson.Parse(Text("Combat", [1, 2, 3])), [..ids], mode, keepsState));
}
