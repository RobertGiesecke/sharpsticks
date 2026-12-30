using System.Collections.Concurrent;
using System.Collections.Immutable;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

// What a process leaves behind that didn't end as it should, and what the editor says about paused profiles.
public sealed partial class SeveralProfilesTests
{
	/// <summary>The output devices whose buttons were released, "1 2" for each time.</summary>
	private readonly ConcurrentQueue<string> _Cleaned = [];

	/// <summary>Releasing them takes until then.</summary>
	private TaskCompletionSource? _Cleaning;

	/// <summary>The process that releases them hangs or can't be started.</summary>
	private volatile bool _CannotClean;

	private async Task<ButtonsReleased> CleanAsync(ImmutableHashSet<uint> ids)
	{
		var taken = ids.Where(_Driver.IsOutOfReach).ToImmutableHashSet();
		foreach (var id in ids.Where(id => !_Driver.IsFree(id) && !taken.Contains(id)))
		{
			_Driver.Wrong.Enqueue($"The buttons of {id} are released, which somebody has.");
		}

		var fails = _CannotClean;
		_Cleaned.Enqueue(string.Join(' ', ids.Order()));
		if (_Cleaning is { } cleaning)
		{
			await cleaning.Task;
		}

		return fails ? new([], []) : new(ids.Except(taken), taken);
	}

	[Fact]
	public async Task AfterACrash_TheButtonsOfItsOutputsAreReleased_Once()
	{
		await RunAsync(Save("Combat", 1, 2));
		Only("Combat").End();
		Until(() => !_Cleaned.IsEmpty, "Nobody released them.");
		await Supervisor.StopAsync().WaitAsync(Patience.Short, Cancelled);
		Assert.Equal("1 2", Assert.Single(_Cleaned));
	}

	/// <summary>Whoever takes a device writes all of it, so only the other one is left.</summary>
	[Fact]
	public async Task AfterAKill_OnlyWhatNobodyTakesNextIsReleased()
	{
		Create(canLend: true, patience: 100.Milliseconds);
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		await RunAsync(Save("Combat", 1, 2));
		await RunAsync(Save("Landing", 1));
		Until(() => !_Cleaned.IsEmpty, "Nobody released them.");
		Assert.Equal("2", Assert.Single(_Cleaned));
	}

	[Fact]
	public async Task AProfileThatReleasedEverythingItself_LeavesNothing()
	{
		_Next["Combat"] = static process => process.ToYield = Answer.DiesAfterwards;
		await RunAsync(Save("Combat", 1));
		await RunAsync(Save("Landing", 1));
		Until(() => Supervisor.Paused.IsEmpty, "The end was not noticed.");
		await Supervisor.StopAllAsync().WaitAsync(Patience.Short, Cancelled);
		Assert.Empty(_Cleaned);
	}

	/// <summary>vJoy gives a device only to one process, so the next profile would find it taken.</summary>
	[Fact]
	public async Task AStart_AndTheEndOfTheApp_WaitUntilTheButtonsAreReleased()
	{
		_Cleaning = new(TaskCreationOptions.RunContinuationsAsynchronously);
		await RunAsync(Save("Combat", 1));
		Only("Combat").End();
		Until(() => !_Cleaned.IsEmpty, "Nobody released them.");
		// Nothing else holds the start up, so without waiting it would happen in this call.
		var landing = RunAsync(Save("Landing", 1));
		Assert.Empty(Of("Landing"));

		_Cleaning.SetResult();
		await landing;
		AssertSends(Only("Landing"));

		_Cleaning = new(TaskCreationOptions.RunContinuationsAsynchronously);
		Only("Landing").End();
		Until(() => _Cleaned.Count == 2, "Nobody released them.");
		var ended = Supervisor.EndAsync();
		Assert.False(ended.IsCompleted);
		_Cleaning.SetResult();
		await ended.WaitAsync(Patience.Short, Cancelled);
	}

	/// <summary>Once more a little later, and then only when something else happens: each try is a process, and all of them may hang.</summary>
	[Fact]
	public async Task IfTheButtonsCannotBeReleased_ItIsTriedAgain_Once_AndWithTheNextChange()
	{
		_CannotClean = true;
		await RunAsync(Save("Combat", 1));
		Only("Combat").End();
		Until(() => _Cleaned.Count == 1 && _Clock.Waiting == 1, "Nobody tries again.");
		_Clock.Pass(3.Seconds);
		Until(() => _Cleaned.Count == 2, "It wasn't tried again.");
		_CannotClean = false;
		// Nobody hears when the second try is over, and until then nothing is tried.
		for (var end = System.Diagnostics.Stopwatch.StartNew(); _Cleaned.Count == 2 && end.Elapsed < Patience.Short;)
		{
			await Supervisor.StopAsync().WaitAsync(Patience.Short, Cancelled);
		}

		Assert.Equal(3, _Cleaned.Count);
		await Supervisor.StopAsync().WaitAsync(Patience.Short, Cancelled);
		await Supervisor.StopAsync().WaitAsync(Patience.Short, Cancelled);
		Assert.Equal(["1", "1", "1"], _Cleaned);
		Assert.Equal(0, _Clock.Waiting);
	}

	[Fact]
	public async Task WhatAnotherProgramHas_IsLeftAlone()
	{
		await RunAsync(Save("Combat", 1, 2));
		_Driver.Wanted = 1;
		Only("Combat").End();
		Until(() => !_Cleaned.IsEmpty, "Nobody released them.");
		await Supervisor.StopAsync().WaitAsync(Patience.Short, Cancelled);
		await Supervisor.StopAsync().WaitAsync(Patience.Short, Cancelled);
		Assert.Equal("1 2", Assert.Single(_Cleaned));
		Assert.Equal(0, _Clock.Waiting);
	}

	/// <summary>It may have taken the device, but it hasn't written anything there.</summary>
	[Fact]
	public async Task IfTheNextProfileHangsWhileItOpensItsDevices_TheButtonsAreStillReleased()
	{
		Create(patience: 100.Milliseconds, startPatience: 100.Milliseconds);
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		_Next["Landing"] = static process => process.StartsLater = true;
		await RunAsync(Save("Combat", 1));
		await RunAsync(Save("Landing", 1));
		Assert.True(Only("Landing").HasEnded);
		Until(() => !_Cleaned.IsEmpty, "Nobody released them.");
		await Supervisor.StopAsync().WaitAsync(Patience.Short, Cancelled);
		Assert.Equal("1", Assert.Single(_Cleaned));
	}

	/// <summary>The old one gave its output up as it was, with a button down, and nobody writes it after that.</summary>
	[Fact]
	public async Task IfBothProcessesEndDuringAnApply_TheButtonsAreReleased()
	{
		Create(patience: 100.Milliseconds, startPatience: 100.Milliseconds);
		var combat = Save("Combat", 1);
		await RunAsync(combat);
		Change(combat, "00000001-0000", "00000005-0000");
		_Next["Combat"] = _ => Of("Combat")[0].End();
		_Next["Combat"] += static process => process.StartsLater = true;
		await Supervisor.ApplyAsync(combat).WaitAsync(Patience.Short, Cancelled);
		Assert.Equal([true, true], Of("Combat").Select(static process => process.HasEnded));
		Until(() => !_Cleaned.IsEmpty, "Nobody released them.");
		await Supervisor.StopAsync().WaitAsync(Patience.Short, Cancelled);
		Assert.Equal("1", Assert.Single(_Cleaned));
	}

	/// <summary>Only the new one fails, and the old one goes on and writes everything again.</summary>
	[Fact]
	public async Task IfOnlyTheNewProcessFailsDuringAnApply_TheOldOneHasItsOutputs()
	{
		var combat = Save("Combat", 1);
		await RunAsync(combat);
		Change(combat, "00000001-0000", "00000005-0000");
		_Next["Combat"] = static process =>
		{
			process.StartsLater = true;
			process.Fail("The stick is missing.");
		};
		await Supervisor.ApplyAsync(combat).WaitAsync(Patience.Short, Cancelled);
		AssertSends(Of("Combat")[0]);
		await Supervisor.StopAsync().WaitAsync(Patience.Short, Cancelled);
		Assert.Empty(_Cleaned);
		Assert.Single(_Failures);
	}

	/// <summary>
	/// None of its code runs anymore, so the keys are free at once. Only the driver knows about its output devices, and may let go of them
	/// long before the process is gone.
	/// </summary>
	[Fact]
	public async Task AProcessThatWasKilledAndStays_KeepsOnlyWhatTheDriverSays()
	{
		Create(shield: static played => played.Name == "Combat" ? new Shielded(played) { CanBeKilled = false } : played, patience: 100.Milliseconds);
		var (combat, landing, docking) = (Save("Combat", 1, 2), Save("Landing", 1), Save("Docking", 3));
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		await RunAsync(combat);

		Assert.Equal("“Combat” can’t be ended and still has VJoy1.", await RunAsync(landing));
		Assert.Equal("“Combat” hangs and can’t be ended. VJoy1 and VJoy2 may stay in use until the PC is restarted.", Assert.Single(_Lost));
		Assert.Equal("KeyUp A", Assert.Single(KeyEvents()));
		Assert.Empty(Of("Landing"));
		Assert.Null(await RunAsync(docking));
		AssertSends(Only("Docking"));
		Assert.Equal("“Combat” can’t be ended and still has VJoy1.", await RunAsync(landing));
		Assert.Equal(["1", "1"], _Cleaned);

		_Driver.Release([1], Only("Combat"));
		Assert.Null(await RunAsync(landing));
		AssertSends(Only("Landing"));
		// The other one is asked for when somebody needs it, and at the latest when the process is gone.
		Assert.Equal(["1", "1", "1"], _Cleaned);
		Only("Combat").End();
		Until(() => _Cleaned.Count == 4, "Its end was not noticed.");
		Assert.Equal("2", _Cleaned.Last());
		Assert.Empty(_Failures);
	}

	/// <summary>The driver is asked in a process of its own, which hangs too. Meanwhile the user can do everything else.</summary>
	[Fact]
	public async Task WhileTheDriverIsAskedForAnOutput_NothingElseWaits()
	{
		Create(shield: static played => played.Name == "Combat" ? new Shielded(played) { CanBeKilled = false } : played, patience: 100.Milliseconds);
		var (combat, landing, docking) = (Save("Combat", 1), Save("Landing", 1), Save("Docking", 3));
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		await RunAsync(combat);
		_Cleaning = new(TaskCreationOptions.RunContinuationsAsynchronously);
		var waits = RunAsync(landing);
		Until(() => !_Cleaned.IsEmpty, "The driver wasn't asked.");
		Assert.Null(await RunAsync(docking));
		AssertSends(Only("Docking"));
		Assert.False(waits.IsCompleted);

		// By now something else is wanted.
		_Driver.Release([1], Only("Combat"));
		_Cleaning.SetResult();
		Assert.Null(await waits);
		Assert.Empty(Of("Landing"));
		Assert.False(Only("Docking").HasEnded);
		Only("Combat").End();
	}

	[Fact]
	public void WhatTheChildSays_IsRead()
	{
		var (released, taken) = ButtonRelease.Read([ButtonRelease.LineOf(1, true), ButtonRelease.LineOf(3, false), "vJoy 2 released", "x released", ""]);
		Assert.Equal([1u], released);
		Assert.Equal([3u], taken);
	}

	/// <summary>Its output devices and the keyboard count as taken until it is gone. Everything else goes on.</summary>
	[Fact]
	public async Task AProcessThatCannotBeKilled_KeepsWhatItHas_AndTheUserIsTold()
	{
		Create(shield: static played => played.Name == "Combat" ? new Shielded(played) { IsKillRefused = true } : played, patience: 100.Milliseconds);
		var reported = new ConcurrentQueue<string>();
		Supervisor.Reported += (id, message) => reported.Enqueue($"{id} {message}");
		var (combat, landing) = (Save("Combat", 1, 2), Save("Landing", 1));
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		await RunAsync(combat);

		Assert.Equal("“Combat” can’t be ended and still has VJoy1.", await RunAsync(landing));
		const string Notice = "“Combat” hangs and can’t be ended. Until it is gone, no other profile can use VJoy1 and VJoy2 or press keys. Restarting the PC ends it.";
		Assert.Equal(Notice, Assert.Single(_Lost));
		Assert.Equal(("profile.stuck", Notice), Message(Assert.Single(reported)));
		Assert.Equal("KeyUp A", Assert.Single(KeyEvents()));
		Assert.Equal("“Combat” can’t be ended and may still press keys.", await RunAsync(Save("Docking", 3)));
		Assert.Equal("“Combat” can’t be ended and still has VJoy1 and VJoy2.", await RunAsync(combat));
		Assert.Empty(_Cleaned);
		Assert.Single(_Processes);

		Only("Combat").End();
		Until(() => !_Cleaned.IsEmpty, "Its end was not noticed.");
		Assert.Equal(("profile.stuck", null), Message(reported.Last()));
		Assert.Equal(2, reported.Count);
		Assert.Null(await RunAsync(landing));
		AssertSends(Only("Landing"));
		Assert.Empty(_Failures);

		static (string? Type, string? Text) Message(string line)
		{
			using var message = System.Text.Json.JsonDocument.Parse(line[(line.IndexOf('{'))..]);
			return (message.RootElement.GetProperty("type").GetString(), message.RootElement.TryGetProperty("text", out var text) ? text.GetString() : null);
		}
	}

	/// <summary>The tray and the header of the editor, for the profile that can't have its output.</summary>
	[Theory]
	[InlineData(1u, "“Combat” can’t be ended and still has VJoy1", "“Combat” still has VJoy1")]
	[InlineData(3u, "“Combat” can’t be ended and may still press keys", "“Combat” may still press keys")]
	public async Task WhatAProcessThatCannotBeKilledBlocks_IsSaidAtTheProfileThatWaits(uint output, string reason, string shorter)
	{
		Create(shield: static played => played.Name == "Combat" ? new Shielded(played) { IsKillRefused = true } : played, patience: 100.Milliseconds);
		Follow("Combat", 1);
		Follow("Landing", output);
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		var status = automation.StatusOf("Landing");
		Assert.Equal((ProfileRunState.Blocked, reason, shorter, null), (status.State, status.Reason, status.ShortReason, status.TakenOutputs));
		Assert.Equal("Restarting the PC ends it.", status.WayOut);
		Assert.Contains($"“Landing” can’t start: {reason}.", _Said);

		// It never had a process, and still there is something to stop: the trying.
		Assert.True(status.TriesAgain);
		await automation.StopByHandAsync("Landing").WaitAsync(Patience.Short, Cancelled);
		await SettleAsync(automation);
		Assert.Equal(ProfileRunState.Stopped, automation.StatusOf("Landing").State);
		Only("Combat").End();
	}

	/// <summary>Every decision reads the order of the profiles.</summary>
	private sealed class CountedSettings : IAppSettings
	{
		private readonly AppSettingsInMemory _Inner = new();
		private int _Reads;

		public int Reads => Volatile.Read(ref _Reads);

		public event Action? Changed
		{
			add => _Inner.Changed += value;
			remove => _Inner.Changed -= value;
		}

		public AppSettingsDocument Read()
		{
			Interlocked.Increment(ref _Reads);
			return _Inner.Read();
		}

		public void Change(Func<AppSettingsDocument, AppSettingsDocument> change) => _Inner.Change(change);
	}

	/// <summary>
	/// Combat hangs and has the output, and its program is gone. Landing can't start, whatever its program does. No time passes here, so
	/// each decision is one that somebody asked for: a try in vain that asks for the next one goes round for ever.
	/// </summary>
	[Fact]
	public async Task WhatAHangingProcessBlocks_IsNotDecidedAgainAndAgain()
	{
		Create(shield: static played => played.Name == "Combat" ? new Shielded(played) { IsKillRefused = true } : played, patience: 100.Milliseconds);
		Follow("Combat", 1);
		var landing = Follow("Landing", 1);
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		var settings = new CountedSettings();
		using var automation = new ProfileAutomation(() => [.._Entries], Supervisor, _Programs, settings, _Clock) { Say = _Said.Enqueue };
		automation.Start();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		_Programs.End("Combat.exe");

		await IsQuietAsync(() => _Programs.Focus("Landing.exe"), ProfileRunState.Blocked);
		await IsQuietAsync(() => _Programs.Focus("explorer.exe"), ProfileRunState.Paused);
		await IsQuietAsync(() => _Programs.Focus("Landing.exe"), ProfileRunState.Blocked);
		await IsQuietAsync(() => _Programs.End("Landing.exe"), ProfileRunState.Waiting);
		File.WriteAllText(landing.Path, "{");
		await IsQuietAsync(() => _Programs.Start("Landing.exe"), ProfileRunState.Blocked);
		Only("Combat").End();

		async Task IsQuietAsync(Action change, ProfileRunState expected)
		{
			change();
			await SettleAsync(automation);
			await SettleAsync(automation);
			await SettleAsync(automation);
			var before = settings.Reads;
			for (var turn = 0; turn < 20; turn++)
			{
				await SettleAsync(automation);
			}

			// One for each time that it was asked just now, and a few that were still on their way.
			Assert.InRange(settings.Reads - before, 20, 23);
			Assert.Equal(expected, automation.StatusOf("Landing").State);
			Assert.Empty(Of("Landing"));
		}
	}

	[Fact]
	public async Task TheStatusOfAPausedProfile_SaysWhoHasItsOutput_AndWhereItGoesOn()
	{
		Follow("Combat", 1, 2);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		var status = automation.StatusOf("Combat");
		Assert.Equal(("Landing", "VJoy1", "landing", false), (status.LentTo, status.LentOutputs, status.Mode, status.StartsOver));

		_Programs.End("Landing.exe");
		await SettleAsync(automation);
		status = automation.StatusOf("Combat");
		Assert.Equal((ProfileRunState.Paused, null, null), (status.State, status.LentTo, status.LentOutputs));
	}

	/// <summary>Its program lost the focus, and nobody needs its outputs. It says where it is all the same.</summary>
	[Fact]
	public async Task TheStatusOfAProfileThatOnlyPauses_SaysItsMode()
	{
		Follow("Combat", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		Assert.Null(automation.StatusOf("Combat").Mode);
		_Programs.Focus("explorer.exe");
		await SettleAsync(automation);
		_Clock.Pass(automation.PauseDelay);
		Until(() => automation.StatusOf("Combat") is { State: ProfileRunState.Paused, Mode: "landing" }, "It doesn't say it.");

		_Programs.Focus("Combat.exe");
		await SettleAsync(automation);
		Assert.Equal((ProfileRunState.Running, null), (automation.StatusOf("Combat").State, automation.StatusOf("Combat").Mode));
	}

	[Fact]
	public async Task TheStatusOfAProfileThatHadToBeEnded_SaysThatItStartsOver()
	{
		Create(canLend: true, patience: 100.Milliseconds);
		Follow("Combat", 1);
		_Entries.Add(Save("Landing", 1));
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		await automation.RunByHandAsync("Landing").WaitAsync(Patience.Short, Cancelled);
		await SettleAsync(automation);
		var status = automation.StatusOf("Combat");
		Assert.Equal((ProfileRunState.Paused, true, null, "Landing", true), (status.State, status.StartsOver, status.Mode, status.Behind, status.IsBehindManual));
	}

	/// <summary>Nothing is wrong with the profile, but a first start isn't tried again by itself.</summary>
	[Fact]
	public async Task AFirstStart_WithoutItsOutput_SaysWhichOneItIs()
	{
		Follow("Combat", 1, 2);
		_Driver.Claim([2], _Driver.Foreign);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		await SettleAsync(automation);
		var status = automation.StatusOf("Combat");
		Assert.Equal((ProfileRunState.Blocked, "VJoy2", false), (status.State, status.TakenOutputs, status.TriesAgain));
		Assert.Equal("Combat: Another program uses VJoy2.", Assert.Single(_Failures));
	}

	/// <summary>Each try starts a process then, so there are fewer and fewer.</summary>
	[Fact]
	public async Task WithoutAProcess_ItTriesAgainLessOften()
	{
		var combat = Follow("Combat", 1);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		Change(combat, "00000001-0000", "00000005-0000");
		_Driver.Wanted = 1;
		_Programs.End("Landing.exe");
		_Programs.Focus("Combat.exe");
		await SettleAsync(automation);
		await SettleAsync(automation);
		var before = Of("Combat").Length;
		List<int> tries = [];
		for (var time = 0; time < 21; time += 3)
		{
			_Clock.Pass(3.Seconds);
			await SettleAsync(automation);
			await SettleAsync(automation);
			tries.Add(Of("Combat").Length - before);
		}

		Assert.Equal([1, 1, 2, 2, 2, 2, 3], tries);
		Assert.Single(_Said);
		Assert.Empty(_Failures);
	}

	/// <summary>Nobody else stops what was replaced by hand, while the program of the next one is being built.</summary>
	[Fact]
	public async Task WhileAProfilePickedByHandIsBuilt_TheOneBeforeItRuns_AndItSaysSo()
	{
		var hosts = new SlowHosts { For = "Landing", Building = new(TaskCreationOptions.RunContinuationsAsynchronously) };
		Create(hosts);
		_Entries.Add(Save("Combat", 1));
		_Entries.Add(Save("Landing", 1));
		using var automation = Automate();
		await automation.RunByHandAsync("Combat").WaitAsync(Patience.Short, Cancelled);
		await automation.RunByHandAsync("Landing").WaitAsync(Patience.Short, Cancelled);
		AssertSends(Only("Combat"));
		Assert.Equal((ProfileRunState.Running, ProfileRunState.Queued, null),
			(automation.StatusOf("Combat").State, automation.StatusOf("Landing").State, automation.StatusOf("Landing").Behind));

		hosts.Building.SetResult();
		Until(() => _Driver.Sender?.Name == "Landing", "It didn't start.");
		await SettleAsync(automation);
		Assert.True(Only("Combat").HasEnded);
		Assert.Equal(ProfileRunState.Running, automation.StatusOf("Landing").State);
	}

	/// <summary>The build is over, but whoever follows it hasn't said so yet. Meanwhile the user goes from one program to another.</summary>
	[Fact]
	public async Task IfTheProgramCannotBeBuilt_TheUserIsToldOnce_AlsoIfSomebodyAsksInThatMoment()
	{
		var building = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var hosts = new SlowHosts { For = "Landing", Building = building };
		Create(hosts);
		Follow("Combat", 1);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);

		hosts.Error = "Pitch.cs(3): ; expected";
		hosts.Building = null;
		await SettleAsync(automation);
		building.SetResult();
		Until(() => automation.StatusOf("Landing").State == ProfileRunState.Blocked, "It doesn't say so.");
		// Nothing follows a build anymore after this.
		Until(() => Supervisor.IsReady(_Entries[1]), "The build isn't over.");
		await SettleAsync(automation);
		Assert.Single(_Failures);
		Assert.False(Only("Combat").HasEnded);
	}

	[Fact]
	public async Task IfTheProgramOfTheNextOneCannotBeBuilt_ItIsNotBuiltAgainAndAgain()
	{
		var hosts = new SlowHosts { For = "Landing", Building = new(TaskCreationOptions.RunContinuationsAsynchronously) };
		Create(hosts);
		Follow("Combat", 1);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		hosts.Error = "Pitch.cs(3): ; expected";
		hosts.Building.SetResult();
		Until(() => automation.StatusOf("Landing").State == ProfileRunState.Blocked, "It doesn't say so.");
		await SettleAsync(automation);
		Assert.Contains("Pitch.cs(3)", Assert.Single(_Failures));
		Assert.Empty(Of("Landing"));
		Assert.False(Only("Combat").HasEnded);
	}
}
