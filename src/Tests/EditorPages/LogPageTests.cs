using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The page with what SharpSticks and the running profile have said.</summary>
public sealed class LogPageTests
{
	private readonly AppLog _Log = new() { Folders = [] };

	private async Task<EditorPage> OpenAsync()
	{
		var host = new EditorHost(Flight);
		host.Services = host.Services with { Log = _Log };
		var page = await EditorPage.OpenAsync(host);
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("show the log");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has("#log .log-row") || page.Has("#log-none") && page.Text("#log-none") != "Loading…");
		return page;
	}

	private static string[] Rows(EditorPage page) => [..page.All("#log .log-row").Select(static row => $"{row.One(".log-source").Text}: {row.One(".log-text").Text}")];

	[Fact]
	public async Task TheNewestIsAtTheTop_AndNewOnesComeByThemselves()
	{
		_Log.Add(null, "No profile runs.");
		_Log.Add("Flight", "Runs.");
		await using var page = await OpenAsync();
		Assert.Equal(["Flight: Runs.", "SharpSticks: No profile runs."], Rows(page));

		_Log.Add("Flight", "It failed.");
		_Log.Add("Flight", "It failed.");
		await page.UntilAsync(() => Rows(page).Length == 3);
		await page.UntilAsync(() => Rows(page)[0].Replace(" ", string.Empty, StringComparison.Ordinal) == "Flight:Itfailed.2times");

		await page.ClickAsync("#log-copy");
		var copied = page.Clipboard!.Trim().Split('\n');
		Assert.EndsWith(" SharpSticks: No profile runs.", copied[0], StringComparison.Ordinal);
		Assert.EndsWith(" Flight: It failed. (2 times)", copied[2], StringComparison.Ordinal);

		await page.PressAsync("Escape");
		Assert.False(page.Has("#log"));
	}

	[Fact]
	public async Task WithoutEntries_ItSaysSo_AndTheSettingsLeadHere()
	{
		await using var page = await OpenAsync();
		Assert.Equal("log-lines", page.FocusedId);
		Assert.Contains("Nothing has been said yet", page.Text("#log-none"), StringComparison.Ordinal);
		Assert.False(page.Has("#log-copy"));
		await page.ClickAsync("#log-close");
		await page.FollowAsync("page=settings");
		await page.UntilAsync(() => page.Has("#settings-log"));
		await page.ClickAsync("#settings-log");
		Assert.True(page.Has("#log") && !page.Has("#settings"));
	}
}