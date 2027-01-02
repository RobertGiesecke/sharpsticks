using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Zones that only count from one side: when they are lit, and when they can't count at all.</summary>
public sealed class ZoneSidePageTests
{
	private static SharpSticks.Profiles.ProfileDocument Zoned(string zone) => Change("Zoned", more: $$"""
		{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" },
			"zones": [{ "id": "z1", {{zone}}, "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } }] }
		""");

	private static bool IsLit(EditorPage page) => page.One("#zone-strip rect[fill-opacity]")["fill"] == "var(--live)";

	/// <summary>Nothing is past the end of an axis, so the page says that nothing can come from there.</summary>
	[Fact]
	public async Task AtTheEnd_ItNeverCountsFromThere()
	{
		await using var page = await EditorPage.OpenAsync(Zoned("\"min\": 0.5, \"max\": 1"));
		await page.ClickAsync("main [data-route=zones]");
		await page.ClickAsync("#zones-advanced");
		Assert.False(page.Has("#zone-0-never"));
		await page.ChooseAsync("#zone-0-comes", "above only");
		await page.UntilAsync(() => page.Has("#zone-0-never"));
		Assert.Equal("Never true: the axis can’t come from above 1.", page.Text("#zone-0-never"));
		await page.ChooseAsync("#zone-0-comes", "below only");
		await page.UntilAsync(() => !page.Has("#zone-0-never"));
	}

	/// <summary>The page has only seen the axis inside, so what runs has to say it.</summary>
	[Fact]
	public async Task WhileItRuns_ItIsLitWhenItCounts()
	{
		var host = new EditorHost(Zoned("\"min\": 0.4, \"max\": 0.8, \"from\": \"above\"")) { IsRunning = true };
		var run = new LiveRun(host);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=zones]");
		foreach (var counts in (bool[])[true, false, true, false])
		{
			run.Set("zones", LiveRun.Axis(0.6, counts ? 1.0 : 0.0));
			await page.UntilAsync(() => IsLit(page) == counts);
		}
	}

	[Fact]
	public async Task WithoutTheProfile_ItCountsFromWhereTheInputCame()
	{
		await using var page = await EditorPage.OpenAsync(Zoned("\"min\": 0.4, \"max\": 0.6, \"from\": \"above\""));
		await page.ClickAsync("main [data-route=zones]");
		await page.PlaceAsync("#zone-strip", 0.0, 74.0, 388.0);
		await page.PointerAsync("#zone-strip", "down", 60.0, x: At(0.1));
		foreach (var (at, isLit) in ((double, bool)[])[(0.5, false), (0.9, false), (0.5, true), (0.45, true), (0.1, false), (0.5, false)])
		{
			await page.PointerAsync("#zone-strip", "move", 60.0, x: At(at));
			Assert.Equal((at, isLit), (at, IsLit(page)));
		}

		static double At(double value) => 12.0 + value * 364.0;
	}
}
