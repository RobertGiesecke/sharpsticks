using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

// Moments in which two things happen at once: an Apply, a build, a new file name, a process that can't even be killed.
public sealed partial class SeveralProfilesTests
{
	/// <summary>Only reached by a fault here, so it is shorter than <see cref="Patience.Short"/>.</summary>
	private static readonly TimeSpan _Soon = TimeSpan.FromSeconds(10);

	/// <summary>A process whose parent can't get through to it: it hears a line later, or can't be killed.</summary>
	private sealed class Shielded(Played inner) : IRunnerProcess
	{
		private Late? _Input;

		/// <summary>The lines that wait for <see cref="Opened"/>, and everything after them.</summary>
		public Func<string, bool> Waits { get; set; } = static _ => false;

		public ManualResetEventSlim Opened { get; } = new();
		public ManualResetEventSlim IsWaiting { get; } = new();
		public bool CanBeKilled { get; init; } = true;

		/// <summary>The system doesn't even try.</summary>
		public bool IsKillRefused { get; init; }

		public TextWriter Input => _Input ??= new(this, inner.Input);
		public TextReader Output => inner.Output;
		public TextReader Errors => inner.Errors;
		public Task WaitForExitAsync() => inner.WaitForExitAsync();

		public void Kill()
		{
			if (IsKillRefused)
			{
				throw new System.ComponentModel.Win32Exception(5);
			}

			if (CanBeKilled)
			{
				inner.Kill();
			}
			else
			{
				inner.StayKilled();
			}
		}

		public void Dispose() => inner.Dispose();

		private sealed class Late(Shielded shield, TextWriter input) : StringWriter
		{
			public override void WriteLine(string? value)
			{
				if (shield.Waits(value!))
				{
					shield.IsWaiting.Set();
					shield.Opened.Wait(Patience.Short);
				}

				input.WriteLine(value);
			}
		}
	}

	/// <summary>The program of a profile with code of its own takes a while to build.</summary>
	private sealed class SlowHosts : IProfileHosts
	{
		public TaskCompletionSource? Building { get; set; }

		/// <summary>The build ends with this error.</summary>
		public string? Error { get; set; }

		/// <summary>The profile whose program isn't ready.</summary>
		public required string For { get; init; }

		public async Task<ProfileHost> GetAsync(LoadedProfile profile)
		{
			if (Building is { } building && profile.Document.Id == For)
			{
				await building.Task;
			}

			if (Error is { } error && profile.Document.Id == For)
			{
				throw new ProfileException([new() { Severity = ProblemSeverity.Error, Code = "custom.build", Path = string.Empty, Message = error }]);
			}

			return ProfileHost.Own;
		}

		public ProfileHost? TryGet(LoadedProfile profile) => ProfileHost.Own;

		event Action<CustomBuildReport>? IProfileHosts.Changed
		{
			add { }
			remove { }
		}
	}

	private ProfileSupervisor Create(IProfileHosts? hosts = null, Func<Played, IRunnerProcess>? shield = null, TimeSpan? patience = null,
		TimeSpan? startPatience = null, Func<HostProgram, System.Collections.Immutable.ImmutableArray<ProfileDocument>, Task>? releaseExtensions = null)
	{
		var supervisor = new ProfileSupervisor(command => Launch(command) is Played played ? shield?.Invoke(played) ?? played : throw new InvalidOperationException(), _Keys, hosts)
		{
			CanLendOutputs = true,
			LendTimeout = patience ?? Patience.Short,
			KillTimeout = patience ?? Patience.Short,
			StopTimeout = patience ?? 3.Seconds,
			StartTimeout = startPatience ?? Patience.Short,
			ReleaseButtons = CleanAsync,
			ReleaseExtensions = releaseExtensions,
			Clock = _Clock,
		};
		supervisor.Failed += (entry, message) => _Failures.Enqueue($"{entry.Name}: {message}");
		supervisor.ApplyFailed += (entry, message) => _Failures.Enqueue($"{entry.Name}: {message}");
		supervisor.StateLost += (_, message) => _Lost.Enqueue(message);
		return _Started = supervisor;
	}

	private static void Change(ProfileEntry entry, string old, string changed) => File.WriteAllText(entry.Path, File.ReadAllText(entry.Path).Replace(old, changed));

	/// <summary>The file has another key since the process was started. That one is down when it hangs.</summary>
	[Fact]
	public async Task AfterAnApply_TheKeysOfTheNewStateAreReleased_WhenTheProcessHasToBeEnded()
	{
		Create(canLend: true, patience: 100.Milliseconds);
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		await RunAsync(combat);
		Change(combat, "\"key\": \"A\"", "\"key\": \"B\"");
		await Supervisor.SwitchToAsync(combat).WaitAsync(Patience.Short, Cancelled);
		Until(() => Of("Combat")[0].Told.Contains(RunnerMessage.ReloadCommand), "It wasn't told.");

		await RunAsync(landing);
		Assert.Contains("KeyUp B", KeyEvents());
	}

	/// <summary>The build for an Apply takes a while, and the user goes on somewhere else in the meantime.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task AnApplyThatHadToWait_LeavesTheProfile_AsTheProgramsWantItNow(bool toTheGame)
	{
		var hosts = new SlowHosts { For = "Combat" };
		Create(hosts);
		var combat = Follow("Combat", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		if (toTheGame)
		{
			// Applied in the editor, where its keys are held back.
			_Programs.Focus("msedge.exe");
			automation.EditorFocus(this, "Combat");
		}

		await SettleAsync(automation);
		Assert.Equal(new(IsPaused: false, HoldsInputBack: toTheGame), Supervisor.Steering);

		hosts.Building = new(TaskCreationOptions.RunContinuationsAsynchronously);
		var applied = Supervisor.SwitchToAsync(combat);
		_Programs.Focus(toTheGame ? "Combat.exe" : "explorer.exe");
		await SettleAsync(automation);
		_Clock.Pass(automation.PauseDelay);
		await SettleAsync(automation);
		var wanted = new RunSteering(IsPaused: !toTheGame, HoldsInputBack: false);
		Assert.Equal(wanted, Supervisor.Steering);

		hosts.Building.SetResult();
		await applied.WaitAsync(Patience.Short, Cancelled);
		Assert.Equal(wanted, Supervisor.Steering);
	}

	/// <summary>The Apply comes while the profile is still the one that runs, but already makes room.</summary>
	[Fact]
	public async Task AnApplyOfTheProfileThatIsJustPausing_DoesNotEndTheOneThatFollows()
	{
		Shielded? first = null;
		Create(shield: played => played.Name == "Combat" ? first = new(played) : played);
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		await RunAsync(landing);
		await RunAsync(combat);

		first!.Waits = static line => line.StartsWith(RunnerMessage.YieldCommand, StringComparison.Ordinal);
		var switched = RunAsync(landing);
		Assert.True(first.IsWaiting.Wait(Patience.Short, Cancelled));
		Assert.Equal(combat, Supervisor.Running);
		var applied = Supervisor.SwitchToAsync(combat);
		first.Opened.Set();
		await switched;
		await applied.WaitAsync(Patience.Short, Cancelled);

		Assert.False(Only("Landing").HasEnded, "The profile whose program is in front was stopped, and its mode is lost.");
		Assert.Equal("Landing, paused: Combat", State());
	}

	/// <summary>Its program came to the front, and has to be built first. Until then the old one goes on, with a program in front that isn't its own.</summary>
	[Fact]
	public async Task WhileTheNextProfileIsBuilt_TheRunningOnePauses_AndCanBeStopped()
	{
		var hosts = new SlowHosts { For = "Landing", Building = new(TaskCreationOptions.RunContinuationsAsynchronously) };
		Create(hosts);
		Follow("Combat", 1);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		AssertSends(Only("Combat"));
		try
		{
			_Programs.Start("Landing.exe");
			_Clock.Pass(automation.PauseDelay);
			var pauses = SpinWait.SpinUntil(() => _Driver.Sender is null, _Soon);
			var stopped = automation.StopByHandAsync("Combat");
			var stops = await Task.WhenAny(stopped, Task.Delay(_Soon, Cancelled)) == stopped;
			Assert.Equal((true, true), (pauses, stops));
		}
		finally
		{
			hosts.Building.SetResult();
			await SettleAsync(automation);
		}
	}

	/// <summary>An Apply of the one that still runs counts as the newer wish, and nobody asks for the other one again.</summary>
	[Fact]
	public async Task AnApplyWhileTheNextProfileIsBuilt_DoesNotCancelIt()
	{
		var hosts = new SlowHosts { For = "Landing", Building = new(TaskCreationOptions.RunContinuationsAsynchronously) };
		Create(hosts);
		var combat = Follow("Combat", 1);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await Supervisor.SwitchToAsync(combat).WaitAsync(Patience.Short, Cancelled);
		hosts.Building.SetResult();

		Assert.True(SpinWait.SpinUntil(() => Supervisor.Current?.Name == "Landing", _Soon), $"{State()}, and the status of Landing is {automation.StatusOf("Landing").State}.");
	}

	/// <summary>A file that gets another name in Explorer is still the same profile, by its id.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task AProfileWhoseFileHasAnotherName_DoesNotGetASecondProcess(bool whilePaused)
	{
		Follow("Combat", 1);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		if (whilePaused)
		{
			_Programs.Start("Landing.exe");
			await SettleAsync(automation);
		}

		var path = Path.Combine(_Folder, "Strike.sharpsticks.json");
		File.Move(_Entries[0].Path, path);
		_Entries[0] = _Entries[0] with { Path = path };
		automation.Refresh();
		_Programs.Focus("Combat.exe");
		await SettleAsync(automation);

		Assert.Equal("Combat", Supervisor.Current?.Name);
		Assert.DoesNotContain(Supervisor.Paused, static entry => entry.Id == "Combat");
		Assert.Single(_Processes, static process => process.Name != "Landing" && !process.HasEnded);
	}

	/// <summary>A process that hangs in a driver stays, whatever is done to it. The app must not wait for it under its gate.</summary>
	[Fact]
	public async Task AProcessThatCannotBeKilled_BlocksNeitherTheOthers_NorTheEndOfTheApp()
	{
		Create(shield: static played => played.Name == "Combat" ? new Shielded(played) { CanBeKilled = false } : played, patience: 100.Milliseconds);
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 2));
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		await RunAsync(combat);
		var switched = Supervisor.PauseAndSwitchToAsync(landing, default);
		var hasSwitched = await Task.WhenAny(switched, Task.Delay(_Soon, Cancelled)) == switched;
		var ended = Supervisor.StopAllAsync();
		var hasEnded = await Task.WhenAny(ended, Task.Delay(_Soon, Cancelled)) == ended;

		// Whatever comes of the switch, nobody sends next to it.
		Only("Combat").End();
		await switched.WaitAsync(Patience.Short, Cancelled);
		await ended.WaitAsync(Patience.Short, Cancelled);
		Assert.Equal((true, true), (hasSwitched, hasEnded));
	}

	/// <summary>Its process had to end, because its devices have changed. Another program has the slot just now.</summary>
	[Fact]
	public async Task APausedProfileWithoutAProcess_AlsoWaitsForItsOutput_AndKeepsItsMode()
	{
		var combat = Follow("Combat", 1);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		Change(combat, "00000001-0000", "00000005-0000");
		automation.FileChanged("Combat");
		_Driver.Wanted = 1;
		_Programs.End("Landing.exe");
		_Programs.Focus("Combat.exe");
		await SettleAsync(automation);
		await SettleAsync(automation);

		_Driver.Wanted = null;
		_Driver.Release([1], _Driver.Foreign);
		_Clock.Pass(automation.RetryDelay);
		await SettleAsync(automation);
		await SettleAsync(automation);
		var last = Of("Combat")[^1];
		Assert.True(_Driver.Sender == last, $"{State()}, and the status is {automation.StatusOf("Combat").State}.");
		Assert.Equal("landing", RunnerMessage.ToHandover(last.Command.Handover)?.Layers[^1]);
	}

	/// <summary>The user applies code that doesn't compile. What runs or is paused with the old one goes on with that.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task AnApplyThatCannotBeBuilt_LeavesTheOldProcess(bool whilePaused)
	{
		var hosts = new SlowHosts { For = "Combat" };
		Create(hosts);
		var combat = Follow("Combat", 1);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		if (whilePaused)
		{
			_Programs.Start("Landing.exe");
			await SettleAsync(automation);
		}

		hosts.Error = "Pitch.cs(3): ; expected";
		automation.FileChanged("Combat");
		var applied = whilePaused ? Supervisor.ApplyAsync(combat) : Supervisor.SwitchToAsync(combat);
		await applied.WaitAsync(Patience.Short, Cancelled);
		await SettleAsync(automation);

		Assert.Contains("Pitch.cs(3)", Assert.Single(_Failures));
		Assert.False(Only("Combat").HasEnded, "It was stopped, and its mode is lost.");
	}

	/// <summary>The focus leaves while the new process opens its devices. It knows that before it presses anything.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task AProcessThatTakesThePlaceOfAnother_IsSteeredBeforeItRuns(bool pauses)
	{
		var combat = Save("Combat", 1);
		await RunAsync(combat, new(IsPaused: !pauses, HoldsInputBack: false));
		Change(combat, "00000001-0000", "00000005-0000");
		_Next["Combat"] = static process => process.StartsLater = true;
		var applied = Supervisor.ApplyAsync(combat);
		Until(() => Of("Combat").Length == 2, "No new process was started.");
		var next = Of("Combat")[1];
		// Without letting go of what is held down, so it is not started paused to be told later that it runs.
		Assert.Equal(!pauses, next.Command.Steering.IsPaused);
		Supervisor.Steer(new(IsPaused: pauses, HoldsInputBack: false));
		Until(() => next.Told.Contains(pauses ? RunnerMessage.PauseCommand : RunnerMessage.ResumeCommand), "It wasn't told.");

		next.Start();
		await applied.WaitAsync(Patience.Short, Cancelled);
		Assert.Equal(pauses ? null : next, _Driver.Sender);
		Assert.Equal(pauses, Supervisor.Steering.IsPaused);
		Assert.True(Of("Combat")[0].HasEnded);
	}

	/// <summary>Nothing has a process yet, and the file is changed once more while the program is built. The one from before isn't for that.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task AStartThatHadToWait_AsksAgain_IfTheFileHasChanged(bool fails)
	{
		var hosts = new HostsByState();
		Create(hosts);
		var combat = Save("Combat", 1);
		var build = hosts.Build(KeyA);
		hosts.Build(KeyB).SetResult(new() { Program = new("new.exe") });
		var started = Supervisor.SwitchToAsync(combat);
		Change(combat, KeyA, KeyB);
		if (fails)
		{
			build.SetException(Broken("Pitch.cs(3): ; expected"));
		}
		else
		{
			build.SetResult(new() { Program = new("old.exe") });
		}

		await started.WaitAsync(Patience.Short, Cancelled);
		Assert.Equal("new.exe", Only("Combat").Command.Host?.File);
		Assert.Empty(_Failures);
	}

	/// <summary>The file has a problem, so there is nothing to build, and nothing is stopped for it either.</summary>
	[Fact]
	public async Task TheOnePickedByHandHasAProblem_TheOneThatRunsGoesOn()
	{
		_Entries.AddRange([Save("Combat", 1), Save("Landing", 1)]);
		Change(_Entries[1], "\"layer\": \"main\"", "\"layer\": \"nowhere\"");
		using var automation = Automate();
		await automation.RunByHandAsync("Combat").WaitAsync(Patience.Short, Cancelled);
		await automation.RunByHandAsync("Landing").WaitAsync(Patience.Short, Cancelled);
		await SettleAsync(automation);
		Assert.Single(_Failures);
		AssertSends(Only("Combat"));
		Assert.Equal((ProfileRunState.Running, ProfileRunState.Blocked), (automation.StatusOf("Combat").State, automation.StatusOf("Landing").State));
		Assert.False(automation.IsAutomatic);
	}

	/// <summary>The app doesn't wait until a profile has opened its devices, only to stop it then.</summary>
	[Fact]
	public async Task TheAppEndsWhileAProfileStarts_AndDoesNotWaitForIt()
	{
		var combat = Save("Combat", 1);
		_Next["Combat"] = static process => process.StartsLater = true;
		var started = RunAsync(combat);
		Until(() => Of("Combat").Length == 1, "Nothing was started.");
		await Supervisor.EndAsync().WaitAsync(_Soon, Cancelled);
		await started;
		Assert.True(Only("Combat").HasEnded);
		Assert.Empty(_Failures);
	}

	/// <summary>"Stop" means the one that ran last, if all are paused. A new process for another one doesn't change that.</summary>
	[Fact]
	public async Task AnApplyThatNeedsAnotherProcess_DoesNotChangeWhichOneRanLast()
	{
		var (combat, landing, docking) = (Save("Combat", 1), Save("Landing", 2), Save("Docking", 3));
		await RunAsync(combat);
		await RunAsync(landing);
		await RunAsync(docking);
		Change(combat, "00000001-0000", "00000005-0000");
		await Supervisor.ApplyAsync(combat).WaitAsync(Patience.Short, Cancelled);
		Assert.True(Only("Combat").HasEnded);
		Assert.Equal([landing, combat], Supervisor.Paused);
	}
}
