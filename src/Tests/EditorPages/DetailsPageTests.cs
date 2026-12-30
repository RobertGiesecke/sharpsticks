using System.Globalization;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The details of a route: its curve in numbers, blends, the settings of its axis and the input that can be moved without a device.</summary>
public sealed class DetailsPageTests
{
	private const string Lever = """{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } }""";

	private static readonly ProfileDocument _Details = Change("Details",
		$$"""
		"curves": {
		  "stick": { "kind": "curve", "name": "Stick", "exponent": 1.8 },
		  "precision": { "kind": "curve", "name": "Precision", "exponent": 2.6, "max": 0.5 },
		  "both": { "kind": "blended", "name": "Both", "normal": { "kind": "ref", "curve": "stick" }, "precision": { "kind": "curve", "max": 0.3 }, "factorCurve": { "kind": "curve", "exponent": 0.5 }, "factors": [{{Lever}}] }
		}
		""",
		string.Join(',',
			AxisRoute("blend", "right", "x", "x", "gimbals-fine", $$""", "modifier": { "kind": "blended", "normal": { "kind": "ref", "curve": "stick" }, "precision": { "kind": "ref", "curve": "precision" }, "factors": [{{Lever}}] }"""),
			AxisRoute("both-x", "pedals", "slider1", "y", "gimbals-fine", """, "modifier": { "kind": "ref", "curve": "both" }"""),
			AxisRoute("both-y", "pedals", "slider2", "z", "gimbals-fine", """, "modifier": { "kind": "ref", "curve": "both" }"""),
			"""
			{ "kind": "zones", "id": "zones", "layer": "gimbals-fine", "source": { "kind": "axis", "device": "pedals", "axis": "z" }, "zones": [
			  { "id": "z1", "min": -1, "max": -0.4, "target": { "kind": "outputButton", "output": "vjoy", "button": 20 } },
			  { "id": "z2", "min": 0.2, "max": 0.8, "mode": "pulse", "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }] },
			{ "kind": "zones", "id": "one-zone", "layer": "gimbals-fine", "source": { "kind": "axis", "device": "left", "axis": "x" }, "zones": [
			  { "id": "z3", "min": -0.8, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 79 } }] },
			{ "kind": "axisToScroll", "id": "scroll", "layer": "gimbals-fine", "source": { "kind": "axis", "device": "right", "axis": "ry" }, "axis": "vertical" }
			"""));

	private static async Task<EditorPage> OpenAsync(string route, string mode = "main")
	{
		var page = await EditorPage.OpenAsync(new EditorHost(_Details).With(Connected));
		if (mode != "main")
		{
			await page.ClickAsync($"[data-mode={mode}]");
		}

		await SelectAsync(page, route);
		return page;
	}

	private static Task SelectAsync(EditorPage page, string route) => page.ClickAsync($"main [data-route={route}]");
	private static string Value(EditorPage page, string id) => page.One($"#{id}").Value;
	private static string Chosen(EditorPage page, string id) => page.One($"#{id}") is var select ? select.All("option").First(option => option.Value == select.Value).Text : string.Empty;

	/// <summary>Raw, normalized, scaled, curved and the output.</summary>
	private static double[] Stages(EditorPage page) => [..page.All("#stages .m").Select(static stage => Number(stage.Text))];
	private static double Number(string text) => double.Parse(text.Replace('−', '-'), CultureInfo.InvariantCulture);

	private static async Task UndoAllAsync(EditorPage page)
	{
		while (!page.One("#undo").IsDisabled)
		{
			await page.ClickAsync("#undo");
		}
	}

	[Fact]
	public async Task ATypedExponent_StaysInItsLimits_AndCountsForAllThatShareTheCurve()
	{
		await using var page = await OpenAsync("roll");
		Assert.Equal(("X", "Roll", "1.8"), (Value(page, "nmIn"), Value(page, "nmOut"), Value(page, "p-exponent")));

		await page.EnterAsync("#p-exponent", "2.4");
		Assert.Equal("2.4", Value(page, "p-exponent"));
		// The second time it is at the limit already, and the field has to show that all the same.
		for (var time = 0; time < 2; time++)
		{
			await page.EnterAsync("#p-exponent", "9");
			Assert.Equal("6", Value(page, "p-exponent"));
		}

		Assert.True(page.Has("#handle-linear"));
		await page.EnterAsync("#p-exponent", "1");
		// On a straight line it has nothing to change.
		Assert.False(page.Has("#handle-linear"));
		await SelectAsync(page, "pitch");
		Assert.Equal("1", Value(page, "p-exponent"));
		Assert.False(page.Has("#to-fix"));

		await UndoAllAsync(page);
		Assert.Equal("1.8", Value(page, "p-exponent"));
	}

	[Fact]
	public async Task ASharedCurve_CanBeMadeUnique_AndAnotherOneTaken()
	{
		await using var page = await OpenAsync("roll");

		await page.ClickAsync("#make-unique");
		Assert.False(page.Has("#make-unique"));
		await page.EnterAsync("#p-exponent", "3");
		await SelectAsync(page, "pitch");
		Assert.Equal(("1.8", "Stick"), (Value(page, "p-exponent"), Chosen(page, "curve-select")));

		await SelectAsync(page, "roll");
		Assert.Equal("3", Value(page, "p-exponent"));
		await page.ChooseAsync("#curve-select", page.All("#curve-select option").First(static option => option.Text.StartsWith("Precision", StringComparison.Ordinal)).Text);
		Assert.Equal(("0.5", "2.6"), (Value(page, "p-max"), Value(page, "p-exponent")));
		await page.ChooseAsync("#curve-select", "Linear");
		Assert.Equal(("1", "Linear"), (Value(page, "p-exponent"), Chosen(page, "curve-select")));
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task TheInput_IsMovedByKeysToo_AndThatChangesNothing()
	{
		await using var page = await OpenAsync("roll");

		await page.FillAsync("#sim", "50");
		Assert.Equal(0.5, Stages(page)[0]);
		await page.PressAsync("ArrowRight");
		Assert.Equal(0.51, Stages(page)[0]);
		await page.PressAsync("Shift+ArrowRight");
		Assert.Equal(0.511, Stages(page)[0]);
		await page.PressAsync("ArrowLeft", "ArrowLeft");
		Assert.Equal(0.491, Stages(page)[0]);

		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task TheSettingsOfTheAxis_CountFromStageToStage()
	{
		await using var page = await OpenAsync("roll");
		await page.FillAsync("#sim", "50");

		await page.EnterAsync("#p-deadzone", "0.2");
		await page.EnterAsync("#p-scale", "0.5");
		await page.EnterAsync("#p-offset", "0.1");
		// (0.5 - 0.2) / 0.8, then half of it and 0.1 more.
		Assert.Equal(0.375, Stages(page)[1]);
		Assert.Equal(0.2875, Stages(page)[2], 0.0006);

		await page.ClickAsync("#p-invert");
		Assert.Equal(-0.375, Stages(page)[1]);
		await page.ClickAsync("#p-invert");
		await page.ChooseAsync("#p-range", "0 to 1");
		// 0.75 of the travel.
		Assert.Equal(0.6875, Stages(page)[1], 0.0006);
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task ALeverAtRest_IsAtTheStartOfItsRange()
	{
		await using var page = await OpenAsync("zoom");

		Assert.Equal("u", Value(page, "p-range"));
		Assert.Equal([0, -1, -1, -1], Stages(page)[1..]);
	}

	[Fact]
	public async Task AnEmptyName_GivesTheOneOfTheControl()
	{
		await using var page = await OpenAsync("roll");

		await page.EnterAsync("#nmIn", "Stick X");
		await SelectAsync(page, "pitch");
		await SelectAsync(page, "roll");
		Assert.Equal("Stick X", Value(page, "nmIn"));
		await page.EnterAsync("#nmIn", "");
		Assert.Equal("X", Value(page, "nmIn"));
	}

	[Theory]
	[InlineData("mouse-x", "main", "1000")]
	[InlineData("scroll", "gimbals-fine", "10")]
	public async Task AnEmptySensitivity_IsTheUsualOne(string route, string mode, string usual)
	{
		await using var page = await OpenAsync(route, mode);

		await page.EnterAsync("#p-sensitivity", "20");
		Assert.Equal("20", Value(page, "p-sensitivity"));
		await page.EnterAsync("#p-sensitivity", "");
		Assert.Equal((usual, ""), (page.One("#p-sensitivity")["placeholder"], Value(page, "p-sensitivity")));
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task TheLever_MixesBothCurves_AndIsTheSameForItsOwnRoute()
	{
		await using var page = await OpenAsync("blend", "gimbals-fine");

		await page.FillAsync("#blend-lever-0", "30");
		await page.FillAsync("#sim", "62");
		Assert.Equal(0.7 * Math.Pow(0.62, 1.8) + 0.3 * 0.5 * Math.Pow(0.62, 2.6), Stages(page)[3], 0.002);

		await page.ClickAsync("#tab-precision");
		Assert.Equal(("2.6", "0.5"), (Value(page, "p-exponent"), Value(page, "p-max")));
		await page.ClickAsync("[data-mode=main]");
		await SelectAsync(page, "zoom");
		Assert.Equal(0.3, Stages(page)[1]);
	}

	[Fact]
	public async Task OneSideOfABlend_CanBeMadeUnique_OrTheBlendRemoved()
	{
		await using var page = await OpenAsync("blend", "gimbals-fine");

		await page.ClickAsync("#tab-precision");
		await page.ClickAsync("#make-side-unique");
		Assert.StartsWith("Precision (", Chosen(page, "side-select"), StringComparison.Ordinal);
		await page.ClickAsync("#tab-normal");
		Assert.Equal("Stick", Chosen(page, "side-select"));
		await UndoAllAsync(page);

		await page.ClickAsync("#remove-blend");
		Assert.False(page.Has("#blend-lever-0"));
		Assert.Equal(("1.8", "Stick"), (Value(page, "p-exponent"), Chosen(page, "curve-select")));
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task ASharedBlend_CountsWithTheShapeOfItsLever_AndStaysWhenOneRouteGetsItsOwn()
	{
		await using var page = await OpenAsync("both-x", "gimbals-fine");
		await page.FillAsync("#blend-lever-0", "25");
		await page.FillAsync("#sim", "50");
		// A quarter of the pull is half of the blend.
		Assert.Equal(0.5 * Math.Pow(0.5, 1.8) + 0.5 * 0.3 * 0.5, Stages(page)[3], 0.002);

		await page.ClickAsync("#tab-precision");
		await page.ClickAsync("#make-unique");
		await page.EnterAsync("#p-max", "0.9");
		await SelectAsync(page, "both-y");
		await page.ClickAsync("#tab-precision");
		Assert.Equal("0.3", Value(page, "p-max"));
		await SelectAsync(page, "both-x");
		await page.ClickAsync("#tab-precision");
		Assert.Equal("0.9", Value(page, "p-max"));
	}

	[Fact]
	public async Task AnInheritedRoute_IsOnlyShown_AndLeadsToWhereItIsSet()
	{
		await using var page = await OpenAsync("roll", "landing");
		Assert.True(page.One("#p-exponent").IsDisabled);
		Assert.True(page.One("#curve-select").IsDisabled);
		Assert.Empty(page.All("[id^=handle-]"));

		await page.ClickAsync("#band-go");
		Assert.StartsWith("Set in Main", page.Text("#band"), StringComparison.Ordinal);
		Assert.Equal("roll", page.One("main [data-route].on")["data-route"]);
		Assert.Equal(3, page.All("[id^=handle-]").Count);

		await page.ClickAsync("#back");
		Assert.StartsWith("Inherited from | Main |", page.One("#band").Parts, StringComparison.Ordinal);
	}

	[Fact]
	public async Task Zones_SayWhichOneTheInputIsIn()
	{
		await using var page = await OpenAsync("zones", "gimbals-fine");
		string[] States() => [..page.All(".zone").Select(static zone => zone.Parts.Split(" | ").Single(static part => part is "pressed" or "released"))];

		await SelectAsync(page, "one-zone");
		Assert.Equal("Center view", Value(page, "nmOut"));
		Assert.Equal(["pressed"], States());

		await SelectAsync(page, "zones");
		Assert.Equal(["released", "released"], States());
	}
}
