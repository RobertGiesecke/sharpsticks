using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Two profiles that start with the same program: which one goes first.</summary>
public sealed class StartOrderPageTests : StartsPageTestBase
{
	private static readonly ProfileOrder _FlightFirst = new() { First = "flight", Second = "other" };

	/// <summary>Other runs with its program, and Flight has just got the same one.</summary>
	private async Task<EditorPage> OpenBothAsync()
	{
		_Programs.Start("Game.exe");
		var page = await OpenAsync(Flight, StartedBy("Other"));
		await StateAsync(page, "Not running, “Other” runs instead");
		await page.ChooseAsync("#pf-how", "With a program");
		await page.UntilAsync(() => page.Has("#picker"));
		await page.TypeAsync("Game.exe");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has("#order-ask"));
		return page;
	}

	private static Task ChooseAsync(EditorPage page, string where, string name) => page.ClickAsync(page.One(where).All("button").Single(button => button.Text == name));

	[Fact]
	public async Task TheSameProgram_AsksWhichProfileGoesFirst_AndKeepsTheAnswer()
	{
		var page = await OpenBothAsync();
		var ask = page.One("#pf-ask-other");
		Assert.StartsWith("Flight and Other both start with Game.exe. Which one goes first?", ask.Text);
		// The answer there is a setting anyway.
		Assert.Empty(ask.All("input"));
		Assert.Equal(2, ask.All("button").Count());
		Assert.Contains("want to run now. Which one goes first?", page.Text("#order-ask"));
		Assert.True(page.One("#order-ask input[type=checkbox]").IsChecked);
		// The one that ran goes on meanwhile.
		Assert.Equal("Not running, “Other” runs instead", page.Text("#pf-state"));

		await ChooseAsync(page, "#order-ask", "Flight");
		await StateAsync(page, "Running");
		await page.UntilAsync(() => !page.Has("#order-ask") && !page.Has("#pf-ask-other") && page.Has(".pf-order"));
		Assert.StartsWith("Goes before Other", page.Text(".pf-order"));
		Assert.Equal([_FlightFirst], _Settings.Read().Order!.Value);

		await ChooseAsync(page, ".pf-order", "Swap");
		await page.UntilAsync(() => page.Text(".pf-order").StartsWith("Goes after Other", StringComparison.Ordinal) && page.Text("#pf-state") != "Running");
	}

	[Fact]
	public async Task AnAnswerForThisTime_IsNotKept()
	{
		var page = await OpenBothAsync();
		await page.ClickAsync("#order-ask input[type=checkbox]");

		await ChooseAsync(page, "#order-ask", "Flight");

		await StateAsync(page, "Running");
		await page.UntilAsync(() => !page.Has("#order-ask"));
		Assert.False(page.Has(".pf-order"));
		Assert.True(_Settings.Read().Order is null or { IsEmpty: true });
	}

	[Fact]
	public async Task TheSettings_ListTheOrders_AndForgetThem()
	{
		var page = await OpenBothAsync();
		await ChooseAsync(page, "#order-ask", "Flight");
		await page.UntilAsync(() => page.Has("#pf-all-orders"));

		await page.ClickAsync("#pf-all-orders");
		Assert.StartsWith("Flight goes before Other", page.Text("#settings .settings-order"));

		await ChooseAsync(page, "#settings .settings-order", "Ask again");
		await page.UntilAsync(() => page.Has("#settings-order-none"));
		Assert.Equal("No order has been chosen yet.", page.Text("#settings-order-none"));
		Assert.True(_Settings.Read().Order is null or { IsEmpty: true });

		await page.ClickAsync("#settings-close");
		Assert.False(page.Has("#settings"));
		Assert.True(page.Has("#pf-how"));
		await page.UntilAsync(() => page.Has("#order-ask"));
	}

	[Fact]
	public async Task AProfileThatWasStartedByHand_Runs_UntilAutomatic()
	{
		var page = await OpenAsync(Flight, StartedBy("Other"));
		await page.ClickAsync("#pf-run");
		await StateAsync(page, "Running");

		_Programs.Start("Game.exe");
		await page.UntilAsync(() => page.Has("#automatic"));
		Assert.Equal("Running", page.Text("#pf-state"));

		await page.ClickAsync("#automatic");
		await StateAsync(page, "Not running, “Other” runs instead");
		Assert.False(page.Has("#automatic"));
	}

	[Fact]
	public async Task ByHandAgain_TakesTheProgramsOutOfTheProfile()
	{
		var page = await OpenAsync(StartedBy("Flight"));
		await StateAsync(page, "Waiting for Game.exe");

		await page.ChooseAsync("#pf-how", "By hand");

		await page.UntilAsync(() => page.Host.Stored("flight").Activation is null && page.Has("#pf-run"));
		await StateAsync(page, "Not running");
	}
}
