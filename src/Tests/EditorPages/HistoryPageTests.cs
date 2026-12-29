using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Going back and forward between the places that were visited.</summary>
public sealed class HistoryPageTests
{
	private static Task<EditorPage> OpenAsync() => EditorPage.OpenAsync(new EditorHost(Flight).With(Connected));

	/// <summary>The tab, the mode and what is selected.</summary>
	private static string At(EditorPage page) =>
		$"{page.All("button[id^=tab-].on").First().Text}, {page.Text("#mode-tree .row.on .nm")}, {page.All("#control-selected, #device-selected, .rt-row.on, .pf-version.on").FirstOrDefault()?.Text}";

	private static async Task<string[]> HistoryAsync(EditorPage page)
	{
		await page.ClickAsync("#history-open");
		string[] rows = [..page.All("#history-list .row").Select(static row => row.Text)];
		await page.PressAsync("Escape");
		return rows;
	}

	/// <summary>Stays at a place long enough for it to be one of the history.</summary>
	private static async Task<string> VisitAsync(EditorPage page, params string[] clicks)
	{
		foreach (var click in clicks)
		{
			await page.ClickAsync(click);
		}

		await page.PassAsync(1500);
		return At(page);
	}

	private static async Task<string[]> WalkAsync(EditorPage page) =>
	[
		await VisitAsync(page, "[data-mode=landing]", "main [data-route=landing-yaw]"),
		await VisitAsync(page, "#tab-inputs"),
		await VisitAsync(page, "[data-device='Right stick']", "main [data-control=Z]"),
		await VisitAsync(page, "#tab-outputs"),
		await VisitAsync(page, "[data-mode=gimbals]"),
		await VisitAsync(page, "#tab-devices", "#devices-list [data-device='device/right']"),
		await VisitAsync(page, "#tab-profile"),
		await VisitAsync(page, "#tab-routes"),
	];

	[Fact]
	public async Task BackAndForward_GoThroughEveryPlace()
	{
		await using var page = await OpenAsync();
		var places = await WalkAsync(page);
		Assert.True(page.One("#forward").IsDisabled);

		foreach (var place in places[..^1].Reverse())
		{
			await page.ClickAsync("#back");
			Assert.Equal(place, At(page));
		}

		foreach (var place in places[1..])
		{
			await page.ClickAsync("#forward");
			Assert.Equal(place, At(page));
		}

		await page.PressAsync("Alt+ArrowLeft");
		Assert.Equal(places[^2], At(page));
		await page.PressAsync("Alt+ArrowRight");
		Assert.Equal(places[^1], At(page));
	}

	[Fact]
	public async Task AReload_KeepsThePlaceAndTheHistory_AndTheAddressHasNoKey()
	{
		await using var page = await OpenAsync();
		Assert.DoesNotContain(EditorHost.Token, page.Address, StringComparison.Ordinal);
		Assert.Contains("/#profile=", page.Address, StringComparison.Ordinal);
		var places = await WalkAsync(page);
		await page.ClickAsync("#back");
		await page.ClickAsync("#back");
		var before = await HistoryAsync(page);

		await page.ReloadAsync();
		await page.UntilAsync(() => At(page) == places[^3]);

		Assert.Equal(before, await HistoryAsync(page));
		Assert.DoesNotContain(EditorHost.Token, page.Address, StringComparison.Ordinal);
		await page.ClickAsync("#back");
		Assert.Equal(places[^4], At(page));
	}

	[Fact]
	public async Task TheList_IsFilteredByTyping_AndEnterGoesThere()
	{
		await using var page = await OpenAsync();
		var places = await WalkAsync(page);
		await page.ClickAsync("main [data-route]");

		await page.PressAsync("Alt+ArrowDown");
		Assert.Equal("history-list", page.FocusedId);
		await page.TypeAsync("profile");
		Assert.Single(page.All("#history-list .row"));
		await page.PressAsync("Enter");

		Assert.False(page.Has("#history"));
		Assert.Equal(places[^2], At(page));
	}

	[Fact]
	public async Task TheArrowsInAList_AddOnePlaceOnly()
	{
		await using var page = await OpenAsync();
		await VisitAsync(page, "main [data-route=mouse-x]");
		var before = await HistoryAsync(page);
		await page.FocusAsync("#routes-list");

		for (var number = 0; number < 8; number++)
		{
			await page.PressAsync("ArrowDown");
			await page.PassAsync(60);
		}

		var selected = At(page);
		await VisitAsync(page, "#tab-devices");
		Assert.InRange((await HistoryAsync(page)).Length - before.Length, 1, 2);
		await page.ClickAsync("#back");
		Assert.Equal(selected, At(page));
	}

	[Fact]
	public async Task APlaceThatIsGone_IsSkipped()
	{
		await using var page = await OpenAsync();
		var first = await VisitAsync(page, "main [data-route=yaw]");
		await VisitAsync(page, "main [data-route=center]");
		await VisitAsync(page, "#tab-profile");
		await VisitAsync(page, "#tab-routes");
		await page.ClickAsync("#delete-route");
		await VisitAsync(page, "#tab-inputs");

		Assert.DoesNotContain(await HistoryAsync(page), static row => row.Contains("Center view", StringComparison.Ordinal));
		for (var tries = 0; tries < 5 && At(page) != first; tries++)
		{
			await page.ClickAsync("#back");
		}

		Assert.Equal(first, At(page));
	}
}
