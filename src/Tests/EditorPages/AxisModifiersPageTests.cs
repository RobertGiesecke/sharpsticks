using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A curve with points, a round deadzone and a trim in the details of a route.</summary>
public sealed class AxisModifiersPageTests
{
	private const string Three = """{ "kind": "points", "points": [{ "in": -1, "out": -1 }, { "in": 0, "out": 0 }, { "in": 1, "out": 1 }] }""";

	/// <summary>The two axes of the small stick, and nothing else.</summary>
	private static ProfileDocument Stick(string modifier = "") => Change("Stick", """ "routes": [], "layerControls": [], "layers": [{ "id": "main" }] """,
		AxisRoute("one", "right", "rx", "rx", more: modifier.Length == 0 ? "" : $", \"modifier\": {modifier}") + "," + AxisRoute("two", "right", "ry", "ry"));

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile)
	{
		var page = await EditorPage.OpenAsync(profile);
		await page.ClickAsync("main [data-route=one]");
		return page;
	}

	private static ModifierDto? Stored(EditorPage page, string route = "one") => ((AxisRouteDto)page.Host.Edited("stick").Routes!.Value.Single(known => known.Id == route)).Modifier;
	private static (double In, double Out)[] Points(EditorPage page) => Stored(page) is PointCurveDto curve ? [..curve.Points.Select(static point => (point.In, point.Out))] : [];
	private static Task PointsAsync(EditorPage page, params (double In, double Out)[] expected) => page.UntilAsync(() => Points(page).SequenceEqual(expected), string.Join(", ", Points(page)));

	/// <summary>In the window, with the graph at its top left and as large as it is drawn.</summary>
	private static (double X, double Y) At(double x, double y) => (Curves.GraphX(x), Curves.GraphY(y));

	[Fact]
	public async Task TheMouse_Drags_Adds_AndEachDragIsOneStep()
	{
		await using var page = await OpenAsync(Stick(Three));
		await page.PlaceAsync("#graph", 0.0, 268.0, 388.0);
		var (fromX, fromY) = At(0.0, 0.0);
		await page.PointerAsync("#graph", "down", fromY + 2.0, x: fromX + 1.0);
		await page.PointerAsync("#graph", "up", fromY + 2.0, x: fromX + 1.0);
		// Touching it moves nothing.
		await PointsAsync(page, (-1, -1), (0, 0), (1, 1));
		Assert.Equal("true", page.One("#point-1")["aria-pressed"]);

		await page.PointerAsync("#graph", "down", fromY, x: fromX);
		foreach (var (x, y) in ((double, double)[])[(0.1, 0.3), (0.25, 0.5)])
		{
			var (toX, toY) = At(x, y);
			await page.PointerAsync("#graph", "move", toY, x: toX);
		}

		await page.PointerAsync("#graph", "up", At(0.25, 0.5).Y, x: At(0.25, 0.5).X);
		await PointsAsync(page, (-1, -1), (0.25, 0.5), (1, 1));
		await page.ClickAsync("#undo");
		await PointsAsync(page, (-1, -1), (0, 0), (1, 1));

		// A double-click adds one there. The click is at the corner of the window, so the graph is moved.
		var (addX, addY) = At(0.5, 0.8);
		await page.PlaceAsync("#graph", -addY, 268.0, 388.0, -addX);
		await page.DoubleClickAsync("#graph");
		await PointsAsync(page, (-1, -1), (0, 0), (0.5, 0.8), (1, 1));
		Assert.Equal("point-2", page.FocusedId);
	}

	[Fact]
	public async Task TheKeyboard_Moves_AndRemoves()
	{
		await using var page = await OpenAsync(Stick(Three));
		await page.FocusAsync("#point-1");
		await page.PressAsync("ArrowRight", "ArrowUp", "ArrowUp", "Shift+ArrowDown");
		await PointsAsync(page, (-1, -1), (0.01, 0.019), (1, 1));
		Assert.True(page.HasTakenKey);
		await page.PressAsync("Delete");
		await PointsAsync(page, (-1, -1), (1, 1));
		Assert.Equal("point-1", page.FocusedId);
		// Two have to stay.
		await page.PressAsync("Delete");
		await PointsAsync(page, (-1, -1), (1, 1));
		await page.ClickAsync("#points-add");
		await PointsAsync(page, (-1, -1), (0, 0), (1, 1));
		Assert.Equal("point-1", page.FocusedId);
	}

	[Fact]
	public async Task TheTable_HasTheNumbers_AndStaysInOrder()
	{
		await using var page = await OpenAsync(Stick(Three));
		Assert.Equal(3, page.All("#points-table .points-row").Count);
		// In a field, the key deletes a digit.
		await page.FocusAsync("#points-in-1");
		await page.PressAsync("Delete");
		await PointsAsync(page, (-1, -1), (0, 0), (1, 1));
		await page.EnterAsync("#points-in-1", "0.4");
		await page.EnterAsync("#points-out-1", "0.2");
		await PointsAsync(page, (-1, -1), (0.4, 0.2), (1, 1));
		await page.ClickAsync("#points-remove-0");
		await PointsAsync(page, (0.4, 0.2), (1, 1));
		Assert.True(page.One("#points-remove-0").IsDisabled);
		Assert.Equal("a curve needs at least two points", page.One("#points-remove-0")["data-why"]);
	}

	[Fact]
	public async Task BothSidesCanBeTheSame_AndTheLineCanBeRound()
	{
		await using var page = await OpenAsync(Stick("""{ "kind": "points", "points": [{ "in": -1, "out": -1 }, { "in": 0, "out": 0 }, { "in": 0.5, "out": 0.1 }, { "in": 1, "out": 1 }] }"""));
		var straight = page.One("#curve-path")["d"];
		await page.ClickAsync("#points-rounded");
		await page.UntilAsync(() => Stored(page) is PointCurveDto { Rounded: true });
		Assert.NotEqual(straight, page.One("#curve-path")["d"]);
		await page.ClickAsync("#points-same");
		await page.UntilAsync(() => Stored(page) is PointCurveDto { SameOnBothSides: true });
		await PointsAsync(page, (0, 0), (0.5, 0.1), (1, 1));
		Assert.Equal(2, page.All("#graph .curve-mirrored").Count);
		await page.ClickAsync("#points-same");
		await PointsAsync(page, (-1, -1), (-0.5, -0.1), (0, 0), (0.5, 0.1), (1, 1));
	}

	[Fact]
	public async Task UsePointsInstead_BeginsWithTheCurveThatIsThere()
	{
		await using var page = await OpenAsync(Stick("""{ "kind": "curve", "exponent": 1.8, "max": 0.5 }"""));
		await page.ClickAsync("#use-points");
		await page.UntilAsync(() => Stored(page) is PointCurveDto);
		Assert.Equal(0.5, Points(page)[^1].Out, 3);
		Assert.Equal(0.5 * Math.Pow(0.5, 1.8), PointEdits.Read((PointCurveDto)Stored(page)!, 0.5), 0.02);
		Assert.True(page.Has("#points-table"));
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Stored(page) is CurveDto { Exponent: 1.8 });
	}

	[Fact]
	public async Task WhileItRuns_TheWholeCurveIsSent()
	{
		var host = new EditorHost(Stick(Three)) { IsRunning = true };
		_ = new LiveRun(host);
		var sent = new List<string>();
		host.Instead = (request, ask) =>
		{
			if (request["type"]!.ToString() == "curve.tune")
			{
				sent.Add($"{request["curve"]} {request["values"]!.ToJsonString()}");
			}

			return ask();
		};
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=one]");
		await page.UntilAsync(() => page.Has("#tune"));
		await page.ClickAsync("#tune");
		await page.EnterAsync("#points-out-1", "0.3");
		await page.UntilAsync(() => sent.Count > 0);
		Assert.StartsWith("route:one ", sent[^1], StringComparison.Ordinal);
		Assert.Contains("\"count\":3", sent[^1], StringComparison.Ordinal);
		Assert.Contains("\"out1\":0.3", sent[^1], StringComparison.Ordinal);
	}

	[Fact]
	public async Task ARoundDeadzone_AsksForTheOtherAxis_AndIsForBoth()
	{
		await using var page = await OpenAsync(Stick());
		await page.ChooseAsync("#curve-select", "Round deadzone…");
		await page.AnswerAsync("Thumb vertical");
		await page.UntilAsync(() => Stored(page) is RoundDeadzoneDto { Other: DeviceAxisSourceDto { Axis: Axis.Ry }, Inner: null, Outer: null });
		await page.EnterAsync("#round-inner", "15");
		await page.EnterAsync("#round-outer", "90");
		await page.UntilAsync(() => Stored(page) is RoundDeadzoneDto { Inner: 0.15, Outer: 0.9 });

		Assert.False(page.Has("#round-differs"));
		await page.ClickAsync("#round-both");
		await page.UntilAsync(() => Stored(page, "two") is RoundDeadzoneDto { Other: DeviceAxisSourceDto { Axis: Axis.Rx }, Inner: 0.15, Outer: 0.9 });
		Assert.False(page.Has("#round-both"));
		// The other one has others then.
		await page.EnterAsync("#round-inner", "20");
		await page.UntilAsync(() => page.Has("#round-both"));
		Assert.Equal("Thumb vertical has 15 % and 90 %", page.Text("#round-differs"));
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => !page.Has("#round-both"));
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Stored(page, "two") is null);
	}

	[Fact]
	public async Task ATrim_GetsItsButtons_AfterTheCurveThatIsThere()
	{
		await using var page = await OpenAsync(Stick("""{ "kind": "curve", "max": 0.5 }"""));
		await page.ChooseAsync("#curve-select", "Trim");
		await page.UntilAsync(() => Stored(page) is ModifierChainDto { Steps: [CurveDto, TrimDto] });
		await page.ClickAsync("#trim-hold-step1");
		await page.AnswerAsync("Trigger");
		// Of the whole travel, and the profile has it from the center to an end.
		await page.EnterAsync("#trim-press-step1", "5");
		await page.UntilAsync(() => Stored(page) is ModifierChainDto { Steps: [_, TrimDto { Hold: DeviceButtonSourceDto { Button: 1 }, PerPress: 0.1, More: null }] });
		Assert.Contains("Trigger", page.Text("#trim-hold-step1"), StringComparison.Ordinal);
		await page.ClickAsync("#trim-hold-step1-remove");
		await page.UntilAsync(() => Stored(page) is ModifierChainDto { Steps: [_, TrimDto { Hold: null, PerPress: 0.1 }] });
		Assert.Equal("trim-hold-step1", page.FocusedId);
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task WhileItRuns_ATrimSaysWhereItIs(bool isInList)
	{
		const string trim = """{ "kind": "trim", "more": { "kind": "button", "device": "left", "button": 1 } }""";
		var host = new EditorHost(Stick(isInList ? $$"""{ "kind": "chain", "steps": [{ "kind": "curve", "max": 0.5 }, {{trim}}] }""" : trim)) { IsRunning = true };
		var run = new LiveRun(host);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=one]");
		if (isInList)
		{
			await page.ClickAsync("#stage-step-1-name");
		}

		foreach (var (center, text) in ((double, string)[])[(0.24, "+12 %"), (-0.05, "−2.5 %"), (0.0, "0 %")])
		{
			Say(center);
			await page.UntilAsync(() => page.All("[id^=trim-now]").Any(shown => shown.Text == text));
		}

		void Say(double center)
		{
			if (isInList)
			{
				run.SetSteps("one", LiveRun.Axis(0.5), new StepSample(0.5, 0.25, null), new StepSample(0.25, 0.25 + center, center));
			}
			else
			{
				run.Set("one", LiveRun.Axis(0.5) with { Blend = center });
			}
		}
	}

	/// <summary>The profile says the share of a blend in the same place, and it runs as it was before the change.</summary>
	[Fact]
	public async Task ThatOfABlend_IsNoTrim()
	{
		var host = new EditorHost(Stick("""{ "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.5 }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } }] }""")) { IsRunning = true };
		var run = new LiveRun(host);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=one]");
		await page.ChooseAsync("#curve-select", "Linear");
		await page.UntilAsync(() => Stored(page) is null);
		await page.ChooseAsync("#curve-select", "Trim");
		await page.UntilAsync(() => Stored(page) is TrimDto && page.Has("#trim-hold"));
		run.Set("one", LiveRun.Axis(0.5) with { Blend = 0.4 });
		await page.PassAsync(200);
		Assert.False(page.Has("#trim-now"));
	}

	[Theory]
	[InlineData("trim", "Add a trim…")]
	[InlineData("curve with points", "Use a curve with points…")]
	[InlineData("deadzone", "Add a round deadzone…")]
	[InlineData("round deadzone", "Add a round deadzone…")]
	public async Task TheSearchEverywhere_FindsThem(string words, string action)
	{
		await using var page = await EditorPage.OpenAsync(Stick());
		await page.ClickAsync("#tab-devices");
		Assert.Contains(action, await page.ActionsAsync(words));
	}

	[Fact]
	public async Task TheSearch_AsksForTheRoute_OrAddsAStepToTheList()
	{
		await using var page = await EditorPage.OpenAsync(Stick());
		await page.ClickAsync("#tab-devices");
		await page.DoAsync("Add a trim");
		Assert.Equal("For which route?", page.Question());
		await page.AnswerAsync("Thumb horizontal");
		await page.UntilAsync(() => Stored(page) is TrimDto && page.Has("#trim-hold"));
		await page.ClickAsync("#add-step");
		await page.PickAsync("Curve");
		await page.UntilAsync(() => Stored(page) is ModifierChainDto);
		await page.DoAsync("Add step: curve with points");
		await page.UntilAsync(() => Stored(page) is ModifierChainDto { Steps: [TrimDto, CurveDto, PointCurveDto] });
	}

	[Theory]
	[InlineData("response curve")]
	[InlineData("deadzone")]
	[InlineData("trim")]
	public async Task TheSearch_FindsThem(string words)
	{
		await using var page = await OpenAsync(Stick("""{ "kind": "chain", "steps": [{ "kind": "curve" }] }"""));
		await page.ClickAsync("#stage-step-add");
		Assert.NotEmpty(await page.OfferedAsync(words));
	}
}
