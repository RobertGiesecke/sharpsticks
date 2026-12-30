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

	private Task CleanAsync(ImmutableHashSet<uint> ids)
	{
		foreach (var id in ids.Where(id => !_Driver.IsFree(id)))
		{
			_Driver.Wrong.Enqueue($"The buttons of {id} are released, which somebody has.");
		}

		_Cleaned.Enqueue(string.Join(' ', ids.Order()));
		return _Cleaning?.Task ?? Task.CompletedTask;
	}

	[Fact]
	public async Task AfterACrash_TheButtonsOfItsOutputsAreReleased_Once()
	{
		await RunAsync(Save("Combat", 1, 2));
		Only("Combat").End();
		Until(() => !_Cleaned.IsEmpty, "Nobody released them.");
		await Supervisor.StopAsync().WaitAsync(Patience.Limit, Cancelled);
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
		await Supervisor.StopAllAsync().WaitAsync(Patience.Limit, Cancelled);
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
		await ended.WaitAsync(Patience.Limit, Cancelled);
	}

	/// <summary>Its output devices and the keyboard count as taken until it is gone. Everything else goes on.</summary>
	[Fact]
	public async Task AProcessThatCannotBeKilled_KeepsWhatItHas_AndTheUserIsTold()
	{
		Create(shield: static played => played.Name == "Combat" ? new Shielded(played) { CanBeKilled = false } : played, patience: 100.Milliseconds);
		var reported = new ConcurrentQueue<string>();
		Supervisor.Reported += (id, message) => reported.Enqueue($"{id} {message}");
		var (combat, landing) = (Save("Combat", 1, 2), Save("Landing", 1));
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		await RunAsync(combat);

		Assert.Equal("“Combat” can’t be ended and still has VJoy1.", await RunAsync(landing));
		const string Notice = "“Combat” can’t be ended. Until it is gone, no other profile can use VJoy1 and VJoy2 or press keys.";
		Assert.Equal(Notice, Assert.Single(_Lost));
		Assert.Contains("\"type\":\"profile.ended\"", Assert.Single(reported));
		Assert.Equal("KeyUp A", Assert.Single(KeyEvents()));
		Assert.Equal("“Combat” can’t be ended and may still press keys.", await RunAsync(Save("Docking", 3)));
		Assert.Equal("“Combat” can’t be ended and still has VJoy1 and VJoy2.", await RunAsync(combat));
		Assert.Empty(_Cleaned);
		Assert.Single(_Processes);

		Only("Combat").End();
		Until(() => !_Cleaned.IsEmpty, "Its end was not noticed.");
		Assert.Null(await RunAsync(landing));
		AssertSends(Only("Landing"));
		Assert.Empty(_Failures);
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
		await automation.RunByHandAsync("Landing").WaitAsync(Patience.Limit, Cancelled);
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
		await automation.RunByHandAsync("Combat").WaitAsync(Patience.Limit, Cancelled);
		await automation.RunByHandAsync("Landing").WaitAsync(Patience.Limit, Cancelled);
		AssertSends(Only("Combat"));
		Assert.Equal((ProfileRunState.Running, ProfileRunState.Queued, null),
			(automation.StatusOf("Combat").State, automation.StatusOf("Landing").State, automation.StatusOf("Landing").Behind));

		hosts.Building.SetResult();
		Until(() => _Driver.Sender?.Name == "Landing", "It didn't start.");
		await SettleAsync(automation);
		Assert.True(Only("Combat").HasEnded);
		Assert.Equal(ProfileRunState.Running, automation.StatusOf("Landing").State);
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
