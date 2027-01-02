using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A smoothing in its three places: a route, an output axis, and an axis that is made from a value.</summary>
public sealed class SmoothingPageTests
{
	private const string Curve = """{ "kind": "curve", "max": 0.5 }""";

	private static string Route(string id, string target, string modifier = "") => AxisRoute(id, "left", "x", target, more: modifier.Length == 0 ? "" : $""", "modifier": {modifier} """);

	private static async Task<(EditorPage Page, LiveRun Run, List<string> Sent)> OpenAsync(ProfileDocument profile, bool isRunning = false)
	{
		var host = new EditorHost(profile) { IsRunning = isRunning };
		var run = new LiveRun(host);
		var sent = new List<string>();
		host.Instead = (request, ask) =>
		{
			if (request["type"]!.ToString() == "curve.tune")
			{
				sent.Add($"{request["curve"]} {request["values"]!.ToJsonString()}");
			}

			return ask();
		};
		return (await EditorPage.OpenAsync(host), run, sent);
	}

	private static ModifierDto? Stored(EditorPage page) => ((AxisRouteDto)page.Host.Stored("smooth").Routes!.Value.Single(static route => route.Id == "one")).Modifier;
	private static SmoothingDto? Output(EditorPage page, Axis axis) => Smoothings.Of(page.Host.Edited("smooth"), new() { Output = "vjoy", Axis = axis });

	private static async Task SelectOutputAsync(EditorPage page, string control)
	{
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync(page.All("main .row.ctl").First(row => row["data-control"] == control));
	}

	[Fact]
	public async Task ARoute_IsSmoothedInPlaceOfAStraightLine_AndAfterACurve()
	{
		var (page, _, _) = await OpenAsync(Change("Smooth", "", Route("one", "slider2") + "," + Route("two", "rx", Curve)));
		await using var closes = page;
		await page.ClickAsync("main [data-route=one]");
		await page.ChooseAsync("#curve-select", "Smoothing");
		await page.UntilAsync(() => Stored(page) is SmoothingDto);
		Assert.True(page.Has("#smoothing"));
		Assert.Single(page.All("#curve-select option"), static option => option.Text == "Smoothing");
		Assert.Equal("50", page.One("#smooth-over").Value);
		Assert.Equal("90% of a jump arrives after 116 ms.", page.Text("#smooth-jump"));

		await page.EnterAsync("#smooth-over", "80");
		await page.EnterAsync("#smooth-follow", "40");
		await page.UntilAsync(() => Stored(page) is SmoothingDto { OverMs: 80, FollowFastMoves: 0.4, IgnoreSpikesMs: null, FallingMs: null });
		await page.EnterAsync("#smooth-over", "50");
		await page.UntilAsync(() => Stored(page) is SmoothingDto { OverMs: null });

		await page.ClickAsync("main [data-route=two]");
		await page.ChooseAsync("#curve-select", "Smoothing");
		await page.UntilAsync(() => ((AxisRouteDto)page.Host.Stored("smooth").Routes!.Value.Single(static route => route.Id == "two")).Modifier is ModifierChainDto { Steps: [CurveDto { Max: 0.5 }, SmoothingDto] });
		// The new step is the one that is shown.
		Assert.True(page.Has("#smoothing-step1"));
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task TheAdvancedSettings_GoBackToTheUsualValue_AndSayHowManyAreSet()
	{
		var (page, _, _) = await OpenAsync(Change("Smooth", "", Route("one", "slider2", """{ "kind": "smoothing" }""")));
		await using var closes = page;
		await page.ClickAsync("main [data-route=one]");
		Assert.False(page.Has("#smooth-falling"));
		await page.ClickAsync("#smooth-advanced");
		Assert.Equal("50", page.One("#smooth-falling").Value);
		Assert.False(page.Has("#smooth-falling-usual"));
		await page.EnterAsync("#smooth-falling", "300");
		await page.EnterAsync("#smooth-travel", "1000");
		await page.UntilAsync(() => Stored(page) is SmoothingDto { FallingMs: 300, FullTravelMs: 1000 });
		await page.ClickAsync("#smooth-advanced");
		Assert.Contains("2 changed", page.Text("#smooth-advanced"), StringComparison.Ordinal);
		await page.ClickAsync("#smooth-advanced");
		await page.ClickAsync("#smooth-falling-usual");
		await page.ClickAsync("#smooth-travel-usual");
		await page.UntilAsync(() => Stored(page) is SmoothingDto { FallingMs: null, FullTravelMs: null });
	}

	[Fact]
	public async Task TheSlider_IsOneStepForUndo()
	{
		var (page, _, _) = await OpenAsync(Change("Smooth", "", Route("one", "slider2", """{ "kind": "smoothing" }""")));
		await using var closes = page;
		await page.ClickAsync("main [data-route=one]");
		await page.FillAsync("#smooth-spikes-slide", "12");
		await page.FillAsync("#smooth-spikes-slide", "24");
		await page.UntilAsync(() => Stored(page) is SmoothingDto { IgnoreSpikesMs: 24 });
		Assert.Matches("Everything else comes 2[0-9] ms later", page.One("#smooth-spikes")["title"]);
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => Stored(page) is SmoothingDto { IgnoreSpikesMs: null });
	}

	[Fact]
	public async Task TheGraph_TriesItOnMadeUpInputs_AndOnWhatCameIn()
	{
		var (page, run, _) = await OpenAsync(Change("Smooth", "", Route("one", "slider2", """{ "kind": "smoothing" }""")), isRunning: true);
		await using var closes = page;
		await page.ClickAsync("main [data-route=one]");
		Assert.Equal("true", page.One("#smooth-jump-try")["aria-pressed"]);
		var jump = page.One("#smooth-out")["d"];
		await page.ClickAsync("#smooth-spikes-try");
		Assert.NotEqual(jump, page.One("#smooth-out")["d"]);

		await page.ClickAsync("#smooth-last-try");
		await page.UntilAsync(() => run.Asked.Count > 0);
		run.Set("one", LiveRun.Axis(-1.0));
		await page.PassAsync(1000);
		run.Set("one", LiveRun.Axis(1.0));
		await page.PassAsync(500);
		var (comes, goes) = (page.One("#smooth-in")["d"]!, page.One("#smooth-out")["d"]!);
		// From the low line to the high one, and the output not at once.
		Assert.Contains(" 112L", comes, StringComparison.Ordinal);
		Assert.EndsWith(" 12", comes, StringComparison.Ordinal);
		Assert.True(goes.Length > comes.Length * 4);

		// It stays while a dial is changed, and goes on after that.
		await page.EnterAsync("#smooth-over", "200");
		var held = page.One("#smooth-in")["d"];
		await page.PassAsync(1000);
		Assert.Equal(held, page.One("#smooth-in")["d"]);
		await page.PassAsync(6000);
		Assert.NotEqual(held, page.One("#smooth-in")["d"]);
	}

	[Fact]
	public async Task WhileItRuns_AllNumbersAreSent_AlsoForAStep()
	{
		var (page, run, sent) = await OpenAsync(Change("Smooth", """ "outputs": { "vjoy": { "name": "vJoy", "deviceId": 1, "smoothed": { "slider2": {} } } } """, Route("one", "slider2", $$"""{ "kind": "chain", "steps": [ {{Curve}}, { "kind": "smoothing" } ] }""")), isRunning: true);
		await using var closes = page;
		await page.ClickAsync("main [data-route=one]");
		await page.ClickAsync("#stage-step-1-name");
		await page.UntilAsync(() => page.Has("#tune"));
		await page.ClickAsync("#tune");
		await page.EnterAsync("#smooth-over-step1", "80");
		await page.UntilAsync(() => sent.Count > 0);
		Assert.StartsWith("route:one/step1 ", sent[^1], StringComparison.Ordinal);
		Assert.Contains("\"overMs\":80", sent[^1], StringComparison.Ordinal);
		Assert.Contains("\"fallingMs\":80", sent[^1], StringComparison.Ordinal);
		Assert.Single(page.All("#tune"));

		// The route says that its output is smoothed, and leads there.
		Assert.Contains("Smoothed at the output", page.Text("aside"), StringComparison.Ordinal);
		run.Set("one", LiveRun.Smoothed(0.5, 0.25));
		await page.UntilAsync(() => page.Text("#stages").Contains("0.25", StringComparison.Ordinal));
	}

	[Fact]
	public async Task AnOutput_IsSmoothed_AndItsBarShowsWhatTheRouteWants()
	{
		var (page, run, _) = await OpenAsync(Change("Smooth", "", Route("one", "slider2")), isRunning: true);
		await using var closes = page;
		await SelectOutputAsync(page, "Slider 2");
		await page.ClickAsync("#smooth-output");
		await page.UntilAsync(() => Output(page, Axis.Slider2) is not null);
		await page.EnterAsync("#smooth-over-output", "120");
		await page.UntilAsync(() => Output(page, Axis.Slider2) is { OverMs: 120 });

		run.Set("one", LiveRun.Smoothed(1.0, 0.0));
		await page.UntilAsync(() => page.Has("main .row.ctl[data-control='Slider 2'] .live-wanted"));
		run.Set("one", LiveRun.Axis(1.0));
		await page.UntilAsync(() => !page.Has("main .row.ctl[data-control='Slider 2'] .live-wanted"));

		await page.ClickAsync("#smooth-remove");
		await page.UntilAsync(() => Output(page, Axis.Slider2) is null);
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => Output(page, Axis.Slider2) is { OverMs: 120 });
	}

	[Fact]
	public async Task TheTwoOutputsOfAFineAxis_ChangeTogether_AndCanBeMadeAlike()
	{
		const string Fine = """{ "kind": "fineAxis", "id": "fine", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "x" }, "coarse": { "output": "vjoy", "axis": "rx" }, "fine": { "output": "vjoy", "axis": "slider2" }, "fineScale": 0.3, "switchAxes": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "y", "mode": "unsigned" } }] }""";
		var (page, _, _) = await OpenAsync(Change("Smooth", """ "outputs": { "vjoy": { "name": "vJoy", "deviceId": 1, "smoothed": { "rx": { "overMs": 90 } } } } """, Fine));
		await using var closes = page;
		await SelectOutputAsync(page, "Rx");
		Assert.True(page.Has("#smooth-differ"));
		await page.ClickAsync("#smooth-same");
		await page.UntilAsync(() => Output(page, Axis.Slider2) is { OverMs: 90 });
		Assert.Contains("A change here changes both.", page.Text("#smooth-both"), StringComparison.Ordinal);
		await page.EnterAsync("#smooth-over-output", "70");
		await page.UntilAsync(() => Output(page, Axis.Rx) is { OverMs: 70 } && Output(page, Axis.Slider2) is { OverMs: 70 });
	}
}
