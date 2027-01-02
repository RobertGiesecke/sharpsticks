using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What runs beside a setup: when it starts and ends, and what becomes of one that doesn't work.</summary>
public sealed class RunningCompanionsTests
{
	private static readonly DeviceFacts _Stick = new() { ProductName = "Stick", IsConnected = true };
	private static readonly CompanionRequest _Request = new() { ProfileName = "Test", Devices = [_Stick] };

	private readonly List<string> _Said = [];

	/// <summary>Does what a test says.</summary>
	private sealed class MadeUp(string name, List<string> said) : IProfileCompanion, IDisposable, IReportsProblem
	{
		public Func<CompanionAnswer>? Answer { get; init; }
		public bool IsNeeded { get; init; }
		public string? Problem { get; set; }
		public bool IsFault => true;
		public CompanionRequest? Asked { get; private set; }

		public CompanionAnswer Start(CompanionRequest request)
		{
			Asked = request;
			Say("starts");
			return Answer?.Invoke() ?? CompanionAnswer.Ready(this);
		}

		public void Dispose() => Say("ends");

		private void Say(string what)
		{
			lock (said)
			{
				said.Add($"{name} {what}");
			}
		}
	}

	private MadeUp New(string name, Func<CompanionAnswer>? answer = null, bool isNeeded = false) => new(name, _Said) { Answer = answer, IsNeeded = isNeeded };
	private static WantedCompanion Want(IProfileCompanion companion, string key = "a", string? state = null) => new(companion) { Key = key, Name = key.ToUpperInvariant(), State = state };

	private static string[] Problems(RunningCompanions running)
	{
		var problems = new List<PartProblem>();
		running.ReadProblems(problems);
		return [..problems.Select(static problem => $"{((CompanionPart)problem.Part).Key}: {problem.Text}")];
	}

	[Fact]
	public void AGoodOne_GetsTheDevices_AndEndsLast()
	{
		var (first, second) = (New("first"), New("second"));
		using (var running = new RunningCompanions())
		{
			running.Follow([Want(first, "a"), Want(second, "b")], _Request);

			Assert.Equal(["first starts", "second starts"], _Said.Order());
			Assert.Equal(("Test", "Stick"), (first.Asked!.ProfileName, Assert.Single(second.Asked!.Devices).ProductName));
			Assert.Empty(Problems(running));
			_Said.Clear();
			// It may go wrong later.
			second.Problem = "The driver is gone.";
			Assert.Equal(["b: The driver is gone."], Problems(running));
		}

		Assert.Equal(["second ends", "first ends"], _Said);
	}

	[Fact]
	public void OneThatFailsOrThrows_SaysSo_AndTheOthersWork()
	{
		using var running = new RunningCompanions();
		running.Follow([Want(New("bad", static () => CompanionAnswer.Failed("There is no driver.")), "a"), Want(New("broken", static () => throw new InvalidOperationException("Oh")), "b"), Want(New("good"), "c")], _Request);

		Assert.Equal(["a: There is no driver.", "b: Oh"], Problems(running));
		Assert.Null(running.FindNeededProblem());
	}

	[Fact]
	public void ANeededOneThatFails_KeepsTheSetupFromRunning()
	{
		using var running = new RunningCompanions();
		running.Follow([Want(New("bad", static () => CompanionAnswer.Failed("There is no driver."), isNeeded: true))], _Request);
		Assert.Equal(("A", "There is no driver."), running.FindNeededProblem());
	}

	/// <summary>A setup doesn't wait forever, and what comes too late isn't lost.</summary>
	[Fact]
	public async Task ASlowOne_IsSaidToBeLate_UntilItAnswers()
	{
		using var gate = new ManualResetEventSlim();
		var slow = New("slow");
		var waits = New("slow", () =>
		{
			gate.Wait(Patience.Limit);
			return CompanionAnswer.Ready(slow);
		});
		var running = new RunningCompanions();
		running.Follow([Want(waits)], _Request, TimeSpan.Zero);
		Assert.Equal(["a: A hasn’t answered yet."], Problems(running));

		gate.Set();
		await UntilAsync(() => Problems(running) is []);
		running.Dispose();
		Assert.Equal(["slow starts", "slow ends"], _Said);
	}

	[Fact]
	public async Task OneThatAnswersAfterTheEnd_IsEndedThen()
	{
		using var gate = new ManualResetEventSlim();
		var slow = New("slow");
		var running = new RunningCompanions();
		running.Follow([Want(New("slow", () =>
		{
			gate.Wait(Patience.Limit);
			return CompanionAnswer.Ready(slow);
		}))], _Request, TimeSpan.Zero);
		running.Dispose();
		gate.Set();
		await UntilAsync(() =>
		{
			lock (_Said)
			{
				return _Said.Contains("slow ends");
			}
		});
	}

	[Fact]
	public void WithTheSameSettings_ItGoesOn_AndWithOthersTheOldOneEndsFirst()
	{
		using var running = new RunningCompanions();
		running.Follow([Want(New("first"), state: "1")], _Request);
		running.Follow([Want(New("unused"), state: "1")], _Request with { ProfileName = "Renamed", Devices = [_Stick with { Name = "Left" }] });
		Assert.Equal(["first starts"], _Said);

		running.Follow([Want(New("second"), state: "2")], _Request);
		Assert.Equal(["first starts", "first ends", "second starts"], _Said);

		running.Follow([Want(New("third"), state: "2")], _Request with { Devices = [] });
		Assert.Equal(["second ends", "third starts"], _Said[3..]);
	}

	// ---- In a profile ---------------------------------------------------------------------------

	private static readonly LoadedProfile _Profile = Load(Json(AxisRoute()));

	private static T Build<T>(ImmutableArray<WantedCompanion> wanted, RunningCompanions? kept, Func<RunningCompanions?, T> build, Func<ImmutableArray<AvailableInputDevice>>? connected = null)
	{
		var ids = DeviceMatching.AssignIds(_Profile.Devices, DeviceMatching.CurrentPlatform);
		return ProfileCompanions.Build(_Profile, ProfileCompiler.Compile(_Profile, ids) with { Companions = wanted }, ids, connected ?? (static () => []), kept, build);
	}

	[Fact]
	public void WithoutOne_NothingIsAskedOrMade() =>
		Assert.Null(Build([], null, static running => running, static () => throw new InvalidOperationException("Nobody needs the devices.")));

	[Fact]
	public void AStateThatFails_LeavesWhatRanBefore()
	{
		using var kept = new RunningCompanions();
		Build([Want(New("first"), state: "1")], kept, static _ => 0);
		_Said.Clear();

		var problem = Assert.Throws<RunObstacleException>(() => Build([Want(New("second", static () => CompanionAnswer.Failed("No."), isNeeded: true), state: "2")], kept, static _ => 0));
		Assert.Equal("No.", problem.Obstacle.Sentence);
		Assert.Throws<InvalidOperationException>(() => Build([], kept, static int (_) => throw new InvalidOperationException()));

		Assert.Equal(["first ends", "second starts", "first starts", "first ends", "first starts"], _Said);
		Assert.Equal("1", Assert.Single(kept.Now.Wanted).State);
	}

	[Fact]
	public void TheOnesOfARuntime_EndAfterItsDevicesAreClosed()
	{
		using var fakes = new FakeDeviceManager();
		var companions = new RunningCompanions();
		companions.Follow([Want(New("a", static () => CompanionAnswer.Failed("No.")), "a"), Want(New("b"), "b")], _Request);
		var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "Test", ConnectedDevices = [], OutputDeviceFactory = fakes.OutputDeviceFactory, TimeSource = fakes.TimeSource, InputSynthesizer = new FakeInputSynthesizer(), HostInput = fakes.HostInput,
			Routes = [], Companions = companions,
		});
		_Said.Clear();

		var problems = new List<PartProblem>();
		Assert.True(((ITraceableRuntime)runtime).HasProblemReporters);
		((ITraceableRuntime)runtime).ReadProblems(problems);
		Assert.Equal("No.", Assert.Single(problems).Text);
		runtime.Dispose();
		Assert.Equal(["b ends"], _Said);
	}

	// ---- The devices ----------------------------------------------------------------------------

	[Theory]
	[InlineData(@"\\?\hid#vid_1234&pid_00ab#7&1a2b&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", @"HID\VID_1234&PID_00AB\7&1A2B&0&0000")]
	[InlineData("/dev/input/event4", null)]
	[InlineData(@"\\?\hid", null)]
	[InlineData(null, null)]
	public void TheInstancePath_ComesFromThePathOfTheInterface(string? path, string? expected) => Assert.Equal(expected, DeviceFactsOf.InstancePathOf(path));

	[Fact]
	public void AConnectedDevice_HasItsNumbers_AndAMissingOneHasNoPath()
	{
		var product = ProductGuidEncoder.Encode(0x1234, 0xab);
		var there = DeviceFactsOf.Connected(new() { ProductName = "Stick", ProductGuid = product, InstanceGuid = Guid.NewGuid(), Path = @"\\?\hid#vid_1234&pid_00ab#7#{0}", ButtonCount = 3 }, "Left");
		Assert.Equal((0x1234, 0xab, "Left", true, @"HID\VID_1234&PID_00AB\7"), (there.Vendor, there.Product, there.Name, there.IsConnected, there.InstancePath));
		var missing = DeviceFactsOf.Missing(new() { ProductName = "Stick", ProductGuid = product }, null);
		Assert.Equal((0x1234, false, null), (missing.Vendor, missing.IsConnected, missing.Path));
	}

	private static async Task UntilAsync(Func<bool> isDone)
	{
		for (var begin = TimeProvider.System.GetTimestamp(); !isDone() && TimeProvider.System.GetElapsedTime(begin) < Patience.Limit;)
		{
			await Task.Delay(5, TestContext.Current.CancellationToken);
		}

		Assert.True(isDone());
	}
}
