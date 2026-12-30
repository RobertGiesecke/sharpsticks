using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>How a profile starts is the same in every window, and it is no edit. Programs and orders have cards.</summary>
public sealed class StartsElsewherePageTests : StartsPageTestBase
{
	[Fact]
	public async Task TheOtherWindow_HasTheProgram_AndItsEditsAndUndoLeaveItAlone()
	{
		_Programs.Start("Other.exe");
		var here = await OpenAsync(Flight);
		await using var there = await EditorPage.OpenAsync(here.Host);
		var windows = new TwoWindows(here, there);
		await there.ClickAsync("#tab-profile");

		await here.ChooseAsync("#pf-how", "With a program");
		await here.UntilAsync(() => here.Has("#picker"));
		await here.TypeAsync("Game");
		await here.PressAsync("Enter");
		await windows.UntilAsync(() => there.One("#pf-how").Value == "program" && there.Text("#pf-state") == "Waiting for Game.exe");
		Assert.Contains("Game.exe", there.Text(".pf-program"), StringComparison.Ordinal);
		Assert.True(there.One("#undo").IsDisabled);

		await there.EnterAsync("#pf-name", "Renamed");
		await windows.UntilAsync(() => here.Host.Stored("flight") is { Name: "Renamed", Activation.Programs: ["Game.exe"] });
		Assert.False(here.Has("#draft-question") || there.Has("#draft-question"));
		await there.ClickAsync("#undo");
		await windows.UntilAsync(() => here.Host.Stored("flight") is { Name: "Flight", Activation.Programs: ["Game.exe"] });
		Assert.Equal("program", there.One("#pf-how").Value);

		// Without its last program it waits for the user to choose one.
		await there.ClickAsync(".pf-program [aria-label='Remove program']");
		await windows.UntilAsync(() => here.Text("#pf-state") == "No program chosen" && there.Text("#pf-state") == "No program chosen");
		await there.ChooseAsync("#pf-how", "By hand");
		await windows.UntilAsync(() => here.One("#pf-how").Value == "manual" && here.Host.Stored("flight").Activation is null);
		Assert.True(here.Has("#pf-run"));
	}

	[Fact]
	public async Task AProgramAndAnOrder_HaveCards()
	{
		_Programs.Start("Game.exe");
		var page = await OpenAsync(StartedBy("Flight"), StartedBy("Other"));
		await page.UntilAsync(() => page.Has("#order-ask"));
		await page.ClickAsync(page.All("#order-ask button").First(static button => button.Text.Contains("Flight", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Has(".pf-order"));

		var program = await page.CardAsync(".pf-program .carded");
		Assert.StartsWith("Game.exe", program, StringComparison.Ordinal);
		Assert.Contains("Running", program, StringComparison.Ordinal);
		Assert.Contains("Flight", program, StringComparison.Ordinal);
		await page.AwayAsync();

		var order = await page.CardAsync(".pf-order .carded");
		Assert.Contains(" before ", order, StringComparison.Ordinal);
		Assert.Contains("Which profile goes first", order, StringComparison.Ordinal);
		await page.AwayAsync();
		await page.ClickAsync("#pf-all-orders");
		Assert.Contains("Game.exe", await page.CardAsync(".settings-order .carded"), StringComparison.Ordinal);
	}
}