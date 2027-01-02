namespace SharpSticks.Tests.EditorPages;

/// <summary>What many tests do with the picker and the search.</summary>
internal static class PageAnswers
{
	/// <summary>Answers the questions of the picker that is open, each with a few letters and Enter. It is closed then.</summary>
	public static async Task AnswerAsync(this EditorPage page, params string[] answers)
	{
		foreach (var answer in answers)
		{
			Assert.True(page.Has("#picker"), $"No picker is open for “{answer}”.");
			await page.FillAsync("#picker-text", answer);
			await page.PressAsync("Enter");
		}

		Assert.False(page.Has("#picker"), page.Has("#picker") ? page.One("#picker").Parts : null);
	}

	/// <summary>Answers a question after which another one comes.</summary>
	public static async Task GiveAsync(this EditorPage page, string answer)
	{
		await page.FillAsync("#picker-text", answer);
		await page.PressAsync("Enter");
		Assert.True(page.Has("#picker"), $"No question comes after “{answer}”.");
	}

	/// <summary>Clicks the line of the picker that begins with this.</summary>
	public static Task PickAsync(this EditorPage page, string text) =>
		page.ClickAsync(page.All("#pick-list .pick-row").First(row => row.Text.StartsWith(text, StringComparison.Ordinal)));

	public static string Question(this EditorPage page) => page.One("#picker")["aria-label"]!;

	/// <summary>What the picker offers for what is typed.</summary>
	public static async Task<string[]> OfferedAsync(this EditorPage page, string typed)
	{
		await page.FillAsync("#picker-text", typed);
		return [..page.All("#pick-list .pick-row").Select(static row => row.Text)];
	}

	/// <summary>The actions that the search finds.</summary>
	public static async Task<string[]> ActionsAsync(this EditorPage page, string typed)
	{
		await page.PressAsync("Ctrl+k");
		await page.ClickAsync("[data-group=Actions]");
		await page.FillAsync("#search-text", typed);
		string[] found = [..page.All("#search-list .row").Select(static row => row.One(".nm").Text)];
		await page.PressAsync("Escape");
		if (page.Has("#search"))
		{
			await page.PressAsync("Escape");
		}

		return found;
	}

	/// <summary>Does the first action that the search finds.</summary>
	public static async Task DoAsync(this EditorPage page, string typed)
	{
		await page.PressAsync("Ctrl+k");
		await page.ClickAsync("[data-group=Actions]");
		await page.FillAsync("#search-text", typed);
		await page.PressAsync("Enter");
		Assert.False(page.Has("#search"));
	}
}