using SharpSticks.App;

namespace SharpSticks.Tests;

// Found while the repairs for what can come between were read.
public sealed partial class SeveralProfilesTests
{
	/// <summary>The one that runs hangs just when it gets its new state, so the user starts another one. That is the last thing they asked for.</summary>
	[Fact]
	public async Task AnApplyThatHasToAskTheDriver_DoesNotStopWhatWasStartedMeanwhile()
	{
		Shielded? first = null;
		Create(shield: played => played.Name == "Combat" ? first = new(played) { CanBeKilled = false } : played, patience: 500.Milliseconds);
		var (combat, landing) = (Save("Combat", 1), Save("Landing", 2));
		await RunAsync(combat);
		first!.Waits = static line => line == RunnerMessage.StopCommand;
		// Another output, so the profile has to start again.
		Save("Combat", 1, 3);
		var applied = Supervisor.ApplyAsync(combat);
		Assert.True(first.IsWaiting.Wait(Patience.Limit, Cancelled));
		var switched = RunAsync(landing);
		await switched;
		await applied.WaitAsync(Patience.Limit, Cancelled);
		first.Opened.Set();
		var hasEnded = Only("Landing").HasEnded;
		Of("Combat")[0].End();
		Assert.False(hasEnded, "It was stopped for a profile that nobody wants anymore.");
	}

	/// <summary>Combat ran by hand once. Now its program runs it, and must also end it.</summary>
	[Fact]
	public async Task WhatWasPickedByHandLongAgo_DoesNotCountAsPickedAgain()
	{
		var hosts = new HostsByState();
		Create(hosts);
		Follow("Combat", 1);
		_Entries.AddRange([Save("Landing", 1), Save("Docking", 1)]);
		hosts.Build("\"id\": \"Landing\"");
		var docking = hosts.Build("\"id\": \"Docking\"");
		using var automation = Automate();
		await automation.RunByHandAsync("Combat").WaitAsync(Patience.Limit, Cancelled);
		await automation.RunByHandAsync("Landing").WaitAsync(Patience.Limit, Cancelled);
		await automation.StopByHandAsync("Landing").WaitAsync(Patience.Limit, Cancelled);
		await SettleAsync(automation);

		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		await SettleAsync(automation);
		Assert.True(automation.IsAutomatic);
		await automation.RunByHandAsync("Docking").WaitAsync(Patience.Limit, Cancelled);
		docking.SetException(Broken("Pitch.cs(3): ; expected"));
		Until(() => automation.StatusOf("Docking").State == ProfileRunState.Blocked, "It doesn't say so.");
		await SettleAsync(automation);
		Assert.True(automation.IsAutomatic, "It counts as started by hand, and stays when its program ends.");
	}
}