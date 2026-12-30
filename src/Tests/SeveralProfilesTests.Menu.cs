using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

// The menu of the tray for a profile that can't run and tries again by itself. The way to the menu takes the focus from its program.
public sealed partial class SeveralProfilesTests
{
	private ProfileMenu Menu(ProfileAutomation automation) => ProfileMenu.Of([.._Entries], Supervisor, automation);
	private static string[] Lines(ProfileMenu menu) => [..menu.Lines.Select(static line => (line.IsMarked ? "* " : string.Empty) + line.Text)];

	private async Task FocusAsync(ProfileAutomation automation, string program)
	{
		_Programs.Focus(program);
		await SettleAsync(automation);
		await SettleAsync(automation);
	}

	/// <summary>It never had a process. Stop ends the trying as it ends a profile that its program has started: until that is started again.</summary>
	[Theory]
	[InlineData(1u, "Landing (can’t run, “Combat” still has VJoy1)")]
	[InlineData(3u, "Landing (can’t run, “Combat” may still press keys)")]
	public async Task TheMenu_StopsTheTryingOfAProfileWithoutAProcess(uint output, string line)
	{
		Create(shield: static played => played.Name == "Combat" ? new Shielded(played) { IsKillRefused = true } : played, patience: 100.Milliseconds);
		Follow("Combat", 1);
		Follow("Landing", output);
		_Next["Combat"] = static process => process.ToYield = Answer.Never;
		using var automation = Automate();
		_Programs.Start("Combat.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await FocusAsync(automation, "Landing.exe");
		_Programs.End("Combat.exe");
		await FocusAsync(automation, "Landing.exe");
		Assert.True(automation.StatusOf("Landing").TriesAgain);
		Assert.Equal(line, Lines(Menu(automation))[1]);

		await FocusAsync(automation, "explorer.exe");
		var menu = Menu(automation);
		Assert.Equal((line, "Landing", false), (Lines(menu)[1], menu.Stops?.Name, menu.HasStopAll));
		// The mark means that a profile runs.
		Assert.DoesNotContain(menu.Lines, static shown => shown.IsMarked);

		await menu.StopAsync(Supervisor, automation).WaitAsync(Patience.Limit, Cancelled);
		await FocusAsync(automation, "Landing.exe");
		Assert.Equal(ProfileRunState.Stopped, automation.StatusOf("Landing").State);
		menu = Menu(automation);
		Assert.Equal(("Landing", null), (Lines(menu)[1], menu.Stops));

		Only("Combat").End();
		Until(() => !_Cleaned.IsEmpty, "Its end was not noticed.");
		_Clock.Pass(TimeSpan.FromMinutes(5));
		await FocusAsync(automation, "explorer.exe");
		await FocusAsync(automation, "Landing.exe");
		Assert.Empty(Of("Landing"));

		_Programs.End("Landing.exe");
		await SettleAsync(automation);
		_Programs.Start("Landing.exe");
		await FocusAsync(automation, "Landing.exe");
		AssertSends(Only("Landing"));
	}

	/// <summary>It was paused, and another program has taken its output. The other paused one ran later, but it isn't what the user sees fail.</summary>
	[Fact]
	public async Task TheMenu_NamesTheProfileThatTriesAgain_BeforeAPausedOne()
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
		await FocusAsync(automation, "Combat.exe");
		Until(() => automation.StatusOf("Combat").TriesAgain, "It doesn't say so.");
		await FocusAsync(automation, "explorer.exe");
		var menu = Menu(automation);
		Assert.Equal(["Combat (can’t run, another program uses VJoy1)", "Docking (paused, Docking.exe is not in focus)", "Landing (waiting for Landing.exe)"], Lines(menu));
		Assert.Equal(("Combat", true), (menu.Stops?.Name, menu.HasStopAll));
		Assert.DoesNotContain(menu.Lines, static shown => shown.IsMarked);

		await menu.StopAsync(Supervisor, automation).WaitAsync(Patience.Limit, Cancelled);
		await FocusAsync(automation, "Combat.exe");
		Assert.True(Only("Combat").HasEnded);
		Assert.Equal(ProfileRunState.Stopped, automation.StatusOf("Combat").State);
		menu = Menu(automation);
		Assert.Equal(("Docking", false), (menu.Stops?.Name, menu.HasStopAll));
	}

	/// <summary>It is about the last thing that happened. Once another profile has run, the menu says what it says about every paused one.</summary>
	[Fact]
	public async Task TheMenu_ForgetsTheTrying_WhenAnotherProfileHasRun_OrItGoesOn()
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
		await FocusAsync(automation, "Combat.exe");
		Until(() => automation.StatusOf("Combat").TriesAgain, "It doesn't say so.");
		await FocusAsync(automation, "Docking.exe");
		AssertSends(Only("Docking"));
		var menu = Menu(automation);
		Assert.Equal(["Combat (paused, Combat.exe is not in focus)", "* Docking"], Lines(menu)[..2]);
		Assert.Equal("Docking", menu.Stops?.Name);

		await FocusAsync(automation, "Combat.exe");
		Assert.Equal("Combat (can’t run, another program uses VJoy1)", Lines(Menu(automation))[0]);
		_Driver.Wanted = null;
		_Driver.Release([1], _Driver.Foreign);
		_Clock.Pass(automation.RetryDelay);
		await SettleAsync(automation);
		AssertSends(Only("Combat"));
		Assert.Equal("* Combat", Lines(Menu(automation))[0]);
		Assert.Null(automation.TriedInVain);
	}
}