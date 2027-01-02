using System.Collections.Immutable;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Zones on a number that an extension measures, and zones that nobody wanted to have in the lists.</summary>
public sealed class ValueZonesPageTests
{
	private const string Kinds =
		"""
		{ "type": "demo.value", "category": "source", "output": "value", "package": "Demo.Game", "label": "Demo Game value", "properties": [{ "name": "field", "value": "text", "required": true }],
		  "entries": [
		    { "name": "CrimeStat", "group": "You", "values": { "field": "crime" }, "number": { "whole": true, "from": 0, "to": 5 } },
		    { "name": "Height over ground", "group": "Flight", "values": { "field": "height" }, "number": { "unit": "m", "from": 0, "to": 200 } }] },
		{ "type": "demo.lamp", "category": "valueOutput", "package": "Demo.Game", "label": "Lamp", "shown": { "name": "value", "value": "integer", "required": true, "min": 0, "max": 100, "followsAxis": true }, "properties": [] }
		""";

	private const string Values = """ "crime": { "type": "demo.value", "package": "Demo.Game", "name": "Crime", "settings": { "field": "crime" } }, "height": { "type": "demo.value", "package": "Demo.Game", "name": "Height", "settings": { "field": "height" } } """;

	private static string Zone(string id, string value, string edges, string more = "") =>
		$$""" "{{id}}": { "type": "valueZone", {{more}}"settings": { "value": { "kind": "computed", "source": "{{value}}" }, {{edges}} } } """;

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(string computed = Values, string route = "")
	{
		var host = new EditorHost(Kinds, Change("Numbers", $$""" "computed": { {{computed}} }, "packages": [{ "id": "Demo.Game", "version": "1.0.0" }] """, route)).With(Connected);
		var run = new LiveRun(host) { IsWatch = true, ComputedValues = ["crime", "height"] };
		return (await EditorPage.OpenAsync(host), run);
	}

	private static async Task ShowAsync(EditorPage page, string value)
	{
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Computed]");
		await page.ClickAsync($"main .row.ctl[data-control={value.ToUpperInvariant()}]");
	}

	private static string Zones(EditorPage page) => string.Join(", ", (page.Host.Edited("numbers").Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty)
		.Where(static entry => entry.Value.Type == "valueZone").Select(static entry => $"{entry.Value.Settings["min"]} to {entry.Value.Settings["max"]}{(entry.Value.IsListed == false ? "" : " listed")}").Order(StringComparer.Ordinal));

	private static string[] States(EditorPage page) => [..page.All("main .row.ctl").Select(static row => row["data-control"] ?? "")];

	/// <summary>A number has a cell of its own, and no zone shares it with another one.</summary>
	[Fact]
	public async Task WholeNumbers_AreShared_OneByOne()
	{
		var (page, run) = await OpenAsync();
		await using var closes = page;
		await ShowAsync(page, "crime");
		await page.ClickAsync("#state-of-this");
		await page.EnterAsync("#state-zones-count", "3");
		await page.ClickAsync("#state-zones-equal");
		await page.UntilAsync(() => Zones(page) == "0 to 1, 2 to 3, 4 to 5");
		Assert.Equal("6", page.One("#state-zones-count")["max"]);
		await page.EnterAsync("#state-zones-count", "4");
		await page.FocusAsync("#state-strip");
		await page.PressAsync("Escape");
		// If the last of them was divided, they are equal already.
		if (page.One("#state-zones-equal")["disabled"] is null)
		{
			await page.ClickAsync("#state-zones-equal");
		}

		// The first ones get one more.
		await page.UntilAsync(() => Zones(page) == "0 to 1, 2 to 3, 4 to 4, 5 to 5");

		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		run.MoveComputed("crime", 4);
		await page.UntilAsync(() => page.All("#state-chosen .zone-dot.on").Count == 1);
		Assert.Contains("Crime 4", page.One("#state-chosen").All("div").Single(static row => row.All(".zone-dot.on").Any()).Text, StringComparison.Ordinal);
		await page.ClickAsync("#tab-states");
		Assert.Empty(States(page));
	}

	[Fact]
	public async Task AnEdge_IsInTheUnit_AndCanGoBeyondWhatIsUsual()
	{
		var (page, _) = await OpenAsync($"{Values}, {Zone("low", "height", "\"min\": 0, \"max\": 50", "\"name\": \"Low\", ")}");
		await using var closes = page;
		await page.ClickAsync("#tab-states");
		await page.ClickAsync("main .row.ctl[data-control=LOW]");
		Assert.Contains("From, m", page.Text(".state-edges"), StringComparison.Ordinal);
		Assert.Contains("True while Height is inside the zone.", page.Text("#state-details"), StringComparison.Ordinal);
		Assert.Contains("200 m", page.Text("#state-strip"), StringComparison.Ordinal);
		await page.EnterAsync("[id$=-settings-max]", "400");
		await page.UntilAsync(() => Zones(page) == "0 to 400 listed");
		Assert.Contains("400 m", page.Text("#state-strip"), StringComparison.Ordinal);
		Assert.False(page.Has("#to-fix"));
	}

	/// <summary>A check that stands for several, with a dash while they differ.</summary>
	[Fact]
	public async Task SeveralZones_AreListedTogether_AndGoOnWithoutIt()
	{
		var (page, _) = await OpenAsync($"{Values}, {Zone("a", "crime", "\"min\": 0, \"max\": 0")}, {Zone("b", "crime", "\"min\": 1, \"max\": 2", "\"isListed\": false, ")}, {Zone("c", "crime", "\"min\": 3, \"max\": 5", "\"isListed\": false, ")}",
			"""{ "kind": "button", "id": "wanted", "layer": "main", "source": { "kind": "computed", "source": "b" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 8 } }""");
		await using var closes = page;
		await page.ClickAsync("#tab-states");
		Assert.Equal(["A"], States(page));
		await ShowAsync(page, "crime");
		// What uses the zone is said at the value, or nobody would know of it.
		Assert.Equal("1 to 2", page.Text("#computed-details .use-detail"));
		await page.FocusAsync("#state-strip");
		await page.PressAsync("Ctrl+a");
		Assert.Equal("mixed", page.One("#state-listed")["aria-checked"]);
		await page.ClickAsync("#state-listed");
		await page.UntilAsync(() => Zones(page) == "0 to 0 listed, 1 to 2 listed, 3 to 5 listed");
		Assert.Null(page.One("#state-listed")["aria-checked"]);
		await page.ClickAsync("#state-listed");
		await page.UntilAsync(() => Zones(page) == "0 to 0, 1 to 2, 3 to 5");
		Assert.Single(page.Host.Edited("numbers").Routes!.Value.OfType<ButtonRouteDto>(), static route => route.Id == "wanted");
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task AValueZone_IsAskedForInStates_AndIsListed()
	{
		var (page, _) = await OpenAsync("");
		await using var closes = page;
		await page.ClickAsync("#tab-states");
		await page.ClickAsync("#state-add");
		await page.FillAsync("#picker-text", "value zone");
		await page.PressAsync("Enter");
		Assert.Equal("Value for the zone", page.One("#picker")["aria-label"]);
		await page.FillAsync("#picker-text", "crimes");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Zones(page).EndsWith("listed", StringComparison.Ordinal));
		Assert.Contains("CrimeStat", Assert.Single(page.All("main .row.ctl")).Text, StringComparison.Ordinal);
		Assert.True(page.Has("#state-details"));
	}

	/// <summary>A light that gets brighter near the ground. The game's value is read by the rule itself.</summary>
	[Fact]
	public async Task ARule_FollowsAValue_InItsUnit()
	{
		var host = new EditorHost(Kinds, Change("Numbers", $$""" "computed": { {{Values}} }, "packages": [{ "id": "Demo.Game", "version": "1.0.0" }], "valueOutputs": [{ "id": "lamp", "type": "demo.lamp", "package": "Demo.Game", "values": {} }] """)).With(Connected);
		var run = new LiveRun(host) { IsWatch = true, ComputedValues = ["crime", "height"] };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);
		Assert.Equal("Follow an axis or value", page.Text("#rule-follow"));
		await page.ClickAsync("#rule-follow");
		Assert.Equal("What should it follow?", page.One("#picker")["aria-label"]);
		await page.FillAsync("#picker-text", "height");
		await page.PressAsync("Enter");
		Assert.Equal(("0", "200", "m"), (page.One("#rule-0-along-from").Value, page.One("#rule-0-along-to").Value, page.Text("#rule-0-along-unit")));
		Assert.True(page.Has("#rule-0-along-swap"));
		await page.EnterAsync("#rule-0-along-to", "100");
		await page.EnterAsync("#" + page.All("#rule-0-along .along-end input")[0].Id, "80");
		await page.UntilAsync(() => Rule() is [{ From: 0.0, To: 100.0 }]);
		await page.UntilAsync(() => Rule()[0].Value.ToString() == "80");
		Assert.Contains("0 to 100 m", page.One("#rule-0-ends")["title"], StringComparison.Ordinal);

		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		run.MoveComputed("height", 50);
		await page.UntilAsync(() => page.Text("#rule-0-now").Contains("40", StringComparison.Ordinal));
		run.MoveComputed("height", 150);
		await page.UntilAsync(() => !page.Has("#rule-0-now"));
		Assert.False(page.Has("#to-fix"));

		// The other one counts whole numbers, so the zone covers the same part of those.
		await page.ClickAsync("#rule-0-when");
		await page.FillAsync("#picker-text", "crime");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Rule() is [{ From: 0.0, To: 2.0 }]);
		Assert.False(page.Has("#rule-0-along-unit"));

		ImmutableArray<OutputZoneDto> Rule() => page.Host.Edited("numbers").ValueOutputs!.Value[0].Rules.OrEmpty() is [{ Zones: { } zones }] ? zones : [];
	}

	/// <summary>It has no row, but whoever types its name gets to it.</summary>
	[Fact]
	public async Task AZoneThatIsNotListed_IsFound_InPickersAndInSearch()
	{
		var (page, _) = await OpenAsync($"{Values}, {Zone("wanted", "crime", "\"min\": 1, \"max\": 2", "\"name\": \"Wanted\", \"isListed\": false, ")}");
		await using var closes = page;
		await page.ClickAsync("#tab-routes");
		await page.PressAsync("Insert");
		Assert.DoesNotContain("Wanted", page.Text("#pick-list"), StringComparison.Ordinal);
		await page.FillAsync("#picker-text", "wanted");
		Assert.Equal("Wanted", page.One("#pick-list .pick-row.on .nm").Text);
		// It is a part of its value, and none of the states.
		Assert.Contains("Crime", page.Text("#pick-list .pick-row.on"), StringComparison.Ordinal);
		Assert.DoesNotContain("States", page.Text("#pick-list"), StringComparison.Ordinal);
		await page.PressAsync("Escape");
		await page.PressAsync("Escape");
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("wanted");
		await page.PressAsync("Enter");
		Assert.Equal("Crime", page.One("#computed-name").Value);
		Assert.Equal("Wanted", page.One("#state-name").Value);
	}
}
