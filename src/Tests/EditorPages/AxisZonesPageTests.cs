using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The bar with all zones of an axis: in a route, and in a state.</summary>
public sealed class AxisZonesPageTests
{
	// The bar is as wide as its drawing, so 364 pixels are the whole axis.
	private const double Bar = 364.0;

	internal static ProfileDocument Route { get; } = Change("Route", more:
		"""
		{ "kind": "zones", "id": "zones", "layer": "gimbals", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" }, "zones": [
		  { "id": "z1", "min": 0, "max": 0.2 }, { "id": "z2", "min": 0.3, "max": 0.5 }, { "id": "z3", "min": 0.5, "max": 0.9 }] }
		""");

	private static string Zone(string id, string edges, string more = "") =>
		$$"""
		"{{id}}": { "type": "axisZone", {{more}}"settings": { "axis": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" }, {{edges}} } }
		""";

	// The second one is used, and the last one is on another axis.
	private static readonly ProfileDocument _States = Change("States",
		$$"""
		"computed": {
		  {{Zone("zone1", "\"min\": 0, \"max\": 0.1")}},
		  {{Zone("zone2", "\"min\": 0.4, \"max\": 0.6", "\"name\": \"Half\", ")}},
		  {{Zone("zone3", "\"min\": 0.6, \"max\": 0.7")}},
		  "zone4": { "type": "axisZone", "settings": { "axis": { "kind": "axis", "device": "left", "axis": "x" }, "min": 0.5, "max": 1 } } }
		""",
		"""{ "kind": "button", "id": "half", "layer": "main", "source": { "kind": "computed", "source": "zone2" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 8 } }""");

	private static async Task<EditorPage> OpenRouteAsync(string mode = "gimbals")
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Route).With(Connected));
		await page.ClickAsync($"[data-mode={mode}]");
		await page.ClickAsync("main [data-route=zones]");
		return page;
	}

	private static async Task<EditorPage> OpenStateAsync(string state)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(_States).With(Connected));
		await page.ClickAsync("#tab-states");
		await page.ClickAsync($"main .row.ctl[data-control={state.ToUpperInvariant()}]");
		return page;
	}

	private static string Edges(EditorPage page) => string.Join(", ", Enumerable.Range(0, page.All(".zone").Count).Select(index => $"{page.One($"#zone-{index}-from").Value} to {page.One($"#zone-{index}-to").Value}"));

	private static string Edges(ProfileDocument profile) => string.Join(", ", profile.Computed!.Where(static entry => entry.Value.Type == "axisZone").Select(static entry => $"{entry.Value.Settings["min"]} to {entry.Value.Settings["max"]}"));

	private static async Task DragAsync(EditorPage page, string strip, string part, params double[] shares)
	{
		await page.PlaceAsync(strip, 0.0, 74.0, 388.0);
		await page.PointerAsync(part, "down", 0.0, x: 100.0);
		foreach (var share in shares)
		{
			await page.PointerAsync(strip, "move", 0.0, x: 100.0 + share * Bar);
		}

		await page.PointerAsync(strip, "up", 0.0, x: 100.0 + shares.LastOrDefault() * Bar);
		// As the browser does.
		await page.FocusAsync(strip);
	}

	private static string Selected(EditorPage page) => string.Concat(page.All(".pick-zone").Index().Where(static zone => zone.Item["class"]!.Split(' ').Contains("sel")).Select(static zone => zone.Index + 1));

	[Fact]
	public async Task InARoute_TheMiddleMovesAZone_AndAnEndOnlyThatEnd()
	{
		await using var page = await OpenRouteAsync();

		await DragAsync(page, "#zone-strip", "[data-zone=z2].zone-body", 0.05, -0.04);
		Assert.Equal(("0 to 0.2, 0.26 to 0.46, 0.5 to 0.9", "2"), (Edges(page), Selected(page)));
		await page.ClickAsync("#undo");
		Assert.Equal("0 to 0.2, 0.3 to 0.5, 0.5 to 0.9", Edges(page));

		// Where two touch, only the one that was taken.
		await DragAsync(page, "#zone-strip", "[data-edge='z2/to']", 0.1);
		Assert.Equal("0 to 0.2, 0.3 to 0.6, 0.5 to 0.9", Edges(page));
		await DragAsync(page, "#zone-strip", "[data-edge='z2/to']", -0.9);
		Assert.Equal("0 to 0.2, 0.3 to 0.3, 0.5 to 0.9", Edges(page));
	}

	[Fact]
	public async Task InARoute_SomeOrAllAreMadeEqual()
	{
		await using var page = await OpenRouteAsync();
		Assert.Equal("Make all equal", page.Text("#zones-equal"));

		await DragAsync(page, "#zone-strip", "[data-zone=z1].zone-body");
		Assert.Equal(("1", "Make all equal"), (Selected(page), page.Text("#zones-equal")));
		await page.PressAsync("Shift+ArrowRight");
		Assert.Equal(("12", "Make these 2 equal"), (Selected(page), page.Text("#zones-equal")));
		await page.ClickAsync("#zones-equal");
		Assert.Equal("0 to 0.25, 0.25 to 0.5, 0.5 to 0.9", Edges(page));
		Assert.True(page.One("#zones-equal").IsDisabled);

		// Both go along, and stop where the third one begins only if that is near.
		await DragAsync(page, "#zone-strip", "[data-zone=z2].zone-body", 0.2);
		Assert.Equal("0.2 to 0.45, 0.45 to 0.7, 0.5 to 0.9", Edges(page));

		await page.PressAsync("Escape");
		Assert.Equal(("", "Make all equal"), (Selected(page), page.Text("#zones-equal")));
		await page.ClickAsync("#zones-equal");
		Assert.Equal("0 to 0.333, 0.333 to 0.667, 0.667 to 1", Edges(page));
		await page.ClickAsync("#undo");
		Assert.Equal("0.2 to 0.45, 0.45 to 0.7, 0.5 to 0.9", Edges(page));

		await page.FocusAsync("#zone-strip");
		await page.PressAsync("Ctrl+a");
		Assert.Equal("123", Selected(page));
	}

	[Fact]
	public async Task InARoute_OneWithAnOutputStays()
	{
		await using var page = await OpenRouteAsync();
		await page.ClickAsync("#zone-1-output");
		await page.FillAsync("#picker-text", "Fire 2");
		await page.PressAsync("Enter");

		await page.EnterAsync("#zones-count", "1");

		Assert.Equal(("0 to 0.2, 0.3 to 0.5", "2"), (Edges(page), page.One("#zones-count")["value"]));
		Assert.Equal("Zone 2 stays, because it has an output. To remove it, use the × in its line.", page.Text("#zones-stays"));
		await page.EnterAsync("#zones-count", "4");
		Assert.False(page.Has("#zones-stays"));
		Assert.Equal("0 to 0.2, 0.3 to 0.5, 0.5 to 0.75, 0.75 to 1", Edges(page));
	}

	/// <summary>The simulated input moves beside the zones, and an inherited route has only the bar.</summary>
	[Fact]
	public async Task BesideTheZones_TheInputMoves()
	{
		await using var page = await OpenRouteAsync();
		string Lit() => string.Concat(page.All("#zone-strip rect[fill-opacity]").Index().Where(static zone => zone.Item["stroke"] == "var(--live)").Select(static zone => zone.Index + 1));
		await page.PlaceAsync("#zone-strip", 0.0, 74.0, 388.0);
		await page.PointerAsync("#zone-strip", "down", 60.0, x: 12.0 + 0.7 * Bar);
		Assert.Equal("3", Lit());
		await page.PointerAsync("#zone-strip", "move", 60.0, x: 12.0 + 0.4 * Bar);
		await page.PointerAsync("#zone-strip", "up", 60.0, x: 12.0 + 0.4 * Bar);
		Assert.Equal(("2", "0 to 0.2, 0.3 to 0.5, 0.5 to 0.9"), (Lit(), Edges(page)));

		await page.ClickAsync("[data-mode=gimbals-fine]");
		await page.ClickAsync("main [data-route=zones]");
		Assert.Equal(3, page.All("#zone-strip rect[fill-opacity]").Count);
		Assert.False(page.Has(".zone-body") || page.Has(".zone-edge") || page.Has("#zones-count") || page.Has("#zones-equal"));
	}

	[Fact]
	public async Task AState_HasAllZonesOfItsAxisOnTheBar_AndAClickGoesToAnother()
	{
		await using var page = await OpenStateAsync("zone3");
		Assert.Equal(["1", "2", "3"], page.All(".zone-body").Select(static zone => zone["data-zone"]![^1..]));

		await DragAsync(page, "#state-strip", "[data-zone=zone2].zone-body");
		Assert.Equal(("Half", "ZONE2"), (page.One("#state-details")["data-about"], page.One("main .row.ctl.on")["data-control"]));

		// It goes along with the bar, and only its own axis counts.
		await page.PressAsync("Shift+ArrowRight");
		Assert.Equal("States, 2 zones", page.Text(".axis-title"));
		Assert.Equal(2, page.All("#state-chosen > div").Count);
		// The axis goes from -1 to 1 in the list of inputs, so its zones do everywhere. The profile keeps its own numbers.
		Assert.Contains("−0.2 to 0.2", page.Text("#state-chosen"), StringComparison.Ordinal);
		await page.ClickAsync("#state-zones-equal");
		await page.UntilAsync(() => Edges(page.Host.Stored("states")) == "0 to 0.1, 0.4 to 0.55, 0.55 to 0.7, 0.5 to 1");

		// The route of a single zone isn't part of this.
		Assert.False(page.Has("#band"));

		// The bar stays the same one while the drag goes from several zones to one of them.
		await DragAsync(page, "#state-strip", "[data-edge='zone2/from']", -0.1, -0.2, -0.3);
		await page.UntilAsync(() => Edges(page.Host.Stored("states")) == "0 to 0.1, 0.1 to 0.55, 0.55 to 0.7, 0.5 to 1");
		await page.ClickAsync("#undo");
		await page.FocusAsync("#state-strip");
		await page.PressAsync("Ctrl+a");

		await page.ClickAsync("#state-chosen [data-zone=zone3]");
		Assert.Equal("ZONE3", page.One("main .row.ctl.on")["data-control"]);
		Assert.True(page.Has("#state-name"));
		await page.ClickAsync("main .row.ctl[data-control=ZONE1]");
		Assert.Equal("-0.8", page.One(Setting("max")).Value);
	}

	private static string Setting(string name) => $"[id^=custom-computed-][id$=-settings-{name}]";

	[Fact]
	public async Task FromOneZoneToSix_AndBack()
	{
		await using var page = await OpenStateAsync("zone4");
		Assert.Equal("1", page.One("#state-zones-count")["value"]);
		await page.ClickAsync("main .row.ctl[data-control=ZONE3]");

		await page.EnterAsync("#state-zones-count", "5");
		await page.UntilAsync(() => page.Host.Stored("states").Computed!.Count == 6);
		// Nobody asked for them in the lists.
		Assert.DoesNotContain("−0.8 to −0.5", page.Text("#controls"), StringComparison.Ordinal);
		await page.FocusAsync("#state-strip");
		await page.PressAsync("Escape");
		// From the low end of the axis, whichever was made first.
		Assert.Equal(["1", "2", "3", "4", "5"], page.All("#state-chosen button").Select(static zone => zone.Text.Split(':')[0]));
		Assert.Contains("−0.8 to −0.5", page.Text("#state-chosen"), StringComparison.Ordinal);
		Assert.Contains("−0.5 to −0.2", page.Text("#state-chosen"), StringComparison.Ordinal);

		// The third one is selected and goes too. The second one has a route.
		await page.EnterAsync("#state-zones-count", "1");
		Assert.Equal("Zone 2 stays, because something in this profile uses it.", page.Text("#state-zones-stays"));
		Assert.Equal(("Half", "2"), (page.One("#state-details")["data-about"], page.One("#state-zones-count")["value"]));
		// Another axis has nothing to do with that.
		await page.ClickAsync("main .row.ctl[data-control=ZONE4]");
		Assert.False(page.Has("#state-zones-stays"));
		await page.ClickAsync("#undo");
		await page.ClickAsync("main .row.ctl[data-control=ZONE1]");
		Assert.Equal("5", page.One("#state-zones-count")["value"]);
	}

	/// <summary>The zones of a brake can be from 0 to 1, and somebody has chosen another range for it since, or none.</summary>
	[Fact]
	public async Task AnAxis_HasAllItsZones_WhateverRangeTheyAreIn()
	{
		var other = Change("States",
			$$"""
			"computed": {
			  {{Zone("zone1", "\"min\": 0, \"max\": 0.25")}},
			  {{Zone("zone2", "\"min\": 0.5, \"max\": 1, \"margin\": 0.03", "\"name\": \"Half\", \"isListed\": false, ")}},
			  {{Zone("zone3", "\"min\": 0.2, \"max\": 0.4", "\"name\": \"Touched\", ").Replace("\"mode\"", "\"deadzone\": 0.1, \"mode\"", StringComparison.Ordinal)}} }
			""");
		await using var page = await EditorPage.OpenAsync(new EditorHost(other).With(Connected));
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");
		await page.ClickAsync("main .row.ctl[data-control='Slider 1']");
		Assert.False(page.Has("#state-of-this"));
		Assert.Equal(["zone1", "zone2"], page.All(".zone-body").Select(static zone => zone["data-zone"]!));
		Assert.Contains("1: Brake lever −1 to −0.5", page.Text("#state-chosen"), StringComparison.Ordinal);
		Assert.Contains("2: Half", page.Text("#state-chosen"), StringComparison.Ordinal);
		Assert.Contains("0 to 1", page.Text("#state-chosen"), StringComparison.Ordinal);
		Assert.Contains("because it uses another deadzone", page.Text("#zones-beside"), StringComparison.Ordinal);
		Assert.Contains("0.2 to 0.4", page.Text("#zones-beside button"), StringComparison.Ordinal);

		await page.ClickAsync("#state-chosen [data-zone=zone2]");
		Assert.Equal(("0", "1", "0.06"), (page.One(Setting("min")).Value, page.One(Setting("max")).Value, page.One(Setting("margin")).Value));
		await page.EnterAsync(Setting("min"), "0.5");
		await page.UntilAsync(() => Edges(page.Host.Stored("states")) == "0 to 0.25, 0.75 to 1, 0.2 to 0.4");
		Assert.Equal("0.03", page.Host.Stored("states").Computed!["zone2"].Settings["margin"]!.ToString());

		await page.ClickAsync("#zones-beside [data-zone=zone3]");
		Assert.Equal(("0.2", "0.4"), (page.One(Setting("min")).Value, page.One(Setting("max")).Value));
		Assert.Equal("Touched", page.One("#state-name").Value);
		await page.EnterAsync(Setting("max"), "0.3");
		await page.UntilAsync(() => Edges(page.Host.Stored("states")) == "0 to 0.25, 0.75 to 1, 0.2 to 0.3");
	}

	[Fact]
	public async Task AnEdgeOfAState_IsOneStepForUndo()
	{
		await using var page = await OpenStateAsync("zone2");
		await DragAsync(page, "#state-strip", "[data-edge='zone2/from']", -0.05, -0.1, -0.2);
		Assert.Equal(("-0.6", "0.2"), (page.One(Setting("min")).Value, page.One(Setting("max")).Value));
		await page.ClickAsync("#undo");
		Assert.Equal("-0.2", page.One(Setting("min")).Value);
	}
}
