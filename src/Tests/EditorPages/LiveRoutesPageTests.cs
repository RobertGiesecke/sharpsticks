using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What the page shows of a profile that runs: the marks of the rows, the mode, and the details of the selected route.</summary>
public sealed class LiveRoutesPageTests
{
	private static readonly string[] _Main = [..Flight.Routes!.Value.Where(static route => route.Layer == "main").Select(static route => route.Id).Order()];

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(ProfileDocument? profile = null)
	{
		var host = new EditorHost(profile ?? Flight) { IsRunning = true };
		var run = new LiveRun(host);
		var page = await EditorPage.OpenAsync(host);
		await page.UntilAsync(() => run.Asked.Count > 0 && page.Has("#live-mode"));
		return (page, run);
	}

	private static string[] Routes(LiveRun run) => [..run.Asked[^1].Routes.Order()];

	/// <summary>How the bar of a row is drawn, or whether its dot is lit. Null for an empty one.</summary>
	private static string? Mark(EditorPage page, string row)
	{
		var found = page.One(row);
		return found.Find(".live-bar") is { } bar ? bar.Find("i")?["style"] : found.One(".live-dot").HasClass("lit") ? "lit" : null;
	}

	private static string? OfRoute(EditorPage page, string route) => Mark(page, $"#routes-scroll [data-route={route}]");
	private static string Bar(double from, double width) => LiveBar.OfAxis(2.0 * width - 1.0, -1.0).Replace("translateX(0%)", FormattableString.Invariant($"translateX({from * 100.0:0.#}%)"), StringComparison.Ordinal);
	private static string[] Stages(EditorPage page) => [..page.All("#stages .m").Select(static stage => stage.Text)];
	private static string[] LiveModes(EditorPage page) => [..page.All(".mode-row").Where(static row => row.All(".m").Any(static note => note.HasClass("live"))).Select(static row => row["data-mode"]!)];

	[Fact]
	public async Task ThePage_AsksForTheRoutesItShows()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		Assert.Equal(_Main, Routes(run));

		await page.FocusAsync("#routes-list");
		await page.TypeAsync("pitch");
		await page.UntilAsync(() => Routes(run) is ["pitch"]);
		await page.PressAsync("Escape");
		await page.UntilAsync(() => Routes(run).SequenceEqual(_Main));

		// One is left for the mode, which the tree shows on every tab.
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => Routes(run).Length == 1);
		run.Enter("gimbals");
		await page.UntilAsync(() => LiveModes(page) is ["gimbals"]);
	}

	/// <summary>The bar of a route is its input as the device reports it, also while the mode doesn't use the route.</summary>
	[Fact]
	public async Task ARow_ShowsWhereItsInputIs()
	{
		var (page, run) = await OpenAsync(Change("Bars",
			""" "devices": { "left": { "axes": { "slider1": { "neutral": { "kind": "min" } } } }, "right": {}, "pedals": {} } """,
			"""{ "kind": "axis", "id": "small", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "x", "invert": true }, "target": { "output": "vjoy", "axis": "slider2" }, "scale": 0.2, "offset": 0.5 }"""));
		await using var _ = page;

		run.Set("small", LiveRun.Axis(0.5) with { Normalized = -0.5, Scaled = 0.4, Output = 0.4 });
		await page.UntilAsync(() => OfRoute(page, "small") == Bar(0.5, 0.25));
		run.Set("small", LiveRun.Axis(-0.5, isActive: false));
		await page.UntilAsync(() => OfRoute(page, "small") == Bar(0.25, 0.25));
		// It rests at an end, so its bar begins there.
		run.Set("zoom", LiveRun.Axis(0.5));
		await page.UntilAsync(() => OfRoute(page, "zoom") == Bar(0.0, 0.75));

		Assert.Null(OfRoute(page, "fire"));
		run.Set("fire", LiveRun.Button(true));
		await page.UntilAsync(() => OfRoute(page, "fire") == "lit");
		run.Set("fire", LiveRun.Button(false));
		await page.PassAsync(1000);
		await page.UntilAsync(() => OfRoute(page, "fire") is null);
	}

	[Fact]
	public async Task AnOutput_ShowsWhatItGets()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device='vJoy 1']");
		await page.UntilAsync(() => Routes(run).Contains("roll"));

		run.Set("roll", LiveRun.Axis(-0.6, 0.5));
		run.Set("fire", LiveRun.Button(true));

		await page.UntilAsync(() => Mark(page, "#controls [data-control=X]") == Bar(0.5, 0.25) && Mark(page, "#controls [data-control='Button 1']") == "lit");
		run.Set("roll", LiveRun.Axis(-0.6, isActive: false));
		await page.UntilAsync(() => Mark(page, "#controls [data-control=X]") is null);
	}

	[Fact]
	public async Task TheModeThatIsOn_IsMarkedInTheTree_AndNamedInTheHeader()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		Assert.Equal("Live mode: Main", page.Text("#run-state"));

		foreach (var (mode, name) in new[] { ("gimbals", "Gimbals"), ("gimbals-fine", "Gimbals fine"), ("landing", "Landing"), ("main", "Main") })
		{
			run.Enter(mode);
			await page.UntilAsync(() => page.Text("#live-mode") == name);
			Assert.Equal([mode], LiveModes(page));
		}
	}

	[Fact]
	public async Task TheSelectedRoute_FollowsItsInput_AndSaysWhereItIsOff()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		await page.ClickAsync("main [data-route=roll]");

		run.Set("roll", LiveRun.Axis(0.25, 0.1));
		await page.UntilAsync(() => page.Has("#live-note") && Stages(page) is ["0.250", "0.250", "0.250", "0.100", "0.100"]);
		Assert.Equal("Input | live", page.One("#live-note").Parts);
		Assert.False(page.Has("#sim"));
		var at = (page.One("#dot")["cx"], page.One("#dot")["cy"]);
		run.Set("roll", LiveRun.Axis(0.5, 0.3));
		await page.UntilAsync(() => (page.One("#dot")["cx"], page.One("#dot")["cy"]) != at);

		run.Set("roll", LiveRun.Axis(0.75, isActive: false));
		run.Enter("gimbals");
		await page.UntilAsync(() => page.Text("#live-note").EndsWith("Gimbals", StringComparison.Ordinal) && Stages(page)[^1] == "–");
		Assert.Equal(["0.750", "0.750", "0.750"], Stages(page)[..3]);
		Assert.Equal("Input | live | Off in Gimbals", page.One("#live-note").Parts);
	}

	[Fact]
	public async Task TheLeverOfABlend_AndTheMixedCurve_Follow()
	{
		var (page, run) = await OpenAsync(Change("Blend", more: AxisRoute("blend", "left", "x", "slider2",
			more: """, "modifier": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.2 }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "y", "mode": "unsigned" } }] }""")));
		await using var _ = page;
		await page.ClickAsync("main [data-route=blend]");

		run.Set("blend", LiveRun.Axis(0.5) with { Blend = 0.25 });
		await page.UntilAsync(() => page.Has("#lever-live") && page.One("#lever-live").Value == "25");
		var mix = page.One("#mix-path")["d"];
		run.Set("blend", LiveRun.Axis(0.5) with { Blend = 0.75 });

		await page.UntilAsync(() => page.One("#lever-live").Value == "75" && page.One("#mix-path")["d"] != mix);
	}

	[Fact]
	public async Task TheSelectedButton_SaysWhetherItIsPressed()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		await page.ClickAsync("main [data-route=fire]");
		run.Set("fire", LiveRun.Button(false));
		await page.UntilAsync(() => page.Has("#live-button") && page.Text("#live-button") == "Input and output are released");

		run.Set("fire", LiveRun.Button(true));

		await page.UntilAsync(() => page.Text("#live-button") == "Input and output are pressed");
	}

	[Fact]
	public async Task AnEditThatWaits_DoesNotStopTheValues_AndApplyAsksAgain()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		await page.ClickAsync("main [data-route=roll]");
		run.Set("roll", LiveRun.Axis(0.25));
		await page.UntilAsync(() => page.Has("#live-note"));

		await page.EnterAsync("#p-exponent", "3");
		run.Set("roll", LiveRun.Axis(0.5));
		await page.UntilAsync(() => Stages(page)[0] == "0.500");

		var questions = run.Asked.Count;
		await page.ClickAsync("#apply");
		await page.UntilAsync(() => run.Asked.Count > questions);
		run.Set("roll", LiveRun.Axis(0.75));
		await page.UntilAsync(() => page.Has("#live-note") && Stages(page)[0] == "0.750");
	}

	[Fact]
	public async Task AfterAStop_NothingIsLive_AndAStartAsksAgain()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		run.Set("roll", LiveRun.Axis(0.5));
		await page.UntilAsync(() => OfRoute(page, "roll") is not null);

		await page.ClickAsync("#run");
		await page.UntilAsync(() => page.Text("#run") == "Start");
		// Still on its way.
		run.Set("roll", LiveRun.Axis(0.25));
		await page.PassAsync(1000);
		Assert.Empty(page.All(".live-bar > i"));
		Assert.Empty(LiveModes(page));
		Assert.False(page.Has("#live-mode"));

		var questions = run.Asked.Count;
		await page.ClickAsync("#run");
		await page.UntilAsync(() => page.Has("#live-mode") && OfRoute(page, "roll") is not null);
		Assert.True(run.Asked.Count > questions);
	}

	/// <summary>The app leaves values out for a page that is too slow, and tells it then.</summary>
	[Fact]
	public async Task ValuesThatWereLeftOut_AreAskedForAgain()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		var questions = run.Asked.Count;

		run.Tell("""{"type":"events.dropped"}""");

		await page.UntilAsync(() => run.Asked.Count > questions);
		Assert.Equal(run.Asked[questions - 1].Routes.Order(), Routes(run));
	}

	[Fact]
	public async Task TheZones_Follow_WhileAnEdgeIsTyped()
	{
		var (page, run) = await OpenAsync(Change("Zones", more:
			"""{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "x" }, "zones": [{ "id": "low", "min": -1, "max": -0.4, "target": { "kind": "outputButton", "output": "vjoy", "button": 20 } }, { "id": "high", "min": 0.2, "max": 0.8, "target": { "kind": "outputButton", "output": "vjoy", "button": 21 } }] }"""));
		await using var _ = page;
		await page.ClickAsync("main [data-route=zones]");
		string? Strip() => string.Join(' ', page.One("#zone-strip").All("path").Select(static path => path["d"]));
		var before = Strip();
		run.Set("zones", LiveRun.Axis(-0.5));
		await page.UntilAsync(() => Strip() != before);
		before = Strip();

		await page.FillAsync("#zone-0-to", "-0.");
		run.Set("zones", LiveRun.Axis(0.5));

		await page.UntilAsync(() => Strip() != before);
		Assert.Equal(("zone-0-to", "-0."), (page.FocusedId, page.One("#zone-0-to").Value));
	}
}
