using System.Globalization;
using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Changes that aren't applied yet: the live input goes through the edited route, and a note says what the game gets.</summary>
public sealed class PreviewPageTests
{
	private const string Preview = "Preview. The game gets the applied values until Apply.";
	private const string Applied = "The game gets the applied values until Apply.";

	private static readonly ProfileDocument _Profile = Change("Preview", """ "curves": { "shared": { "kind": "curve", "name": "Shared", "exponent": 2 } } """[1..^1] + """
		, "layers": [{ "id": "main" }, { "id": "gimbals", "name": "Gimbals" }], "layerControls": [{ "kind": "hold", "id": "hold-gimbals", "source": { "kind": "button", "device": "left", "button": 2 }, "layer": "gimbals" }],
		"routes": [
		  { "kind": "axis", "id": "own", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "x" }, "target": { "output": "vjoy", "axis": "x" }, "modifier": { "kind": "curve", "exponent": 2 } },
		  { "kind": "axis", "id": "one", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "y" }, "target": { "output": "vjoy", "axis": "y" }, "modifier": { "kind": "ref", "curve": "shared" } },
		  { "kind": "axis", "id": "two", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "z" }, "target": { "output": "vjoy", "axis": "z" }, "modifier": { "kind": "ref", "curve": "shared" } },
		  { "kind": "axis", "id": "plain", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "x" }, "target": { "output": "vjoy", "axis": "rx" } },
		  { "kind": "axis", "id": "blend", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "y" }, "target": { "output": "vjoy", "axis": "ry" }, "modifier": {
		    "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.2 }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } }] } },
		  { "kind": "axisToMouse", "id": "mouse", "layer": "main", "source": { "kind": "mouseAxis", "axis": "x" }, "direction": "x" },
		  { "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "pedals", "axis": "z" }, "zones": [{ "id": "z1", "min": 0.2, "max": 0.8, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }] }
		]
		""");

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(ProfileDocument profile, string route)
	{
		var host = new EditorHost(profile) { IsRunning = true };
		var run = new LiveRun(host);
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync($"main [data-route={route}]");
		await page.UntilAsync(() => run.Asked.Count > 0 && page.Has("#live-mode"));
		return (page, run);
	}

	private static string? Note(EditorPage page) => page.Has("#unapplied") ? page.Text("#unapplied") : null;
	private static double Output(EditorPage page) => double.TryParse(page.All("#stages .m").Last().Text.Replace('−', '-'), CultureInfo.InvariantCulture, out var value) ? value : double.NaN;

	/// <summary>The input goes there, and the page shows what the curve makes of it.</summary>
	/// <param name="applied">What the running profile sends for its output.</param>
	private static async Task MoveAsync(EditorPage page, LiveRun run, string route, double input, double applied, double shown)
	{
		run.Set(route, LiveRun.Axis(input, applied));
		await page.UntilAsync(() => page.Has("#live-note") && Math.Abs(Output(page) - shown) < 0.002, $"The output of {route} is {shown}");
	}

	[Fact]
	public async Task TheLiveInput_GoesThroughTheEditedCurve_UntilApplyOrUndo()
	{
		var (page, run) = await OpenAsync(_Profile, "own");
		await using var _ = page;
		await MoveAsync(page, run, "own", 0.5, 0.25, 0.25);
		Assert.Null(Note(page));
		var dot = page.One("#dot")["cy"];

		await page.EnterAsync("#p-exponent", "4");
		await MoveAsync(page, run, "own", 0.5, 0.25, 0.0625);
		Assert.Equal(Preview, Note(page));
		Assert.NotEqual(dot, page.One("#dot")["cy"]);
		await MoveAsync(page, run, "own", -0.5, -0.25, -0.0625);
		await page.ClickAsync("main [data-route=plain]");
		await MoveAsync(page, run, "plain", 0.5, 0.5, 0.5);
		Assert.Null(Note(page));

		await page.ClickAsync("#undo");
		await page.ClickAsync("main [data-route=own]");
		await MoveAsync(page, run, "own", 0.5, 0.25, 0.25);
		Assert.Null(Note(page));

		await page.EnterAsync("#p-exponent", "4");
		await page.ClickAsync("#apply");
		await page.UntilAsync(() => page.Text("#apply") == "Applied");
		await MoveAsync(page, run, "own", 0.5, 0.0625, 0.0625);
		Assert.Null(Note(page));
	}

	[Fact]
	public async Task ASharedCurve_IsPreviewedInAllThatHaveIt_AndSoAreTheSettingsOfTheInput()
	{
		var (page, run) = await OpenAsync(_Profile, "one");
		await using var _ = page;
		await page.EnterAsync("#p-exponent", "3");

		await page.ClickAsync("main [data-route=two]");
		await MoveAsync(page, run, "two", 0.5, 0.25, 0.125);
		Assert.Equal(Preview, Note(page));
		await page.ClickAsync("main [data-route=own]");
		await MoveAsync(page, run, "own", 0.5, 0.25, 0.25);
		Assert.Null(Note(page));

		await page.ClickAsync("main [data-route=plain]");
		await page.ClickAsync("#p-invert");
		await MoveAsync(page, run, "plain", 0.5, 0.5, -0.5);
		Assert.Equal(Preview, Note(page));
	}

	[Fact]
	public async Task WhereThePageCanNotWorkItOut_TheAppliedValuesStay_AndTheNoteIsShorter()
	{
		var (page, run) = await OpenAsync(_Profile, "mouse");
		await using var _ = page;
		run.Set("mouse", Mouse(0.5));
		await page.UntilAsync(() => page.Has("#live-note"));
		Assert.Null(Note(page));

		await page.EnterAsync("#p-exponent", "3");
		run.Set("mouse", Mouse(0.6));
		await page.UntilAsync(() => Note(page) == Applied);

		run.Set("zones", LiveRun.Axis(0.5));
		await page.ClickAsync("main [data-route=zones]");
		await page.EnterAsync("#zone-0-to", "0.9");
		await page.UntilAsync(() => Note(page) == Applied);

		// It has no position that could go through the curve.
		static RouteSample Mouse(double value) => LiveRun.Axis(value) with { Raw = null, RawMin = null, RawMax = null };
	}

	[Fact]
	public async Task WhereTheModeDoesNotUseTheRoute_OnlyThatIsSaid()
	{
		var (page, run) = await OpenAsync(_Profile, "own");
		await using var _ = page;
		await page.EnterAsync("#p-exponent", "3");
		run.Enter("gimbals");
		run.Set("own", LiveRun.Axis(0.5, isActive: false));

		await page.UntilAsync(() => page.Has("#live-off"));

		Assert.Equal(("Off in Gimbals", null, true, false), (page.Text("#live-off"), Note(page), page.Has("#live-note"), page.Has("#sim")));
	}

	[Fact]
	public async Task ABlendedCurve_IsPreviewedToo()
	{
		var (page, run) = await OpenAsync(_Profile, "blend");
		await using var _ = page;
		run.Set("blend", LiveRun.Axis(0.5, 0.3) with { Blend = 0.5 });
		await page.UntilAsync(() => page.Text("#blend-share") == "blend 50%");
		var mix = page.One("#mix-path")["d"];

		await page.EnterAsync("#p-exponent", "4");

		await page.UntilAsync(() => Note(page) == Preview && page.One("#mix-path")["d"] != mix);
	}

	[Fact]
	public async Task ARouteWithTwoOutputs_ShowsWhatEachGets()
	{
		var (page, run) = await OpenAsync(Change("Two",
			"""
			"layers": [{ "id": "main" }], "layerControls": [], "routes": [
			  { "kind": "fineAxis", "id": "fine", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "x" }, "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "rx" }, "fineScale": 0.5 },
			  { "kind": "absoluteRelative", "id": "relative", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "y" }, "increase": { "output": "vjoy", "axis": "y" }, "decrease": { "output": "vjoy", "axis": "ry" } },
			  { "kind": "mergedAxis", "id": "merged", "layer": "main", "first": { "source": { "kind": "axis", "device": "right", "axis": "z" } }, "second": { "source": { "kind": "axis", "device": "pedals", "axis": "z" } }, "target": { "output": "vjoy", "axis": "z" }, "mode": "max" }
			]
			"""), "fine");
		await using var _ = page;
		(string?, string)[] Parts() => [..page.All("#live-parts [data-part]").Select(static part => (part["data-part"], part.Text))];

		// These are in the row of the other values.
		run.Set("fine", LiveRun.Axis(0.5), 0.5, 0.0);
		await page.UntilAsync(() => page.Has("#stages .live") && page.All("#stages .m").TakeLast(2).Select(static value => value.Text).SequenceEqual(["0.500", "0.000"]));
		run.Set("fine", LiveRun.Axis(0.5), 0.0, 1.0);
		await page.UntilAsync(() => page.All("#stages .m").TakeLast(2).Select(static value => value.Text).SequenceEqual(["0.000", "1.000"]));

		await page.ClickAsync("main [data-route=relative]");
		run.Set("relative", LiveRun.Axis(0.5), 0.25, null);
		await page.UntilAsync(() => Parts() is [("increase", "0.250"), ("decrease", "–")]);

		// One output, which is below both inputs already.
		await page.ClickAsync("main [data-route=merged]");
		run.Set("merged", LiveRun.Axis(0.5), 0.5);
		await page.UntilAsync(() => page.Text("#merge-result") == "0.500");
		Assert.False(page.Has("#stages .live") || page.Has("#live-parts"));

		run.Set("relative", LiveRun.Axis(0.5), 0.25, 0.75);
		await page.ClickAsync("#tab-outputs");
		await page.UntilAsync(() => page.Has("[data-control=Ry] .live-bar i"));
	}
}