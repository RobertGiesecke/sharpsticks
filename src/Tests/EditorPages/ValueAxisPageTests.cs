using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>An axis that is made from a value: the button that makes it, and its form with the graph.</summary>
public sealed class ValueAxisPageTests
{
	private const string Kinds =
		"""
		{ "type": "demo.value", "category": "source", "output": "value", "package": "Demo.Game", "label": "Demo Game value", "properties": [{ "name": "field", "value": "text", "required": true }],
		  "entries": [
		    { "name": "CrimeStat", "group": "You", "values": { "field": "crime" }, "number": { "whole": true, "from": 0, "to": 5 } },
		    { "name": "Temperature", "group": "Flight", "values": { "field": "warm" }, "number": { "unit": "°C", "from": -2, "to": 12 } },
		    { "name": "Height", "group": "Flight", "values": { "field": "height" }, "number": { "unit": "m", "from": 0, "to": 200 } }] }
		""";

	private const string Values = """ "crime": { "type": "demo.value", "package": "Demo.Game", "name": "Crime", "settings": { "field": "crime" } }, "warm": { "type": "demo.value", "package": "Demo.Game", "name": "Warmth", "settings": { "field": "warm" } } """;

	private static string Axis(string type, string points, string value = "warm") =>
		$$""", "made": { "type": "{{type}}", "settings": { "value": { "kind": "computed", "source": "{{value}}" }, "points": [{{points}}] } } """;

	private const string Plain = """{ "number": 0, "at": 0 }, { "number": 10, "at": 1 }""";
	private const string Centered = """{ "number": -2, "at": -1 }, { "number": 2, "at": 0 }, { "number": 12, "at": 1 }""";

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(string more = "", string select = "MADE")
	{
		var host = new EditorHost(Kinds, Change("Numbers", $$""" "computed": { {{Values}}{{more}} }, "packages": [{ "id": "Demo.Game", "version": "1.0.0" }] """)).With(Connected);
		var run = new LiveRun(host) { IsWatch = true, ComputedValues = ["crime", "warm", "made"] };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Computed]");
		await page.ClickAsync(page.All("main .row.ctl").Single(row => row["data-control"] == select));
		return (page, run);
	}

	private static ComputedSourceDto Made(EditorPage page) => page.Host.Edited("numbers").Computed!.Values.Single(BuiltInSources.IsAxis);
	private static ValueAxisPoint[] Points(EditorPage page) => [..BuiltInSources.PointsIn(Made(page))!.Value];
	private static Task Until(EditorPage page, params ValueAxisPoint[] points) => page.UntilAsync(() => page.Host.Edited("numbers").Computed!.Values.Any(BuiltInSources.IsAxis) && Points(page).SequenceEqual(points));
	private static string Number(int index) => $"#custom-computed-made-settings-points-{index}-";

	[Fact]
	public async Task MakeAnAxis_FillsInTheUsualRange_AndOpensTheAxis()
	{
		var (page, _) = await OpenAsync(select: "CRIME");
		await using var closes = page;
		await page.ClickAsync("#axis-of-this");
		await Until(page, new(0, 0), new(5, 1));
		Assert.Equal(BuiltInSources.ValueAxis, Made(page).Type);
		Assert.True(page.Has("#value-axis"));
		Assert.Equal("Crime axis", page.One("#computed-name").Value);
		// Its own form says it all.
		Assert.False(page.Has("#computed-type"));
		// And the value says what it is used for.
		await page.ClickAsync(page.All("main .row.ctl").Single(static row => row["data-control"] == "CRIME"));
		Assert.Contains("Crime axis", page.Text("aside"), StringComparison.Ordinal);
		Assert.DoesNotContain("Not used in any mode.", page.Text("aside"), StringComparison.Ordinal);
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task AnAxis_IsSmoothed_AndTheGraphShowsItsPlace()
	{
		var (page, run) = await OpenAsync(Axis(BuiltInSources.ValueAxis, Plain));
		await using var closes = page;
		await page.ClickAsync("#smooth-axis");
		await page.EnterAsync("#smooth-over-axis", "400");
		await page.UntilAsync(() => BuiltInSources.SmoothingIn(Made(page)) is { OverMs: 400 });
		Assert.Equal([new(0, 0), new(10, 1)], Points(page));
		run.MoveComputed("warm", 0);
		await page.PassAsync(500);
		run.MoveComputed("warm", 10);
		await page.PassAsync(6000);
		run.MoveComputed("warm", 5);
		await page.PassAsync(100);
		Assert.EndsWith(" 62", page.One("#smooth-in-axis")["d"], StringComparison.Ordinal);

		await page.ClickAsync("#smooth-remove");
		await page.UntilAsync(() => BuiltInSources.SmoothingIn(Made(page)) is null);
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task OnThePageOfTheExtension_AValueBecomesAnAxis_ThatIsShownThen()
	{
		var (page, _) = await OpenAsync(select: "CRIME");
		await using var closes = page;
		await page.ClickAsync(page.All("[data-device]").Single(static device => device.Text.StartsWith("Demo", StringComparison.Ordinal)));
		await page.ClickAsync(page.All("main .row.ctl").First(static row => row.Text.Contains("Height", StringComparison.Ordinal)));
		await page.ClickAsync("#reported-axis");
		await page.UntilAsync(() => page.Has("#value-axis") && page.Host.Edited("numbers").Computed!.Values.Any(BuiltInSources.IsAxis));
		Assert.Contains("Height", page.One("#computed-name").Value, StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheKind_KeepsTheNumbers_AndThereAndBackChangesNothing()
	{
		var (page, _) = await OpenAsync(Axis(BuiltInSources.ValueAxis, Plain));
		await using var closes = page;
		await page.ClickAsync("#value-axis-centered");
		await Until(page, new(0, -1), new(5, 0), new(10, 1));
		Assert.Equal(BuiltInSources.CenteredValueAxis, Made(page).Type);
		Assert.Contains("the center", page.Text("#value-axis-points"), StringComparison.Ordinal);
		await page.ClickAsync("#value-axis-plain");
		await Until(page, new(0, 0), new(10, 1));
	}

	[Fact]
	public async Task SwapEnds_TurnsItRound()
	{
		var (page, _) = await OpenAsync(Axis(BuiltInSources.CenteredValueAxis, Centered));
		await using var closes = page;
		await page.ClickAsync("#value-axis-swap");
		await Until(page, new(12, -1), new(8, 0), new(-2, 1));
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task APoint_IsAdded_Typed_AndRemoved()
	{
		var (page, _) = await OpenAsync(Axis(BuiltInSources.ValueAxis, Plain));
		await using var closes = page;
		// The ends can't be removed.
		Assert.Empty(page.All("#value-axis-points button"));
		await page.ClickAsync("#value-axis-add");
		await Until(page, new(0, 0), new(5, 0.5), new(10, 1));
		await page.EnterAsync($"{Number(1)}", "3");
		await page.EnterAsync($"{Number(1)}-at", "0.8");
		await Until(page, new(0, 0), new(3, 0.8), new(10, 1));
		await page.ClickAsync($"{Number(1)}-remove");
		await Until(page, new(0, 0), new(10, 1));
	}

	/// <summary>A number that can't work stays as it was typed, and the form says what is wrong with it.</summary>
	[Fact]
	public async Task ANumberThatCantWork_IsAProblem_AtItsField()
	{
		var (page, _) = await OpenAsync(Axis(BuiltInSources.CenteredValueAxis, Centered));
		await using var closes = page;
		await page.EnterAsync(Number(1), "20");
		await page.UntilAsync(() => page.Has("#to-fix"));
		Assert.Equal("20", page.One(Number(1)).Value);
		Assert.NotEmpty(page.All("#value-axis .bad"));
		Assert.Equal(Number(1)[1..], Assert.Single(page.All("#value-axis-points input"), static field => field["aria-invalid"] == "true")["id"]);
		Assert.True(page.One("#value-axis-add").IsDisabled);
		await page.EnterAsync(Number(1), "4");
		await page.UntilAsync(() => !page.Has("#to-fix"));
		await Until(page, new(-2, -1), new(4, 0), new(12, 1));
	}

	/// <summary>Sideways is the number, and up and down the place. It can't pass its neighbors, and one drag is one step for undo.</summary>
	[Fact]
	public async Task AKnob_IsDragged()
	{
		var (page, _) = await OpenAsync(Axis(BuiltInSources.ValueAxis, """{ "number": 0, "at": 0 }, { "number": 5, "at": 0.5 }, { "number": 10, "at": 1 }"""));
		await using var closes = page;
		const string plot = "#value-axis-plot";
		await page.PlaceAsync(plot, top: 0, height: 142, width: 388, left: 0);
		var at = ValueAxisPlot.Of([new(0, 0), new(5, 0.5), new(10, 1)], isCentered: false);
		await page.PointerAsync(plot, "down", at.Y(0.5), false, at.X(5));
		await page.PointerAsync(plot, "move", at.Y(0.25), false, at.X(7));
		await Until(page, new(0, 0), new(7, 0.25), new(10, 1));
		await page.PointerAsync(plot, "move", at.Y(0.25), false, at.X(11));
		await page.PointerAsync(plot, "up", at.Y(0.25), false, at.X(11));
		await page.UntilAsync(() => Points(page)[1].Number is >= 9 and < 10);
		await page.PressAsync("Ctrl+z");
		await Until(page, new(0, 0), new(5, 0.5), new(10, 1));
	}

	[Fact]
	public async Task TheGraph_ShowsWhereTheValueIs_AndNothingWithoutData()
	{
		var (page, run) = await OpenAsync(Axis(BuiltInSources.ValueAxis, Plain));
		await using var closes = page;
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		run.MoveComputed("warm", 4);
		await page.UntilAsync(() => page.Has("#value-axis-now") && page.One("#value-axis-now")["data-number"] == "4");
		run.MoveComputed("warm", null);
		await page.UntilAsync(() => !page.Has("#value-axis-now"));
	}

	/// <summary>The numbers of the value before were the usual ones, so the usual ones of the new value take their place.</summary>
	[Fact]
	public async Task AnotherValue_BringsItsUsualRange_UnlessSomebodyChoseTheNumbers()
	{
		var (page, _) = await OpenAsync(Axis(BuiltInSources.ValueAxis, """{ "number": -2, "at": 0 }, { "number": 12, "at": 1 }"""));
		await using var closes = page;
		await Choose("crime");
		await Until(page, new(0, 0), new(5, 1));
		await page.EnterAsync(Number(1), "3");
		await Until(page, new(0, 0), new(3, 1));
		await Choose("warmth");
		await page.UntilAsync(() => BuiltInSources.AxisIn(Made(page)) is ComputedAxisSourceDto { Source: "warm" });
		Assert.Equal([new(0, 0), new(3, 1)], Points(page));

		async Task Choose(string name)
		{
			await page.ClickAsync("#custom-computed-made-settings-value");
			await page.FillAsync("#picker-text", name);
			await page.PressAsync("Enter");
		}
	}
}
