using System.Collections.Concurrent;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

// The whole way: programs come to the front and end, the automation decides, and the supervisor talks to the processes.
public sealed partial class SeveralProfilesTests
{
	private readonly ProfileAutomationTests.Programs _Programs = new();
	private readonly ManualTimers _Clock = new();
	private readonly ConcurrentQueue<string> _Said = [];
	private readonly List<ProfileEntry> _Entries = [];

	private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

	/// <summary>A profile that starts with the program of its name: "Combat.exe".</summary>
	private ProfileEntry Follow(string name, params uint[] outputs)
	{
		var entry = Save(name, outputs) with { Activation = new() { Programs = [name + ".exe"] } };
		_Entries.Add(entry);
		return entry;
	}

	private ProfileAutomation Automate()
	{
		var automation = new ProfileAutomation(() => [.._Entries], Supervisor, _Programs, new AppSettingsInMemory(), _Clock) { Say = _Said.Enqueue };
		automation.Start();
		return automation;
	}

	/// <summary>Everything that was asked for up to now is done.</summary>
	private static Task SettleAsync(ProfileAutomation automation) => automation.LookAsync().WaitAsync(Patience.Limit, Cancelled);

	private Played Only(string name) => Assert.Single(Of(name));

	[Fact]
	public async Task GoingBackAndForth_ChangesTheProfile_AndNoProcess()
	{
		Follow("Combat", 1, 2);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		AssertSends(Only("Landing"));
		Assert.Equal(ProfileRunState.Paused, automation.StatusOf("Combat").State);

		// Without waiting for anything in between, and no time passes.
		for (var turn = 0; turn < 20; turn++)
		{
			_Programs.Focus("Combat.exe");
			_Programs.Focus("explorer.exe");
			_Programs.Focus("Landing.exe");
		}

		_Programs.Focus("Combat.exe");
		await SettleAsync(automation);
		AssertSends(Only("Combat"));
		Assert.Equal(("1 2", ""), (_Driver.Of(Only("Combat")), _Driver.Of(Only("Landing"))));
		Assert.Equal((ProfileRunState.Running, ProfileRunState.Paused), (automation.StatusOf("Combat").State, automation.StatusOf("Landing").State));
		Assert.Empty(_Said);
		Assert.Empty(_Failures);
	}

	[Fact]
	public async Task GoingBack_WhileTheOtherProfileIsJustStarting_EndsWhereTheUserIs()
	{
		Follow("Combat", 1);
		Follow("Landing", 1);
		_Next["Landing"] = static process => process.StartsLater = true;
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		Until(() => Of("Landing").Length == 1, "Nothing was started.");
		_Programs.Focus("Combat.exe");
		_Programs.Focus("Landing.exe");
		_Programs.Focus("Combat.exe");
		Assert.Null(_Driver.Sender);

		Only("Landing").Start();
		await SettleAsync(automation);
		AssertSends(Only("Combat"));
		Assert.Equal([_Entries[1]], Supervisor.Paused);
	}

	/// <summary>Nothing of ours is in front: the last one pauses after a moment, and keeps its outputs.</summary>
	[Fact]
	public async Task OutOfBothPrograms_TheLastOnePausesWhereItIs()
	{
		Follow("Combat", 1);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		_Programs.Focus("explorer.exe");
		await SettleAsync(automation);
		AssertSends(Only("Landing"));

		_Clock.Pass(automation.PauseDelay);
		await SettleAsync(automation);
		Until(() => _Driver.Sender is null, "It still sends.");
		Assert.Equal("1", _Driver.Of(Only("Landing")));
		Assert.Equal((ProfileRunState.Paused, ProfileRunState.Paused), (automation.StatusOf("Combat").State, automation.StatusOf("Landing").State));

		_Programs.Focus("Combat.exe");
		await SettleAsync(automation);
		AssertSends(Only("Combat"));
	}

	[Fact]
	public async Task WhenItsProgramEnds_APausedProfileStops_WithoutAWord()
	{
		Follow("Combat", 1);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);

		_Programs.End("Combat.exe");
		await SettleAsync(automation);
		Assert.True(Only("Combat").HasEnded);
		Assert.Equal(ProfileRunState.Waiting, automation.StatusOf("Combat").State);
		AssertSends(Only("Landing"));

		// And the running one ends while the other one is paused.
		_Programs.Start("Combat.exe", focus: false);
		_Programs.Focus("Combat.exe");
		await SettleAsync(automation);
		_Programs.End("Combat.exe");
		await SettleAsync(automation);
		Assert.Equal("none, paused: Landing", State());
		Assert.Equal("1", _Driver.Of(Only("Landing")));
		Assert.Empty(_Said);
		Assert.Empty(_Failures);
	}

	[Fact]
	public async Task StartedByHand_ItRuns_UntilItIsStopped_AndTheOtherOneGoesOn()
	{
		Follow("Combat", 1);
		_Entries.Add(Save("Landing", 1));
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		await automation.RunByHandAsync("Landing").WaitAsync(Patience.Limit, Cancelled);
		AssertSends(Only("Landing"));
		Assert.Equal((ProfileRunState.Paused, "Landing"), (automation.StatusOf("Combat").State, automation.StatusOf("Combat").Behind));

		await automation.StopByHandAsync("Landing").WaitAsync(Patience.Limit, Cancelled);
		AssertSends(Only("Combat"));
		Assert.True(Only("Landing").HasEnded);
		Assert.Empty(Supervisor.Paused);
	}

	[Fact]
	public async Task StopAll_LeavesNoProcess_AndStartsNone()
	{
		Follow("Combat", 1);
		Follow("Landing", 1);
		Follow("Docking", 2);
		using var automation = Automate();
		foreach (var name in new[] { "Combat", "Landing", "Docking" })
		{
			_Programs.Start(name + ".exe");
			await SettleAsync(automation);
		}

		await automation.StopAllByHandAsync().WaitAsync(Patience.Limit, Cancelled);
		await SettleAsync(automation);
		Assert.Equal(3, _Processes.Count);
		Assert.All(_Processes, static process => Assert.True(process.HasEnded));
		Assert.Empty(_Failures);
	}

	/// <summary>A process that stayed would hold its output devices. The programs still run, so everything would start again.</summary>
	[Fact]
	public async Task Quitting_LeavesNoProcess_AndClosesTheWindowLast()
	{
		Follow("Combat", 1);
		Follow("Landing", 1);
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);

		var closed = 0;
		await new AppEnd(automation, Supervisor).QuitAsync(() =>
		{
			closed++;
			Assert.All(_Processes, static process => Assert.True(process.HasEnded));
			_Programs.Focus("Combat.exe");
		}).WaitAsync(Patience.Limit, Cancelled);
		await RunAsync(_Entries[0]);
		Assert.Equal((1, 2), (closed, _Processes.Count));
		Assert.Empty(_Failures);
	}

	/// <summary>The user went to the other program and quits before its profile has started.</summary>
	[Fact]
	public async Task Quitting_WhileOneIsStartingAndAnotherWaits_LeavesNoProcess()
	{
		Follow("Combat", 1);
		Follow("Landing", 1);
		_Next["Landing"] = static process => process.StartsLater = true;
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		Until(() => Of("Landing").Length == 1, "Nothing was started.");
		var later = RunAsync(_Entries[0]);
		var quits = new AppEnd(automation, Supervisor).QuitAsync(static () => { });
		Only("Landing").Start();
		await quits.WaitAsync(Patience.Limit, Cancelled);
		await later;
		Assert.Equal(2, _Processes.Count);
		Assert.All(_Processes, static process => Assert.True(process.HasEnded));
	}

	/// <summary>Another program has one of its outputs. Nobody else is disturbed until that is free.</summary>
	[Fact]
	public async Task WhenAnotherProgramHasItsOutput_ItTriesAgain_AndGoesOnByItself()
	{
		Follow("Combat", 1, 2);
		Follow("Docking", 2);
		Follow("Landing", 1);
		using var automation = Automate();
		foreach (var name in new[] { "Combat", "Docking", "Landing" })
		{
			_Programs.Start(name + ".exe");
			await SettleAsync(automation);
		}

		_Driver.Wanted = 1;
		_Programs.End("Landing.exe");
		_Programs.Focus("Combat.exe");
		await SettleAsync(automation);
		Until(() => automation.StatusOf("Combat").State == ProfileRunState.Blocked, "It doesn't say so.");
		Assert.Equal("“Combat” can’t run: another program uses VJoy1.", Assert.Single(_Said));
		var status = automation.StatusOf("Combat");
		Assert.Equal(("VJoy1", true), (status.TakenOutputs, status.TriesAgain));
		var claims = Only("Combat").Told.Count;
		for (var attempt = 1; attempt <= 3; attempt++)
		{
			_Clock.Pass(automation.RetryDelay);
			await SettleAsync(automation);
			await SettleAsync(automation);
			Assert.Equal(claims + attempt, Only("Combat").Told.Count);
		}

		Assert.Equal(["yield "], Only("Docking").Told);
		Assert.Equal("2", _Driver.Of(Only("Docking")));
		Assert.Single(_Said);

		_Driver.Wanted = null;
		_Driver.Release([1], _Driver.Foreign);
		_Clock.Pass(automation.RetryDelay);
		await SettleAsync(automation);
		AssertSends(Only("Combat"));
		Assert.Equal((ProfileRunState.Running, null), (automation.StatusOf("Combat").State, automation.StatusOf("Combat").TakenOutputs));
		Assert.Equal("1 2", _Driver.Of(Only("Combat")));
		Assert.Empty(_Failures);
	}

	[Fact]
	public async Task APausedProfileThatHadToBeEnded_IsTold_AndStillCountsAsPaused()
	{
		Create(canLend: true, patience: 100.Milliseconds);
		Follow("Combat", 1);
		Follow("Landing", 1);
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await SettleAsync(automation);
		Assert.Equal("“Combat” didn’t let go of VJoy1 and was ended. It goes on in Main, not in Landing.", Assert.Single(_Said));
		Assert.Equal(ProfileRunState.Paused, automation.StatusOf("Combat").State);

		_Programs.Focus("Combat.exe");
		await SettleAsync(automation);
		AssertSends(Of("Combat")[1]);
	}
}
