using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

// Crashes, processes that hang, builds that take their time and new files, one after the other and in any order.
public sealed partial class SeveralProfilesTests
{
	private ProfileEntry FollowAlways(string name, params uint[] outputs)
	{
		var entry = Save(name, outputs) with { Activation = new() { Programs = [name + ".exe"], WhenUnfocused = UnfocusedBehavior.KeepRunning } };
		_Entries.Add(entry);
		return entry;
	}

	/// <summary>Both want to run, and the first one crashes. The other one needs its output, and gets it once.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task WhenTheFirstOneCrashes_TheOtherOneTakesItsPlaceOnce(bool isPausedBefore)
	{
		FollowAlways("Combat", 1);
		FollowAlways("Landing", 1);
		using var automation = Automate();
		automation.SetOrder("Combat", "Landing", remember: true);
		if (isPausedBefore)
		{
			_Programs.Start("Landing.exe");
			await SettleAsync(automation);
			AssertSends(Only("Landing"));
		}

		_Programs.Start("Combat.exe");
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		await SettleAsync(automation);
		AssertSends(Only("Combat"));
		Only("Combat").End();
		Until(() => _Driver.Sender?.Name == "Landing", "It doesn't take its place.");
		await SettleAsync(automation);
		await SettleAsync(automation);
		Only("Combat");
		Only("Landing");
		Assert.Equal("Combat: The profile ended unexpectedly.", Assert.Single(_Failures));
		Assert.Equal((ProfileRunState.Blocked, ProfileRunState.Running), (automation.StatusOf("Combat").State, automation.StatusOf("Landing").State));
	}

	/// <summary>The paused one crashes. The one that runs doesn't notice, and the paused one isn't started again.</summary>
	[Fact]
	public async Task WhenAPausedOneCrashes_NothingElseHappens()
	{
		Follow("Combat", 1, 2);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		var told = Only("Landing").Told.Count;
		Only("Combat").End();
		Until(() => !_Failures.IsEmpty && Supervisor.Paused.IsEmpty, "Nobody was told.");
		await SettleAsync(automation);
		_Programs.Focus("Combat.exe");
		await SettleAsync(automation);
		_Programs.Focus("Landing.exe");
		await SettleAsync(automation);
		Only("Combat");
		AssertSends(Only("Landing"));
		Assert.Single(_Failures);
		Assert.Equal(ProfileRunState.Blocked, automation.StatusOf("Combat").State);
	}

	/// <summary>
	/// Programs, the user, crashes, processes that hang, another program and new files, in any order and often without waiting. Whatever
	/// happened: nobody decides without a pause, and when everything is as it should be again, the profile of the program in front runs.
	/// </summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	[InlineData(5)]
	[InlineData(6)]
	[InlineData(7)]
	[InlineData(8)]
	[InlineData(9)]
	[InlineData(10)]
	[InlineData(11)]
	[InlineData(12)]
	public async Task AnySequence_EndsWhereTheUserIs(int seed)
	{
		// Killed, and still there with its outputs.
		var staysKilled = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
		Create(shield: played => staysKilled.TryRemove(played.Name, out _) ? new Shielded(played) { CanBeKilled = false } : played, patience: 50.Milliseconds);
		string[] names = ["Combat", "Landing", "Docking"];
		uint[][] outputs = [[1, 2], [1], [2, 3], [1, 3]];
		Follow("Combat", 1, 2);
		Follow("Landing", 1);
		FollowAlways("Docking", 2, 3);
		var settings = new CountedSettings();
		using var automation = new ProfileAutomation(() => [.._Entries], Supervisor, _Programs, settings, _Clock) { Say = _Said.Enqueue };
		automation.Start();
		automation.SetOrder("Combat", "Docking", remember: true);
		automation.SetOrder("Landing", "Docking", remember: true);
		automation.SetOrder("Combat", "Landing", remember: true);
		var random = new Random(seed);
		List<string> steps = [];
		List<Task> asked = [];
		for (var step = 0; step < 60; step++)
		{
			var which = random.Next(names.Length);
			var name = names[which];
			var entry = _Entries[which];
			var what = random.Next(12);
			steps.Add($"{what} {name}");
			switch (what)
			{
				case 0 or 1:
					_Programs.Start(name + ".exe");
					_Programs.Focus(name + ".exe");
					break;
				case 2:
					_Programs.Focus("explorer.exe");
					break;
				case 3:
					_Programs.End(name + ".exe");
					break;
				case 4:
					asked.Add(automation.RunByHandAsync(name));
					break;
				case 5:
					asked.Add(automation.StopByHandAsync(name));
					break;
				case 6:
					// Not between the look of the app at the file and the one of the process that it starts, see the test for that.
					await Task.WhenAll(asked).WaitAsync(Patience.Limit, Cancelled);
					await SettleAsync(automation);
					await SettleAsync(automation);
					SafeWrite.Replace(entry.Path, Text(name, outputs[random.Next(outputs.Length)]));
					automation.FileChanged(name);
					asked.Add(Supervisor.ApplyAsync(entry));
					break;
				case 7:
					Of(name).LastOrDefault()?.End();
					break;
				case 8:
					var id = (uint)random.Next(1, 4);
					if (_Driver.Claim([id], _Driver.Foreign) is not null)
					{
						_Driver.Release([id], _Driver.Foreign);
					}

					break;
				case 9:
					lock (_Processes)
					{
						_Next[name] = static process => process.ToYield = Answer.Never;
					}

					break;
				case 10:
					automation.Automatic();
					break;
				case 11 when step % 3 == 0:
					staysKilled[name] = true;
					lock (_Processes)
					{
						_Next[name] = static process => process.ToYield = Answer.Never;
					}

					break;
			}

			if (random.Next(3) > 0)
			{
				await SettleAsync(automation);
				var menu = ProfileMenu.Of([.._Entries], Supervisor, automation);
				Assert.True(menu.Lines.Count(static line => line.IsMarked) <= 1 && (automation.TriedInVain is null || menu.Stops is not null));
			}

			if (random.Next(4) == 0)
			{
				_Clock.Pass(automation.RetryDelay);
			}
		}

		var story = string.Join(", ", steps);
		await Task.WhenAll(asked).WaitAsync(Patience.Limit, Cancelled);
		for (var turn = 0; turn < 5; turn++)
		{
			await SettleAsync(automation);
		}

		var before = settings.Reads;
		await Task.Delay(100, Cancelled);
		Assert.True(settings.Reads - before < 10, $"It decided {settings.Reads - before} times. {story}");

		Played[] killed;
		lock (_Processes)
		{
			_Next.Clear();
			killed = [.._Processes.Where(static process => process is { IsKilled: true, HasEnded: false })];
		}

		staysKilled.Clear();
		foreach (var process in killed)
		{
			process.End();
		}

		_Driver.Release([1, 2, 3], _Driver.Foreign);
		foreach (var name in names)
		{
			_Programs.End(name + ".exe");
		}

		await SettleAsync(automation);
		automation.Automatic();
		automation.FileChanged(null);
		await SettleAsync(automation);
		_Programs.Start("Combat.exe");
		_Programs.Focus("Combat.exe");
		await SettleAsync(automation);
		await SettleAsync(automation);
		Assert.True(SpinWait.SpinUntil(() => _Driver.Sender?.Name == "Combat", Patience.Short), $"{State()}, {automation.StatusOf("Combat")}. {story}");
		Assert.Equal(ProfileRunState.Running, automation.StatusOf("Combat").State);
	}

	/// <summary>The user gives the profile one more output and applies that, just when it starts: the app has read the file before, and the process reads it after.</summary>
	[Fact(Skip = "Known, see the TODO at the start of a process in ProfileSupervisor: nobody has made room for the new output.")]
	public async Task AppliedBetweenTheTwoLooksAtTheFile_ItRunsWithTheNewState()
	{
		Task? applied = null;
		ProfileEntry? landing = null;
		ProfileAutomation? automation = null;
		var supervisor = new ProfileSupervisor(command =>
		{
			if (applied is null && command.Path == landing?.Path)
			{
				File.WriteAllText(landing.Path, Text("Landing", [1, 3]));
				automation!.FileChanged("Landing");
				applied = Supervisor.ApplyAsync(landing);
			}

			return Launch(command);
		}, _Keys) { CanLendOutputs = true, LendTimeout = Patience.Short, ReleaseButtons = CleanAsync, Clock = _Clock };
		supervisor.Failed += (entry, message) => _Failures.Enqueue($"{entry.Name}: {message}");
		_Started = supervisor;
		Follow("Docking", 2, 3);
		landing = Follow("Landing", 1);
		using var decides = automation = Automate();
		_Programs.Start("Docking.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		await applied!.WaitAsync(Patience.Limit, Cancelled);
		await SettleAsync(automation);
		await SettleAsync(automation);
		var status = automation.StatusOf("Landing");
		_Driver.Wrong.Clear();
		Assert.Equal((ProfileRunState.Running, null), (status.State, status.Reason));
		Assert.Equal("1 3", _Driver.Of(Of("Landing")[^1]));
	}

	/// <summary>The one picked by hand can't have its output. Programs decide again, and the one that they had started comes back.</summary>
	[Fact]
	public async Task PickedByHand_WithoutItsOutput_TheProgramsDecideAgain()
	{
		Follow("Combat", 1);
		_Entries.Add(Save("Landing", 2));
		_Driver.Claim([2], _Driver.Foreign);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		await automation.RunByHandAsync("Landing").WaitAsync(Patience.Limit, Cancelled);
		Until(() => _Driver.Sender?.Name == "Combat", "It doesn't go on.");
		await SettleAsync(automation);
		Only("Landing");
		Only("Combat");
		Assert.True(automation.IsAutomatic);
		Assert.Equal("Landing: Another program uses VJoy2.", Assert.Single(_Failures));
		Assert.Equal((ProfileRunState.Running, ProfileRunState.Blocked), (automation.StatusOf("Combat").State, automation.StatusOf("Landing").State));
	}

	/// <summary>Landing was asked for first, and its program is still being built when Combat is applied. Without programs that decide.</summary>
	[Fact(Skip = "Known, see the TODO in ProfileSupervisor.ApplyWithAsync: the app does not ask for a profile before its program is built.")]
	public async Task AnApplyThatHasToAskTheDriver_DoesNotStopWhatWasWaitingForItsBuild()
	{
		Shielded? first = null;
		var hosts = new HostsByState();
		Create(hosts, played => played.Name == "Combat" ? first = new(played) { CanBeKilled = false } : played, 500.Milliseconds);
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 2));
		await RunAsync(combat);
		var build = hosts.Build("\"id\": \"Landing\"");
		var switched = Supervisor.PauseAndSwitchToAsync(landing, default);
		first!.Waits = static line => line == RunnerMessage.StopCommand;
		Save("Combat", 1, 3);
		var applied = Supervisor.ApplyAsync(combat);
		Assert.True(first.IsWaiting.Wait(Patience.Limit, Cancelled));
		build.SetResult(ProfileHost.Own);
		await switched.WaitAsync(Patience.Limit, Cancelled);
		await applied.WaitAsync(Patience.Limit, Cancelled);
		first.Opened.Set();
		var state = State();
		Of("Combat")[0].End();
		Assert.Equal("Landing, paused: ", state);
	}

	/// <summary>The profile hangs just when it gets its new state, and the user stops another one that is paused.</summary>
	[Fact]
	public async Task AnotherOneIsStopped_WhileAnApplyAsksTheDriver_TheAppliedOneComesBack()
	{
		Shielded? first = null;
		Create(shield: played => played.Name == "Combat" && first is null ? first = new(played) { CanBeKilled = false } : played, patience: 500.Milliseconds);
		Follow("Landing", 2);
		var combat = Follow("Combat", 1);
		using var automation = Automate();
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		AssertSends(Of("Combat")[0]);
		first!.Waits = static line => line == RunnerMessage.StopCommand;
		Save("Combat", 3);
		var applied = Supervisor.ApplyAsync(combat);
		Assert.True(first.IsWaiting.Wait(Patience.Limit, Cancelled));
		await automation.StopByHandAsync("Landing").WaitAsync(Patience.Limit, Cancelled);
		await applied.WaitAsync(Patience.Limit, Cancelled);
		first.Opened.Set();
		await SettleAsync(automation);
		await SettleAsync(automation);
		var processes = Of("Combat");
		processes[0].End();
		Assert.Equal((2, "Combat, paused: "), (processes.Length, State()));
		AssertSends(processes[1]);
		Assert.Equal(ProfileRunState.Running, automation.StatusOf("Combat").State);
		Assert.Empty(_Failures);
	}

	/// <summary>Combat runs by hand until Landing is built. The user doesn't want Landing after all.</summary>
	[Fact(Skip = "Known, see the TODO in ProfileAutomation: the profile that was started by hand before it is stopped too.")]
	public async Task StoppedWhileItIsBuilt_TheOneBeforeItGoesOn()
	{
		var hosts = new HostsByState();
		Create(hosts);
		_Entries.AddRange([Save("Combat", 1), Save("Landing", 1)]);
		hosts.Build("\"id\": \"Landing\"");
		using var automation = Automate();
		await automation.RunByHandAsync("Combat").WaitAsync(Patience.Limit, Cancelled);
		await automation.RunByHandAsync("Landing").WaitAsync(Patience.Limit, Cancelled);
		AssertSends(Only("Combat"));
		await automation.StopByHandAsync("Landing").WaitAsync(Patience.Limit, Cancelled);
		await SettleAsync(automation);
		Assert.Equal("Combat, paused: ", State());
	}
}
