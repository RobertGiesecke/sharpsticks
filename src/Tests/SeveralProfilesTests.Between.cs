using System.Collections.Concurrent;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

// The gate isn't held during a build or for a process that can't be ended, so more can happen in between.
public sealed partial class SeveralProfilesTests
{
	/// <summary>Its program is still in front. Whoever sees that nothing runs anymore must know already that the profile can't.</summary>
	[Theory]
	[InlineData("can't have its output", "Combat: Another program uses VJoy1.")]
	[InlineData("crashes", "Combat: The profile ended unexpectedly.")]
	[InlineData("hangs at its start", "Combat: The profile did not start in time.")]
	public async Task AProfileThatFails_IsNotStartedOnceMore(string how, string expected)
	{
		var hangs = how == "hangs at its start";
		if (hangs)
		{
			Create(shield: static played => new Shielded(played) { CanBeKilled = false }, patience: 100.Milliseconds, startPatience: 100.Milliseconds);
			_Next["Combat"] = static process => process.StartsLater = true;
		}

		Follow("Combat", 1);
		if (how == "can't have its output")
		{
			_Driver.Claim([1], _Driver.Foreign);
		}

		using var automation = Automate();
		var wasFree = false;
		Supervisor.Failed += (_, _) => wasFree |= Supervisor.Running is null;
		// The automation hears of the change before this, and gets the time to start it again.
		Supervisor.Changed += () =>
		{
			if (Supervisor.Running is null && _Failures.IsEmpty && Of("Combat") is [{ HasEnded: true }])
			{
				SpinWait.SpinUntil(() => Of("Combat").Length > 1, Patience.Short);
			}
		};
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		if (how == "crashes")
		{
			AssertSends(Only("Combat"));
			Only("Combat").End();
		}

		Until(() => !_Failures.IsEmpty && Supervisor.Running is null, "Nobody was told.");
		await SettleAsync(automation);
		await SettleAsync(automation);
		Only("Combat");
		Assert.Equal(expected, Assert.Single(_Failures));
		Assert.False(wasFree);
		Assert.Equal(ProfileRunState.Blocked, automation.StatusOf("Combat").State);
		if (hangs)
		{
			Only("Combat").End();
		}
	}

	/// <summary>Whoever waits for a profile to run can pause it before everything about its start is done. It is asked for its outputs, and nothing else.</summary>
	[Fact]
	public async Task PausedInTheMomentInWhichItRuns_ItIsNotAskedTwiceWhereItIs()
	{
		// Between the news that it runs and the end of its start: the values for the editors ask for this.
		Supervisor.ReportTo(new(id =>
		{
			if (ProfileIds.Comparer.Equals(id, "combat"))
			{
				Assert.True(SpinWait.SpinUntil(() => Of("Combat")[0].Told.Contains("yield 1"), Patience.Short));
			}

			return 0;
		}), static _ => null);
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		await RunAsync(combat);
		await RunAsync(landing);
		Assert.Null(await RunAsync(combat));
		var process = Assert.Single(Of("Combat"));
		Until(() => process.Told.Contains("resume"), "It doesn't go on.");
		Assert.Equal(["yield 1", "regain 1 on", "send", "resume"], process.Told);
		Assert.Empty(_Failures);
	}

	/// <summary>Each state of a profile has a build of its own, as with packages in another version.</summary>
	private sealed class HostsByState : IProfileHosts
	{
		/// <summary>By a part of the file. Every other state is ready, with the program of the app.</summary>
		public ConcurrentDictionary<string, TaskCompletionSource<ProfileHost>> Builds { get; } = [];

		public TaskCompletionSource<ProfileHost> Build(string part) => Builds.GetOrAdd(part, static _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

		public Task<ProfileHost> GetAsync(LoadedProfile profile)
		{
			var text = ProfileJson.Write(profile.Document);
			return Builds.FirstOrDefault(build => text.Contains(build.Key, StringComparison.Ordinal)).Value?.Task ?? Task.FromResult(ProfileHost.Own);
		}

		public ProfileHost? TryGet(LoadedProfile profile) => GetAsync(profile) is { IsCompletedSuccessfully: true } ready ? ready.Result : null;

		event Action<CustomBuildReport>? IProfileHosts.Changed
		{
			add { }
			remove { }
		}
	}

	private const string KeyA = "\"key\": \"A\"";
	private const string KeyB = "\"key\": \"B\"";
	private const string KeyC = "\"key\": \"C\"";

	private static ProfileException Broken(string text) =>
		new([new() { Severity = ProblemSeverity.Error, Code = "custom.build", Path = string.Empty, Message = text }]);

	/// <summary>It has said goodbye with everything released, and then hangs in the end of a driver's library.</summary>
	private sealed class Lingering(Played inner) : IRunnerProcess
	{
		public TaskCompletionSource Gone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public TextWriter Input => inner.Input;
		public TextReader Output => inner.Output;
		public TextReader Errors => inner.Errors;
		public Task WaitForExitAsync() => Gone.Task;

		public void Kill()
		{
		}

		public void Dispose() => inner.Dispose();
	}

	/// <summary>The user applies twice, and only the first state needs a build. That one is over last.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TheBuildOfAnOlderApplyEndsLast_TheNewerOneStays(bool fails)
	{
		var hosts = new HostsByState();
		Create(hosts);
		var combat = Save("Combat", 1);
		await RunAsync(combat);
		var build = hosts.Build(KeyB);
		Change(combat, KeyA, KeyB);
		var first = Supervisor.ApplyAsync(combat);
		Change(combat, KeyB, KeyC);
		await Supervisor.ApplyAsync(combat).WaitAsync(Patience.Short, Cancelled);
		Until(() => Only("Combat").Told.Contains(RunnerMessage.ReloadCommand), "It wasn't told.");

		if (fails)
		{
			build.SetException(Broken("Pitch.cs(3): ; expected"));
		}
		else
		{
			build.SetResult(new() { Program = new("old.exe") });
		}

		await first.WaitAsync(Patience.Short, Cancelled);
		Assert.Empty(_Failures);
		Assert.Null(Assert.Single(Of("Combat")).Command.Host);
	}

	/// <summary>The program is in front, but its profile has an error in its code. The user takes that out before the build is over.</summary>
	[Fact]
	public async Task TheBuildOfAnOlderStateFails_TheProfileThatRunsWithTheNewOneIsNotStopped()
	{
		var hosts = new HostsByState();
		Create(hosts);
		var combat = Follow("Combat", 1);
		var build = hosts.Build(KeyA);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		Assert.Equal(ProfileRunState.Queued, automation.StatusOf("Combat").State);

		Change(combat, KeyA, KeyB);
		automation.FileChanged("Combat");
		await SettleAsync(automation);
		AssertSends(Only("Combat"));

		build.SetException(Broken("Pitch.cs(3): ; expected"));
		SpinWait.SpinUntil(() => !_Failures.IsEmpty, 500.Milliseconds);
		await SettleAsync(automation);
		await SettleAsync(automation);
		Assert.Equal((ProfileRunState.Running, false), (automation.StatusOf("Combat").State, Only("Combat").HasEnded));
		Assert.Empty(_Failures);
	}

	/// <summary>First another program had its output. Now its code has an error, which is what the user has to know.</summary>
	[Fact]
	public async Task AfterItsOutputWasTaken_AnotherReasonIsNotHidden()
	{
		var hosts = new HostsByState();
		Create(hosts);
		var combat = Follow("Combat", 1);
		_Driver.Claim([1], _Driver.Foreign);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		await SettleAsync(automation);
		Assert.Equal("VJoy1", automation.StatusOf("Combat").TakenOutputs);

		hosts.Build(KeyB).SetException(Broken("Pitch.cs(3): ; expected"));
		Change(combat, KeyA, KeyB);
		automation.FileChanged("Combat");
		await SettleAsync(automation);
		await SettleAsync(automation);
		var status = automation.StatusOf("Combat");
		Assert.Contains("Pitch.cs(3)", status.Reason);
		Assert.Null(status.TakenOutputs);
	}

	/// <summary>It has given everything back and only its end takes forever. Nobody has to wait for Windows to start again because of that.</summary>
	[Fact]
	public async Task AProcessThatHasReleasedEverything_ButNeverEnds_KeepsNothingFromTheOthers()
	{
		Lingering? stuck = null;
		Create(shield: played => played.Name == "Combat" ? stuck = new(played) : played, patience: 100.Milliseconds);
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		await RunAsync(combat);
		try
		{
			await Supervisor.StopAsync().WaitAsync(Patience.Short, Cancelled);
			Assert.True(_Driver.IsFree(1));
			Assert.Null(await RunAsync(landing));
			AssertSends(Only("Landing"));
			Assert.Empty(_Lost);
		}
		finally
		{
			stuck!.Gone.SetResult();
		}
	}

	/// <summary>The first one runs until something can take its place, also if the user changes their mind about what that is.</summary>
	[Fact]
	public async Task TwoPickedByHandWhileBothAreBuilt_TheOneThatRunsGoesOn()
	{
		var hosts = new HostsByState();
		Create(hosts);
		_Entries.AddRange([Save("Combat", 1), Save("Landing", 1), Save("Docking", 1)]);
		var (landing, docking) = (hosts.Build("\"id\": \"Landing\""), hosts.Build("\"id\": \"Docking\""));
		using var automation = Automate();
		await automation.RunByHandAsync("Combat").WaitAsync(Patience.Short, Cancelled);
		await automation.RunByHandAsync("Landing").WaitAsync(Patience.Short, Cancelled);
		AssertSends(Only("Combat"));
		await automation.RunByHandAsync("Docking").WaitAsync(Patience.Short, Cancelled);
		Assert.Equal("Combat, paused: ", State());

		docking.SetResult(ProfileHost.Own);
		Until(() => _Driver.Sender?.Name == "Docking", "It didn't start.");
		landing.SetResult(ProfileHost.Own);
		await SettleAsync(automation);
		Assert.Empty(Of("Landing"));
	}

	/// <summary>The next one can't be built, so nothing takes the place of the one that was started by hand.</summary>
	[Fact]
	public async Task TheOnePickedByHandCannotBeBuilt_TheOneThatRunsGoesOn()
	{
		var hosts = new HostsByState();
		Create(hosts);
		_Entries.AddRange([Save("Combat", 1), Save("Landing", 1)]);
		var landing = hosts.Build("\"id\": \"Landing\"");
		using var automation = Automate();
		await automation.RunByHandAsync("Combat").WaitAsync(Patience.Short, Cancelled);
		await automation.RunByHandAsync("Landing").WaitAsync(Patience.Short, Cancelled);
		landing.SetException(Broken("Pitch.cs(3): ; expected"));
		Until(() => automation.StatusOf("Landing").State == ProfileRunState.Blocked, "It doesn't say so.");
		await SettleAsync(automation);
		Assert.False(Only("Combat").HasEnded, "It was stopped, and nothing runs now.");
	}

	/// <summary>The user quits while one profile makes room for the next one, which can take some seconds if it hangs.</summary>
	[Fact]
	public async Task TheAppEndsWhileAProfileMakesRoom_TheNextOneDoesNotStart()
	{
		Shielded? first = null;
		Create(shield: played => played.Name == "Combat" ? first = new(played) : played);
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 1));
		await RunAsync(combat);
		first!.Waits = static line => line.StartsWith(RunnerMessage.YieldCommand, StringComparison.Ordinal);
		var switched = RunAsync(landing);
		Assert.True(first.IsWaiting.Wait(Patience.Short, Cancelled));
		var ended = Supervisor.EndAsync();
		first.Opened.Set();
		await switched;
		await ended.WaitAsync(Patience.Short, Cancelled);
		Assert.Empty(Of("Landing"));
	}

	/// <summary>The file gets another name while the new state is built. By its id it is still the same profile.</summary>
	[Fact]
	public async Task AProfileThatIsRenamedDuringItsBuild_GetsItsNewState()
	{
		var hosts = new HostsByState();
		Create(hosts);
		var combat = Follow("Combat", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		var build = hosts.Build(KeyB);
		Change(combat, KeyA, KeyB);
		automation.FileChanged("Combat");
		var applied = Supervisor.ApplyAsync(combat);

		var path = Path.Combine(_Folder, "Strike.sharpsticks.json");
		File.Move(combat.Path, path);
		_Entries[0] = combat with { Path = path };
		automation.Refresh();
		await SettleAsync(automation);
		build.SetResult(new() { Program = new("new.exe") });
		await applied.WaitAsync(Patience.Short, Cancelled);
		await SettleAsync(automation);
		await SettleAsync(automation);
		Assert.Equal("new.exe", _Processes[^1].Command.Host?.File);
		Assert.Empty(_Failures);
	}

	/// <summary>The new process opens its devices, which takes some seconds. The user goes to another window meanwhile.</summary>
	[Fact]
	public async Task TheFocusLeavesWhileAnApplyStartsTheNewProcess_ThatOneIsPausedToo()
	{
		var hosts = new HostsByState();
		Create(hosts);
		var combat = Follow("Combat", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		hosts.Build(KeyB).SetResult(new() { Program = new("new.exe") });
		Change(combat, KeyA, KeyB);
		_Next["Combat"] = static process => process.StartsLater = true;
		var applied = Supervisor.ApplyAsync(combat);
		Until(() => Of("Combat").Length == 2, "No new process was started.");
		_Programs.Focus("explorer.exe");
		await SettleAsync(automation);
		_Clock.Pass(automation.PauseDelay);
		await SettleAsync(automation);
		Assert.True(Supervisor.Steering.IsPaused);

		Of("Combat")[1].Start();
		await applied.WaitAsync(Patience.Short, Cancelled);
		Assert.True(Supervisor.Steering.IsPaused, "It runs, and presses keys in another window.");
	}

	/// <summary>Nobody waits for it anymore.</summary>
	[Fact]
	public async Task StoppedDuringItsBuild_NothingStarts_WhenTheBuildIsOver()
	{
		var hosts = new HostsByState();
		Create(hosts);
		Follow("Combat", 1);
		var build = hosts.Build(KeyA);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		await automation.StopByHandAsync("Combat").WaitAsync(Patience.Short, Cancelled);
		build.SetResult(ProfileHost.Own);
		await SettleAsync(automation);
		await SettleAsync(automation);
		Assert.Empty(_Processes);
		Assert.Equal(ProfileRunState.Stopped, automation.StatusOf("Combat").State);
	}

	/// <summary>To the other game and back, before the first build is over.</summary>
	[Fact]
	public async Task TheFocusGoesThereAndBackDuringABuild_TheFirstOneRunsAgain()
	{
		var hosts = new HostsByState();
		Create(hosts);
		Follow("Combat", 1);
		Follow("Landing", 1);
		var build = hosts.Build("\"id\": \"Landing\"");
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		Until(() => _Driver.Sender is null, "It didn't pause.");
		_Programs.Focus("Combat.exe");
		await SettleAsync(automation);
		AssertSends(Only("Combat"));
		build.SetResult(ProfileHost.Own);
		await SettleAsync(automation);
		await SettleAsync(automation);
		Assert.Empty(Of("Landing"));
		AssertSends(Only("Combat"));
		_Programs.Focus("Landing.exe");
		await SettleAsync(automation);
		AssertSends(Only("Landing"));
	}
}
