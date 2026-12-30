using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What computed inputs and states are right now.</summary>
public sealed class LiveComputedPageTests
{
	private const string Kinds =
		"""
		{ "type": "globals.pull", "category": "source", "output": "axis", "centered": false, "label": "Half pull", "properties": [{ "name": "stick", "value": "axisSource", "required": true }] },
		{ "type": "globals.keys", "category": "source", "output": "axis", "centered": true, "properties": [{ "name": "stick", "value": "axisSource", "required": true }] },
		{ "type": "globals.both", "category": "source", "output": "button", "properties": [{ "name": "first", "value": "buttonSource", "required": true }] }
		""";

	private static readonly ProfileDocument _Profile = Change("Computed", """
		"layers": [{ "id": "main" }], "layerControls": [],
		"computed": {
		  "both": { "name": "Both", "type": "globals.both", "settings": { "first": { "kind": "button", "device": "left", "button": 5 } } },
		  "keys": { "name": "Keys", "type": "globals.keys", "settings": { "stick": { "kind": "axis", "device": "left", "axis": "x" } } },
		  "pull": { "name": "Pull", "type": "globals.pull", "settings": { "stick": { "kind": "axis", "device": "left", "axis": "y" } } },
		  "zone": { "name": "Pulled", "type": "axisZone", "settings": { "axis": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" }, "min": 0.5, "max": 1 } }
		},
		"routes": [
		  { "kind": "axis", "id": "a", "layer": "main", "source": { "kind": "computed", "source": "pull" }, "target": { "output": "vjoy", "axis": "y" } },
		  { "kind": "axis", "id": "b", "layer": "main", "source": { "kind": "computed", "source": "keys" }, "target": { "output": "vjoy", "axis": "x" } },
		  { "kind": "button", "id": "c", "layer": "main", "source": { "kind": "computed", "source": "both" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 7 } },
		  { "kind": "button", "id": "d", "layer": "main", "source": { "kind": "computed", "source": "zone" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 8 } }
		]
		""");

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(string tab)
	{
		var host = new EditorHost(Kinds, _Profile).With(Connected);
		var run = new LiveRun(host) { ComputedAxes = ["keys", "pull"] };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync($"#tab-{tab}");
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		return (page, run);
	}

	private static PageElement Row(EditorPage page, string control) => page.One($"main [data-control='{control}']");
	private static string? Bar(EditorPage page, string control) => Row(page, control).Find(".live-bar i")?["style"];

	[Fact]
	public async Task TheirRows_HaveABarOrADot_AndNothingWithoutAValue()
	{
		var (page, run) = await OpenAsync("inputs");
		await using var closes = page;
		await page.ClickAsync("[data-device=Computed]");

		run.MoveComputed("pull", 0.5);
		run.MoveComputed("keys", 0.5);
		run.SetComputed("both", true);
		await page.UntilAsync(() => Row(page, "BOTH").Find(".live-dot.lit") is not null && Bar(page, "PULL") is not null && Bar(page, "KEYS") is not null);
		// One goes from its end, the other from the center.
		Assert.NotEqual(Bar(page, "PULL"), Bar(page, "KEYS"));
		var before = Bar(page, "PULL");
		run.MoveComputed("pull", 0.75);
		await page.UntilAsync(() => Bar(page, "PULL") != before);

		// Neither the input nor the route that reads it has a value then.
		run.MoveComputed("pull", null);
		run.Set("a", new() { Active = true });
		await page.UntilAsync(() => Bar(page, "PULL") is null);
	}

	[Fact]
	public async Task TheDetails_SayTheNumber_OrWhyThereIsNone()
	{
		var (page, run) = await OpenAsync("inputs");
		await using var closes = page;
		await page.ClickAsync("[data-device=Computed]");
		await page.ClickAsync(Row(page, "PULL"));

		run.MoveComputed("pull", 0.5);
		await page.UntilAsync(() => page.Has("#computed-now") && page.Text("#computed-now").Contains("0.5", StringComparison.Ordinal));
		run.MoveComputed("pull", null);
		await page.UntilAsync(() => page.One("#computed-now").Parts == "Now | Not available, because an input it reads isn’t.");
	}

	[Fact]
	public async Task AState_SaysWhetherItIsTrue_AndAfterAnEditOnlyTheAxisDoes()
	{
		var (page, run) = await OpenAsync("states");
		await using var closes = page;
		await page.ClickAsync("main .row.ctl");

		run.Move("left", Axis.Slider1, 0.5);
		run.SetComputed("zone", true);
		await page.UntilAsync(() => page.Has("#state-at") && page.Has("#state-now") && page.Text("#state-now") == "Now true");
		var at = page.One("#state-at")["d"];
		run.Move("left", Axis.Slider1, -0.8);
		run.SetComputed("zone", false);
		await page.UntilAsync(() => page.Text("#state-now") == "Now false" && page.One("#state-at")["d"] != at);

		// The app still has the state from before: it goes on from 0.05 now, and the axis is at 0.1.
		await page.EnterAsync("[id^=custom-computed-][id$=-settings-min]", "0.05");
		await page.UntilAsync(() => page.Text("#state-now") == "Now true");
	}
}