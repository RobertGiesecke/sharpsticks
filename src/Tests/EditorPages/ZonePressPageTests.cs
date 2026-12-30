using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>When a zone counts as pressed: one that is held for as long as the axis is there, and one that taps for the time of its tap.</summary>
public sealed class ZonePressPageTests
{
	private const string Route = "zones";

	private static string Zone(string id, double min, double max, int button, string more = "") => FormattableString.Invariant(
		$$"""{ "id": "{{id}}", "min": {{min}}, "max": {{max}}, "target": { "kind": "outputButton", "output": "vjoy", "button": {{button}} }{{more}} }""");

	private const string Taps = """, "mode": "pulse" """;
	private const string Leaves = """, "mode": "pulse", "inverted": true""";
	private const string Outside = """, "inverted": true""";

	private static ProfileDocument Profile(params string[] zones) => Change("Press", more:
		$$"""{ "kind": "zones", "id": "{{Route}}", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "x" }, "zones": [{{string.Join(", ", zones)}}] }""");

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(params string[] zones)
	{
		var host = new EditorHost(Profile(zones)) { IsRunning = true };
		var run = new LiveRun(host);
		run.Set(Route, LiveRun.Axis(0.9, 0.0));
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync($"main [data-route={Route}]");
		await page.UntilAsync(() => run.Asked.Count > 0 && page.Has("#live-mode") && page.Has("#live-note") | !page.Has("#zone-strip .zone-input"));
		return (page, run);
	}

	/// <summary>What stands beside the outputs of the zones.</summary>
	private static string Said(EditorPage page) => string.Join(' ', page.All(".pick-zone-out").Select(static line => line.Children.Last().Text));

	/// <summary>The zones that are orange in the bar.</summary>
	private static string Lit(EditorPage page) => string.Concat(page.All("#zone-strip rect[fill-opacity]").Index().Where(static zone => zone.Item["fill"] == "var(--live)").Select(static zone => zone.Index));

	private static async Task MoveAsync(EditorPage page, LiveRun run, double value, bool presses, bool isActive = true)
	{
		run.Set(Route, LiveRun.Axis(value, presses ? 1.0 : 0.0, isActive));
		await page.PassAsync(1);
	}

	[Theory]
	[InlineData(Taps, -0.5)]
	[InlineData(Leaves, 0.5)]
	public async Task ATap_IsShownForAMoment_WhereverTheAxisStaysThen(string how, double there)
	{
		var (page, run) = await OpenAsync(Zone("z", -1.0, 0.0, 20, how));
		await using var _ = page;
		await MoveAsync(page, run, -there, false);
		await page.PassAsync(300);
		Assert.Equal("released", Said(page));

		await MoveAsync(page, run, there, true);
		Assert.Equal("pressed", Said(page));
		Assert.Equal(there < 0.0 ? "0" : "", Lit(page));

		// Its 50 ms are over, but nobody could have seen that.
		await page.PassAsync(50);
		await MoveAsync(page, run, there, false);
		Assert.Equal("pressed", Said(page));
		await page.PassAsync(200);
		Assert.Equal("released", Said(page));
		Assert.Equal(there < 0.0 ? "0" : "", Lit(page));
	}

	[Fact]
	public async Task ALongTap_IsShownUntilTheProfileEndsIt_AlsoAfterTheAxisHasLeft()
	{
		var (page, run) = await OpenAsync(Zone("z", -1.0, 0.0, 20, $"""{Taps}, "pulseMs": 1000"""));
		await using var _ = page;
		await MoveAsync(page, run, -0.5, true);
		await MoveAsync(page, run, 0.5, true);
		await page.PassAsync(700);
		Assert.Equal(("pressed", ""), (Said(page), Lit(page)));
		await MoveAsync(page, run, 0.5, false);
		Assert.Equal("released", Said(page));
	}

	/// <summary>The profile only says that one of them presses.</summary>
	[Fact]
	public async Task BesideAZoneThatIsHeld_ATapIsTimed()
	{
		var (page, run) = await OpenAsync(Zone("a", -1.0, 0.0, 20, $"""{Taps}, "pulseMs": 500"""), Zone("b", -1.0, -0.2, 21), Zone("c", 0.0, 0.5, 22, Outside));
		await using var _ = page;
		await MoveAsync(page, run, 0.2, false);
		await page.PassAsync(300);
		Assert.Equal(("released released released", "2"), (Said(page), Lit(page)));

		await MoveAsync(page, run, -0.5, true);
		await page.PassAsync(400);
		Assert.Equal(("pressed pressed pressed", "01"), (Said(page), Lit(page)));
		await page.PassAsync(200);
		Assert.Equal(("released pressed pressed", "01"), (Said(page), Lit(page)));
	}

	[Fact]
	public async Task WhereTheAxisAlreadyWas_NothingIsPressed_AndSoItIsWhileTheModeHidesTheRoute()
	{
		var (page, run) = await OpenAsync(Zone("z", -1.0, 0.0, 20, Taps), Zone("y", 0.0, 1.0, 21, Taps));
		await using var _ = page;
		Assert.Equal(("released released", "1"), (Said(page), Lit(page)));

		run.Set(Route, LiveRun.Axis(-0.5, isActive: false));
		await page.PassAsync(1);
		Assert.Equal(("released released", "0"), (Said(page), Lit(page)));

		// It taps when the mode comes back, as if the axis had just got there.
		await MoveAsync(page, run, -0.5, true);
		Assert.Equal("pressed released", Said(page));
	}

	/// <summary>With the pointer on the bar, while nothing is live.</summary>
	[Fact]
	public async Task TheSimulatedInput_TapsToo()
	{
		await using var page = await EditorPage.OpenAsync(Profile(Zone("z", -1.0, 0.0, 20, Taps), Zone("y", 0.5, 1.0, 21)));
		await page.ClickAsync($"main [data-route={Route}]");
		await page.PlaceAsync("#zone-strip", 0.0, 62.0, 388.0);
		await page.PointerAsync("#zone-strip", "down", 0.0);
		await page.PointAtAsync("#zone-strip", 350.0, 30.0);
		await page.PassAsync(300);
		Assert.Equal(("released pressed", "1"), (Said(page), Lit(page)));

		await page.PointAtAsync("#zone-strip", 60.0, 30.0);
		Assert.Equal(("pressed released", "0"), (Said(page), Lit(page)));
		await page.PassAsync(250);
		Assert.Equal(("released released", "0"), (Said(page), Lit(page)));
	}

	[Fact]
	public async Task TheOutput_IsLitInItsList_ForTheTapOnly()
	{
		var (page, run) = await OpenAsync(Zone("z", -1.0, 0.0, 20, Taps));
		await using var _ = page;
		await page.ClickAsync("#tab-outputs");
		await page.UntilAsync(() => page.Has("[data-control='Button 20'] .live-dot"));
		bool IsLit() => page.One("[data-control='Button 20'] .live-dot").HasClass("lit");
		await page.UntilAsync(() => run.Asked[^1].Routes.Contains(Route));
		await MoveAsync(page, run, -0.5, true);
		Assert.True(IsLit());
		await MoveAsync(page, run, -0.5, false);
		await page.PassAsync(250);
		Assert.False(IsLit());
	}
}
