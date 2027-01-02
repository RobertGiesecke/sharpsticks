using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Why a profile can't run: the first sentence in the header, and all of it in a panel below.</summary>
public sealed class CantRunPageTests
{
	private readonly MadeUpRuns _Runs = new();

	private async Task<EditorPage> OpenAsync(ProfileRunStatus status)
	{
		var host = _Runs.Host(Change("Combat"));
		_Runs.Set("combat", status with { State = ProfileRunState.Blocked }, hasProcess: false);
		return await EditorPage.OpenAsync(host);
	}

	[Theory]
	[InlineData("click")]
	[InlineData("Enter")]
	public async Task AMessageWithAllParts_IsAButton_AndThePanelHasThem(string how)
	{
		await using var page = await OpenAsync(new() { State = default, Reason = "The lights can’t be set.", Explanation = "Another program has them.", Command = "lights --free" });
		Assert.Equal(("Can’t run: The lights can’t be set.", "BUTTON"), (page.Text("#run-text"), page.One("#run-text").Tag.ToUpperInvariant()));
		Assert.Equal("Can’t run: The lights can’t be set. Another program has them.", page.One("#run-text")["title"]);
		Assert.False(page.Has("#run-panel"));

		if (how == "click")
		{
			await page.ClickAsync("#run-text");
		}
		else
		{
			await page.FocusAsync("#run-text");
			await page.PressAsync("Enter");
		}

		Assert.Equal(("Can’t run: The lights can’t be set.", "Another program has them.", "lights --free"), (page.Text("#run-message"), page.Text("#run-more"), page.Text("#run-command")));
		// Nothing of this PC is missing.
		Assert.False(page.Has("#run-panel-set-up") || page.Has("#run-set-up"));
		await page.ClickAsync("#run-copy");
		Assert.Equal("lights --free", page.Clipboard);

		await page.PressAsync("Escape");
		Assert.False(page.Has("#run-panel"));
		Assert.Equal("run-text", page.FocusedId);
	}

	[Fact]
	public async Task ALongTextFromElsewhere_IsCutAtAWord_AndWholeInThePanel()
	{
		const string text = "Unhandled exception in Acme.Lights: the device at index 3 did not answer\nwithin 500 ms.\n   at Acme.Lights.Open()";
		await using var page = await OpenAsync(new() { State = default, Reason = text });
		Assert.Equal("Can’t run: Unhandled exception in Acme.Lights: the device at index 3…", page.Text("#run-text"));
		await page.ClickAsync("#run-text");
		Assert.Equal($"Can’t run: {string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}", page.Text("#run-message"));
		Assert.False(page.Has("#run-more") || page.Has("#run-command"));
		// To pass it on, with its lines as they came.
		await page.ClickAsync("#run-copy");
		Assert.Equal($"Can’t run: {text}", page.Clipboard);
	}

	[Fact]
	public async Task AShortMessage_IsNoButton()
	{
		await using var page = await OpenAsync(new() { State = default, Reason = "vJoy is not installed." });
		Assert.Equal(("Can’t run: vJoy is not installed.", "SPAN"), (page.Text("#run-text"), page.One("#run-text").Tag.ToUpperInvariant()));
		// What a narrow window shows in its place, see search.css.
		Assert.Equal("Can’t run: vJoy is not installed.", page.One("#run-cut")["data-text"]);
	}

	[Fact]
	public async Task WhenItCanRun_ThePanelGoesAway_AndDoesNotComeBackByItself()
	{
		var status = new ProfileRunStatus { State = ProfileRunState.Blocked, Reason = "The lights can’t be set.", Explanation = "Another program has them." };
		await using var page = await OpenAsync(status);
		await page.ClickAsync("#run-text");
		_Runs.Set("combat", ProfileRunStatus.Stopped);
		await page.UntilAsync(() => !page.Has("#run-panel"));
		_Runs.Set("combat", status);
		await page.UntilAsync(() => page.Has("#run-text"));
		Assert.False(page.Has("#run-panel"));
	}
}
