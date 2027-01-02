using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Several modifiers one after the other in the details: their list, its keys and its menu, and the values of the steps.</summary>
public sealed class ModifierStepsPageTests
{
	private const string Now = "What comes out of this step now.";
	private const string Simulated = "What comes out of this step for the simulated input.";
	private const string Lever = """{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } }""";
	private const string Blend = $$"""{ "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.2 }, "factors": [{{Lever}}] }""";
	private const string Half = """{ "kind": "curve", "max": 0.5 }""";
	private const string Square = """{ "kind": "curve", "exponent": 2 }""";
	private const string Stick = """{ "kind": "ref", "curve": "stick" }""";

	private static string Chain(params string[] steps) => $$"""{ "kind": "chain", "steps": [{{string.Join(", ", steps)}}] }""";

	private static ProfileDocument Profile(string modifier, string curves = "") => Change("Steps", curves.Length == 0 ? "" : $$"""
		"curves": { "stick": { "kind": "curve", "name": "Stick", "exponent": 1.8 }, "precision": { "kind": "curve", "name": "Precision", "exponent": 2.6, "max": 0.5 }, {{curves}} }
		""", AxisRoute("chain", "left", "x", "slider2", more: $""", "modifier": {modifier}"""));

	private static async Task<EditorPage> OpenAsync(string modifier, string curves = "")
	{
		var page = await EditorPage.OpenAsync(Profile(modifier, curves));
		await page.ClickAsync("main [data-route=chain]");
		return page;
	}

	private static ModifierDto? Stored(EditorPage page) => ((AxisRouteDto)page.Host.Stored("steps").Routes!.Value.Single(static route => route.Id == "chain")).Modifier;

	private static string Text(ModifierDto? modifier) => modifier switch
	{
		null => "none",
		CurveDto curve => $"{curve.Name}{(curve.Max is { } max ? $"max{max.ToString(CultureInfo.InvariantCulture)}" : null)}{(curve.Exponent is { } exponent ? $"exp{exponent.ToString(CultureInfo.InvariantCulture)}" : null)}" is { Length: > 0 } text ? text : "linear",
		CurveReferenceDto reference => reference.Curve,
		ModifierChainDto chain => $"[{string.Join(", ", chain.Steps.Select(Text))}]",
		BlendedCurveDto blend => $"{Text(blend.Normal)} + {Text(blend.Precision)}",
		_ => modifier.GetType().Name,
	};

	private static Task StoredAsync(EditorPage page, string expected) => page.UntilAsync(() => Text(Stored(page)) == expected, $"the modifier is {expected}");

	/// <summary>The names in a list, the selected one in brackets.</summary>
	private static string Rows(EditorPage page, string key = "") =>
		string.Join(", ", page.All($"#stage-steps{key} .mod-step").Select(static row => row.HasClass("on") ? $"[{row.One(".mod-name").Text}]" : row.One(".mod-name").Text));

	private static string[] Values(EditorPage page, string key = "") => [..page.All($"#stage-steps{key} .step-out").Select(static value => value.Text)];
	private static string? Tip(EditorPage page, int step, string key = "") => page.One($"#stage-step{key}-{step}-out")["title"];

	/// <summary>Chooses what a new step does, by what its entry begins with.</summary>
	private static Task PickAsync(EditorPage page, string step) => page.ClickAsync(page.All(".pick-row").First(row => row.One(".nm").Text.StartsWith(step, StringComparison.Ordinal)));

	[Fact]
	public async Task WithOneModifier_AStepCanBeAdded_AndTheListGoesWithTheLastButOne()
	{
		await using var page = await OpenAsync(Stick);
		Assert.False(page.Has("#stage-steps"));
		await page.FillAsync("#sim", "50");
		var before = page.All("#stages .m").Last().Text;

		await page.ClickAsync("#add-step");
		Assert.Equal(["Curve", "Curve with points", "Smoothing", "Blend with a lever…", "Only while a button is held…", "Value of another axis…", "Round deadzone…", "Trim", "Precision", "Stick"], page.All(".pick-row").Select(static row => row.One(".nm").Text).Take(10));
		await PickAsync(page, "Curve");
		Assert.Equal("stage-step-1-grip", page.FocusedId);
		await StoredAsync(page, "[stick, linear]");
		Assert.Equal("Stick, [Linear]", Rows(page));
		// Nothing changes at first.
		Assert.Equal(before, page.All("#stages .m").Last().Text);
		Assert.Equal([before, before], Values(page));
		Assert.Equal(Simulated, Tip(page, 0));
		Assert.Equal("line", page.One("#stage-select-step1").Value);
		Assert.False(page.Has("#add-step") || page.Has("#stage-add-step-step1"));

		await page.EnterAsync("#p-max-step1", "0.5");
		await StoredAsync(page, "[stick, max0.5]");
		Assert.Equal((Math.Pow(0.5, 1.8) * 0.5).ToString("0.000", CultureInfo.InvariantCulture), Values(page)[1]);

		await page.ClickAsync("#stage-step-add");
		await PickAsync(page, "Curve");
		Assert.Equal("stage-step-2-grip", page.FocusedId);
		await StoredAsync(page, "[stick, max0.5, linear]");
		Assert.Equal("Stick, max 0.5, [Linear]", Rows(page));
		await page.ClickAsync("#undo");
		await StoredAsync(page, "[stick, max0.5]");

		await page.ClickAsync("#stage-step-1-remove");
		await StoredAsync(page, "stick");
		Assert.False(page.Has("#stage-steps"));
		Assert.True(page.Has("#p-max") && page.Has("#add-step"));
		await page.ClickAsync("#undo");
		await StoredAsync(page, "[stick, max0.5]");
	}

	[Fact]
	public async Task AClickSelects_AndShowsTheGraphAndTheSettings()
	{
		await using var page = await OpenAsync(Chain(Half, Stick, Square));
		Assert.Equal("[max 0.5], Stick, exponent 2", Rows(page));
		await page.FillAsync("#sim", "100");
		Assert.Equal(["0.500", "0.287", "0.082"], Values(page));

		await page.ClickAsync("#stage-step-2");
		Assert.Equal("max 0.5, Stick, [exponent 2]", Rows(page));
		Assert.Equal("2", page.One("#p-exponent-step2").Value);
		Assert.True(page.Has("#graph") && page.Has("#handle-exponent"));
		var dot = page.One("#dot")["cx"];

		// The result, from the input of the first step.
		await page.ClickAsync("#steps-tab-all");
		Assert.True(page.Has("#steps-graph") && !page.Has("#graph") && page.Has("#p-exponent-step2"));
		Assert.NotEqual(dot, page.One("#dot")["cx"]);
		Assert.StartsWith("M12 ", page.One("#steps-path")["d"], StringComparison.Ordinal);
		await page.ClickAsync("#stage-step-1-name");
		Assert.True(page.Has("#steps-graph"));
		await page.ClickAsync("#steps-tab-one");
		Assert.True(page.Has("#graph") && page.Has("#stage-unique-step1"));
		Assert.Contains(await page.ActionsAsync("Show step"), static title => title.StartsWith("Show step 1", StringComparison.Ordinal));
	}

	[Fact]
	public async Task TheKeysOfTheGrip_MoveAndCopy()
	{
		await using var page = await OpenAsync(Chain(Half, Stick, Square));
		await page.FocusAsync("#stage-step-0-grip");
		await page.PressAsync("Alt+ArrowDown");
		await StoredAsync(page, "[stick, max0.5, exp2]");
		Assert.Equal("Stick, [max 0.5], exponent 2", Rows(page));
		await page.UntilAsync(() => page.FocusedId == "stage-step-1-grip");
		await page.PressAsync("Alt+ArrowDown");
		await StoredAsync(page, "[stick, exp2, max0.5]");
		await page.PressAsync("Alt+ArrowDown");
		Assert.Equal("Stick, exponent 2, [max 0.5]", Rows(page));
		await page.UntilAsync(() => page.FocusedId == "stage-step-2-grip");
		await page.PressAsync("Alt+ArrowUp");
		await StoredAsync(page, "[stick, max0.5, exp2]");

		// Each is one step of undo.
		await page.ClickAsync("#undo");
		await StoredAsync(page, "[stick, exp2, max0.5]");
		await page.ClickAsync("#undo");
		await page.ClickAsync("#undo");
		await StoredAsync(page, "[max0.5, stick, exp2]");
	}

	[Fact]
	public async Task ACopyOfAnOwnStep_IsIndependent_AndOneOfASharedStepIsShared()
	{
		await using var page = await OpenAsync(Chain(Half, Stick));
		await page.FocusAsync("#stage-step-0-grip");
		await page.PressAsync("Ctrl+d");
		await StoredAsync(page, "[max0.5, max0.5, stick]");
		Assert.True(page.HasTakenKey);
		Assert.Equal("max 0.5, [max 0.5], Stick", Rows(page));
		await page.EnterAsync("#p-max-step1", "0.7");
		await StoredAsync(page, "[max0.5, max0.7, stick]");

		await page.FocusAsync("#stage-step-2-grip");
		await page.PressAsync("Ctrl+d");
		await StoredAsync(page, "[max0.5, max0.7, stick, stick]");
		await page.EnterAsync("#p-exponent-step3", "3");
		await page.UntilAsync(() => page.Host.Stored("steps").Curves!["stick"] is CurveDto { Exponent: 3 });
		await page.ClickAsync("#stage-step-2");
		Assert.Equal("3", page.One("#p-exponent-step2").Value);
	}

	[Fact]
	public async Task TheMenu_HasTheSame_AndAStepBeforeOrAfter()
	{
		await using var page = await OpenAsync(Chain(Half, Stick, Square));
		Assert.Equal(["Add step before…", "Add step after…", "/ Copy [Ctrl+D]", "Move up [Alt+Up]", "Move down [Alt+Down]", "/ Remove step"], await page.MenuAsync("#stage-step-1"));
		Assert.Equal("max 0.5, [Stick], exponent 2", Rows(page));
		await page.ChooseInMenuAsync("Add step before…");
		await PickAsync(page, "Curve");
		await StoredAsync(page, "[max0.5, linear, stick, exp2]");
		Assert.Equal("max 0.5, [Linear], Stick, exponent 2", Rows(page));

		Assert.Equal("Move up [Alt+Up] (It is the first step.)", (await page.MenuAsync("#stage-step-0-name"))[3]);
		await page.PressAsync("Escape");
		Assert.Equal("Move down [Alt+Down] (It is the last step.)", (await page.MenuAsync("#stage-step-3"))[4]);
		await page.ChooseInMenuAsync("Move up");
		await StoredAsync(page, "[max0.5, linear, exp2, stick]");
		await page.MenuAsync("#stage-step-1");
		await page.ChooseInMenuAsync("Remove step");
		await StoredAsync(page, "[max0.5, exp2, stick]");
		await page.MenuAsync("#stage-step-2");
		await page.ChooseInMenuAsync("Copy");
		await StoredAsync(page, "[max0.5, exp2, stick, stick]");
	}

	[Fact]
	public async Task ASharedList_IsOneRow_WithItsOwnStepsBelow()
	{
		await using var page = await OpenAsync(Chain("""{ "kind": "ref", "curve": "both" }""", Square), $$""" "both": { "kind": "chain", "name": "Both", "steps": [{{Half}}, {{Stick}}] } """);
		Assert.Equal("[Both], exponent 2", Rows(page));
		Assert.Equal("[max 0.5], Stick", Rows(page, "-step0"));
		await page.FillAsync("#sim", "100");
		Assert.Equal(["0.287", "0.082"], Values(page));
		Assert.Equal(["0.500", "0.287"], Values(page, "-step0"));

		// Each menu is for its own list.
		await page.MenuAsync("#stage-step-step0-1");
		await page.ChooseInMenuAsync("Remove step");
		await page.UntilAsync(() => page.Host.Stored("steps").Curves!["both"] is CurveDto { Name: "Both", Max: 0.5 });
		Assert.False(page.Has("#stage-steps-step0"));
		await page.MenuAsync("#stage-step-1");
		await page.ChooseInMenuAsync("Remove step");
		await StoredAsync(page, "both");
	}

	[Fact]
	public async Task AStepThatOtherRoutesShare_SaysHowManyAChangeReaches()
	{
		var document = Profile(Chain("""{ "kind": "ref", "curve": "both" }""", Half), $$""" "both": { "kind": "chain", "name": "Both", "steps": [{ "kind": "ref", "curve": "own" }, {{Stick}}] }, "own": { "kind": "curve", "name": "Own", "max": 0.9 } """);
		var other = document.Routes!.Value.Single(static route => route.Id == "chain") with { Id = "other" };
		await using var page = await EditorPage.OpenAsync(document with { Routes = document.Routes.Value.Add(((AxisRouteDto)other) with { Modifier = new CurveReferenceDto { Curve = "own" } }) });
		await page.ClickAsync("main [data-route=chain]");

		// Only this route uses the list, but another one uses the curve in it.
		Assert.False(page.Has("#stage-uses-step0"));
		Assert.Equal("Shared, used by 2 routes. Changes here apply to all of them.", page.Text("#stage-uses-step0-step0"));
		await page.ClickAsync("#stage-uses-step0-step0-show");
		Assert.True(page.Has("#stage-uses-step0-step0-list [data-use=other]"));
		await page.ClickAsync("#stage-unique-step0-step0");
		Assert.False(page.Has("#stage-uses-step0-step0"));
		await page.ClickAsync("#stage-step-1");
		Assert.False(page.Has("#stage-uses-step1"));
	}

	[Fact]
	public async Task AnOwnStep_CanBeShared()
	{
		await using var page = await OpenAsync(Chain(Stick, Half));
		Assert.False(page.Has("#stage-make-shared-step0"));
		Assert.Equal("Make unique", page.Text("#stage-unique-step0"));
		await page.ClickAsync("#stage-step-1");
		Assert.Equal("Share…", page.Text("#stage-make-shared-step1"));
		await page.ClickAsync("#stage-make-shared-step1");
		await page.FillAsync("#stage-make-shared-step1-name", "stick");
		Assert.True(page.One("#stage-make-shared-step1-ok").IsDisabled);
		await page.FillAsync("#stage-make-shared-step1-name", "Weaker");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => Stored(page) is ModifierChainDto { Steps: [CurveReferenceDto { Curve: "stick" }, CurveReferenceDto { Curve: var id }] }
		                            && page.Host.Stored("steps").Curves![id] == new CurveDto { Name = "Weaker", Max = 0.5 });
		Assert.Equal(("Stick, [Weaker]", "stage-select-step1", "Make unique"), (Rows(page), page.FocusedId, page.Text("#stage-unique-step1")));
		await page.ClickAsync("#stage-unique-step1");
		await StoredAsync(page, "[stick, max0.5]");
		await page.ClickAsync("#undo");
		await page.ClickAsync("#undo");
		await StoredAsync(page, "[stick, max0.5]");
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task ABlendOfAStep_HasItsSidesInOneLine_AndItsLeverInTheNext()
	{
		await using var page = await OpenAsync(Chain(Blend, Half));
		Assert.Equal("Blend | Normal | Precision | Remove blend", page.One("#stage-blend-step0").Parts);
		Assert.StartsWith("Lever | ", page.One("#stage-lever-line-step0").Parts, StringComparison.Ordinal);
		Assert.EndsWith("| blend 0%", page.One("#stage-lever-line-step0").Parts, StringComparison.Ordinal);
	}

	private static string[] Sliders(EditorPage page) => [..page.All(".sliders label").Select(static label => label.All("span").First().Text)];
	private const string Other = """{ "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.4 }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "y", "mode": "unsigned" } }] }""";

	[Fact]
	public async Task ABlendAsAStep_HasASliderForItsLever()
	{
		await using var page = await OpenAsync(Chain(Blend, Half));
		Assert.Equal(["Simulate input", "Simulate lever"], Sliders(page));
		await page.FillAsync("#sim", "100");
		Assert.Equal(["1.000", "0.500"], Values(page));
		await page.FillAsync("#blend-lever-0", "100");
		Assert.Equal(["0.200", "0.100"], Values(page));
		Assert.Equal(("100%", "blend 100%"), (page.Text("#blend-lever-0-text"), page.Text("#stage-share-step0")));
		// Also while another step is shown.
		await page.ClickAsync("#stage-step-1");
		await page.FillAsync("#blend-lever-0", "50");
		Assert.Equal(["0.600", "0.300"], Values(page));
	}

	[Fact]
	public async Task StepsInsideASideOfABlend_AreMixedWithTheSlider_AndEachLeverHasOne()
	{
		await using var page = await OpenAsync($$"""{ "kind": "blended", "normal": {{Chain(Half, Other)}}, "precision": { "kind": "curve", "max": 0.2 }, "factors": [{{Lever}}] }""");
		Assert.Equal(["Simulate input", "Simulate Brake lever", "Simulate Y"], Sliders(page));
		await page.FillAsync("#sim", "100");
		await page.FillAsync("#blend-lever-1", "0");
		Assert.Equal("0.500", page.All("#stages .m")[3].Text);
		await page.FillAsync("#blend-lever-1", "100");
		Assert.Equal(["0.500", "0.200"], Values(page, "-normal"));
		await page.FillAsync("#blend-lever-0", "50");
		Assert.Equal(("0.200", "blend 50%"), (page.All("#stages .m")[3].Text, page.Text("#stage-share")));
	}

	[Fact]
	public async Task ABlendInASharedList_HasASlider_AndItsLeverIsSaidWhileTheProfileRuns()
	{
		await using var page = await OpenAsync("""{ "kind": "ref", "curve": "both" }""", $$""" "both": { "kind": "chain", "name": "Both", "steps": [{{Half}}, {{Blend}}] } """);
		Assert.Equal(["Simulate input", "Simulate lever"], Sliders(page));

		var (live, run) = await RunAsync(Chain(Half, Blend));
		await using var _ = live;
		run.SetSteps("chain", LiveRun.Axis(1.0, 0.5), new(1.0, 0.5, null), new(0.5, 0.5, 0.0));
		await live.UntilAsync(() => !live.Has("#blend-lever-0") && run.Asked[^1].Controls);
		run.Move("left", Axis.Slider1, 0.5);
		await live.UntilAsync(() => live.Has("#blend-lever-live-0") && live.One("#blend-lever-live-0").Parts == "Lever | 75% pulled");
	}

	[Fact]
	public async Task ABlendInAList_HasTheSameNameEverywhere()
	{
		await using var page = await OpenAsync(Chain(Stick, Blend));
		Assert.Equal("Stick, then Linear + max 0.2", page.All("#curve-select option").Single(static option => option["value"] == "own").Text);
		Assert.StartsWith("Stick, then Linear + max 0.2. ", page.One("#curve-select")["title"], StringComparison.Ordinal);
		Assert.EndsWith("Linear + max 0.2", Rows(page), StringComparison.Ordinal);
		Assert.Contains("Stick, then Linear + max 0.2", page.One("main [data-route=chain]").Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheSelects_SayTheWholeNameInTheirTooltip()
	{
		await using var page = await OpenAsync(Chain(Stick, Half, Square));
		Assert.StartsWith("Stick, then 2 more. The modifier", page.One("#curve-select")["title"], StringComparison.Ordinal);
		Assert.StartsWith("Stick. What happens", page.One("#stage-select-step0")["title"], StringComparison.Ordinal);
	}

	private static string Lists(EditorPage page) => string.Join(" / ", page.All(".mod-steps").Select(list => Rows(page, list.Id!["stage-steps".Length..])));

	/// <summary>Takes a step of one of the lists shown to a place in another one, and says what the note beside the pointer said. The lists are counted from the top.</summary>
	private static async Task<string?> DragAsync(EditorPage page, (int List, int Step) from, (int List, int Place) to, bool isCopy = false, bool isDropped = true)
	{
		var grip = $"#{page.All(".mod-steps")[from.List].All(".mod-grip").ElementAt(from.Step).Id}";
		await page.PointerAsync(grip, "down", At(from.List, from.Step) + 5.0);
		await PlaceAsync();
		await page.PointerAsync(grip, "move", At(from.List, from.Step) + 15.0, isCopy);
		// The note is an element of its own.
		await PlaceAsync();
		await page.PointerAsync(grip, "move", At(to.List, to.Place), isCopy);
		var note = page.Has("#step-ghost") ? page.Text("#step-ghost") : null;
		if (isDropped)
		{
			await page.PointerAsync(grip, "up", At(to.List, to.Place), isCopy);
			Assert.False(page.Has("#step-ghost"));
		}

		return note;

		static double At(int list, int place) => list * 500.0 + place * 20.0;

		async Task PlaceAsync()
		{
			foreach (var (number, list) in page.All(".mod-steps").Index())
			{
				var rows = list.All(".mod-step").ToArray();
				await page.PlaceAsync($"#{list.Id}", At(number, 0), rows.Length * 20.0);
				foreach (var (index, row) in rows.Index())
				{
					await page.PlaceAsync($"#{row.Id}", At(number, index), 20.0);
				}
			}
		}
	}

	private static string Around(params string[] steps) => $$"""{ "kind": "blended", "normal": {{Chain(steps)}}, "precision": { "kind": "curve", "max": 0.2 }, "factors": [{{Lever}}] }""";

	[Fact]
	public async Task AStep_IsDraggedWithinItsList()
	{
		await using var page = await OpenAsync(Chain(Stick, Half, Square));
		Assert.Equal("Move: Stick", await DragAsync(page, (0, 0), (0, 3)));
		await StoredAsync(page, "[max0.5, exp2, stick]");
		Assert.EndsWith("[Stick]", Rows(page), StringComparison.Ordinal);
		Assert.StartsWith("Drag to reorder. Hold", page.One(".mod-grip")["title"], StringComparison.Ordinal);
	}

	[Fact]
	public async Task AStep_IsDraggedToTheListInsideAnother_AndBack()
	{
		await using var page = await OpenAsync(Chain(Stick, Around(Half, Square), Half));
		await page.ClickAsync("#stage-step-1");
		Assert.Equal(2, page.All(".mod-steps").Count());
		Assert.StartsWith("Drag to reorder, or to the other list.", page.One(".mod-grip")["title"], StringComparison.Ordinal);

		// In, from before the step that the other list is in.
		Assert.Equal("Move: Stick", await DragAsync(page, (0, 0), (1, 1)));
		await StoredAsync(page, "[[max0.5, stick, exp2] + max0.2, max0.5]");
		Assert.Equal(2, page.All(".mod-steps").Count());
		Assert.Equal("[Stick]", Lists(page).Split(" / ")[1].Split(", ")[1]);

		// Out, to the start.
		await DragAsync(page, (1, 2), (0, 0));
		await StoredAsync(page, "[exp2, [max0.5, stick] + max0.2, max0.5]");
		Assert.StartsWith("[", Lists(page), StringComparison.Ordinal);

		// Each is one step of undo.
		await page.ClickAsync("#undo");
		await StoredAsync(page, "[[max0.5, stick, exp2] + max0.2, max0.5]");
		await page.ClickAsync("#undo");
		await StoredAsync(page, "[stick, [max0.5, exp2] + max0.2, max0.5]");
	}

	[Fact]
	public async Task AStepDraggedWithCtrl_StaysInItsListToo()
	{
		await using var page = await OpenAsync(Chain(Around(Half, Square), Stick));
		Assert.Equal("Copy: Stick", await DragAsync(page, (0, 1), (1, 2), isCopy: true));
		await StoredAsync(page, "[[max0.5, exp2, stick] + max0.2, stick]");
	}

	[Fact]
	public async Task WithOneStepLeft_ItTakesThePlaceOfItsList()
	{
		// The inner one.
		await using var inner = await OpenAsync(Chain(Around(Half, Square), Stick));
		await DragAsync(inner, (1, 0), (0, 2));
		await StoredAsync(inner, "[exp2 + max0.2, stick, max0.5]");
		Assert.Single(inner.All(".mod-steps"));

		// The outer one: what is left is the blend, with its list still shown.
		await using var outer = await OpenAsync(Chain(Stick, Around(Half, Square)));
		await outer.ClickAsync("#stage-step-1");
		await DragAsync(outer, (0, 0), (1, 0));
		await StoredAsync(outer, "[stick, max0.5, exp2] + max0.2");
		Assert.Single(outer.All(".mod-steps"));
		Assert.StartsWith("[Stick], ", Lists(outer), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AStep_IsNotDraggedIntoItself_NorASharedOneIntoWhatItUses()
	{
		await using var page = await OpenAsync(Chain(Around(Half, Square), Stick));
		Assert.Equal("Can’t go into itself", await DragAsync(page, (0, 0), (1, 1)));
		await page.PassAsync(200);
		Assert.Equal("[[max0.5, exp2] + max0.2, stick]", Text(Stored(page)));

		// The list shown inside is the shared one that the other step uses.
		await using var shared = await OpenAsync("""{ "kind": "chain", "steps": [{ "kind": "ref", "curve": "both" }, { "kind": "ref", "curve": "both" }, { "kind": "curve", "max": 0.4 }] }""",
			$$""" "both": { "kind": "chain", "name": "Both", "steps": [{{Half}}, {{Square}}] } """);
		Assert.Equal(2, shared.All(".mod-steps").Count());
		Assert.Equal("Can’t go into a list that it uses", await DragAsync(shared, (0, 1), (1, 1)));
		await shared.PassAsync(200);
		Assert.Equal("[both, both, max0.4]", Text(Stored(shared)));

		// Another one goes there, for everything that uses the list.
		await DragAsync(shared, (0, 2), (1, 1));
		await shared.UntilAsync(() => Text(shared.Host.Stored("steps").Curves!["both"]) == "[max0.5, max0.4, exp2]");
		Assert.Equal("[both, both]", Text(Stored(shared)));
	}

	[Fact]
	public async Task TheMenu_MovesAStepToTheOtherList()
	{
		await using var page = await OpenAsync(Chain(Stick, Around(Half, Square), Half));
		Assert.DoesNotContain(await page.MenuAsync("#stage-step-0"), static entry => entry.Contains("list", StringComparison.Ordinal));
		await page.PressAsync("Escape");
		await page.ClickAsync("#stage-step-1");

		// The selected step is the one that the list is in.
		Assert.Contains("Move to the list below (It can’t go into itself.)", await page.MenuAsync("#stage-step-1"));
		await page.PressAsync("Escape");

		// Another one doesn't get selected, or the list would be gone.
		var entries = await page.MenuAsync("#stage-step-0");
		Assert.Equal("Move to the list below", entries[5]);
		Assert.Equal("Move up [Alt+Up] (It is the first step.)", entries[3]);
		Assert.Equal((2, true), (page.All(".mod-steps").Count(), page.One("#stage-step-0").HasClass("asked")));
		await page.ChooseInMenuAsync("Move to the list below");
		await StoredAsync(page, "[[max0.5, stick, exp2] + max0.2, max0.5]");
		Assert.Equal("max 0.5, [Stick], exponent 2", Lists(page).Split(" / ")[1]);
		Assert.Equal(GripOfSelected(page, 1), page.FocusedId);

		// Up it is right after the step that it was in.
		var inner = page.All(".mod-steps")[1].Id!["stage-steps".Length..];
		entries = await page.MenuAsync($"#stage-step{inner}-2");
		Assert.Contains("Move to the list above", entries);
		Assert.DoesNotContain("Move to the list below", entries);
		await page.ChooseInMenuAsync("Move to the list above");
		await StoredAsync(page, "[[max0.5, stick] + max0.2, exp2, max0.5]");
		Assert.Equal("2 steps + max 0.2, [exponent 2], max 0.5", Lists(page));
		Assert.Equal(GripOfSelected(page, 0), page.FocusedId);

		await page.ClickAsync("#undo");
		await StoredAsync(page, "[[max0.5, stick, exp2] + max0.2, max0.5]");
		await page.ClickAsync("#undo");
		await StoredAsync(page, "[stick, [max0.5, exp2] + max0.2, max0.5]");
	}

	private static string? GripOfSelected(EditorPage page, int list) => page.All(".mod-steps")[list].All(".mod-step").Single(static row => row.HasClass("on")).One(".mod-grip").Id;

	[Fact]
	public async Task TheFocus_GoesWithAStep_AlsoWhereItsListIsGoneThen()
	{
		await using var down = await OpenAsync(Chain(Stick, Around(Half, Square)));
		await down.ClickAsync("#stage-step-1");
		await down.MenuAsync("#stage-step-0");
		await down.ChooseInMenuAsync("Move to the list below");
		await StoredAsync(down, "[max0.5, stick, exp2] + max0.2");
		Assert.Equal("max 0.5, [Stick], exponent 2", Lists(down));
		Assert.Equal(GripOfSelected(down, 0), down.FocusedId);

		await using var up = await OpenAsync(Chain(Around(Half, Square), Stick));
		await up.MenuAsync($"#{up.All(".mod-steps")[1].All(".mod-step").ElementAt(0).Id}");
		await up.ChooseInMenuAsync("Move to the list above");
		await StoredAsync(up, "[exp2 + max0.2, max0.5, stick]");
		Assert.Equal(GripOfSelected(up, 0), up.FocusedId);
	}

	[Fact]
	public async Task TheMenu_OfAStepThatIsNotSelected_IsAboutThatOne()
	{
		await using var page = await OpenAsync(Chain(Stick, Around(Half, Square), Half));
		await page.ClickAsync("#stage-step-1");
		await page.MenuAsync("#stage-step-2");
		await page.ChooseInMenuAsync("Remove step");
		await StoredAsync(page, "[stick, [max0.5, exp2] + max0.2]");
		await page.MenuAsync("#stage-step-0");
		await page.ChooseInMenuAsync("Copy");
		await StoredAsync(page, "[stick, stick, [max0.5, exp2] + max0.2]");
	}

	[Theory]
	[InlineData(0, "[[max0.5, exp2] + max0.2, max0.5]", "[2 steps + max 0.2], max 0.5 / max 0.5, [exponent 2]")]
	[InlineData(2, "[stick, [max0.5, exp2] + max0.2]", "Stick, [2 steps + max 0.2] / max 0.5, [exponent 2]")]
	public async Task RemovingAnotherStep_LeavesTheSelectedOneAndItsListOpen(int step, string stored, string lists)
	{
		foreach (var isMenu in new[] { true, false })
		{
			await using var page = await OpenAsync(Chain(Stick, Around(Half, Square), Half));
			await page.ClickAsync("#stage-step-1");
			await page.ClickAsync($"#{page.All(".mod-steps")[1].All(".mod-step").ElementAt(1).Id}");
			var before = Lists(page);

			await page.MenuAsync($"#stage-step-{step}");
			await page.PressAsync("Escape");
			Assert.Equal(before, Lists(page));

			if (isMenu)
			{
				await page.MenuAsync($"#stage-step-{step}");
				await page.ChooseInMenuAsync("Remove step");
			}
			else
			{
				await page.ClickAsync($"#stage-step-{step}-remove");
			}

			await StoredAsync(page, stored);
			Assert.Equal(lists, Lists(page));
		}
	}

	[Fact]
	public async Task ASideOfABlendThatIsAStep_IsSetOffOnce()
	{
		await using var page = await OpenAsync(Chain(Around(Half, Square), Stick));
		Assert.Equal(1, page.All(".blend-inside").Count(static around => around.All(".mod-steps").Any()));
	}

	[Fact]
	public async Task ADragGivenUp_ChangesNothing()
	{
		await using var page = await OpenAsync(Chain(Around(Half, Square), Stick));
		Assert.Equal("Move: Stick", await DragAsync(page, (0, 1), (1, 1), isDropped: false));
		await page.FocusAsync("#stage-step-1-grip");
		await page.PressAsync("Escape");
		Assert.False(page.Has("#step-ghost"));
		await page.PointerAsync("#stage-step-1-grip", "up", 520.0);
		await page.PassAsync(200);
		Assert.Equal("[[max0.5, exp2] + max0.2, stick]", Text(Stored(page)));
	}

	[Fact]
	public async Task ASideOfABlend_CanHaveSeveral()
	{
		await using var page = await OpenAsync(Blend);
		await page.ClickAsync("#tab-precision");
		await page.ClickAsync("#add-side-step");
		await PickAsync(page, "Curve");
		await StoredAsync(page, "linear + [max0.2, linear]");
		Assert.True(page.One("#stage-tab-precision").HasClass("on"));
		Assert.Equal("max 0.2, [Linear]", Rows(page, "-precision"));
		await page.ClickAsync("#stage-tab-normal");
		await page.ClickAsync("#stage-add-step-normal");
		await PickAsync(page, "Curve");
		await StoredAsync(page, "[linear, linear] + [max0.2, linear]");
		Assert.Contains("2 steps + 2 steps", page.One("main [data-route=chain]").Text, StringComparison.Ordinal);
	}

	/// <summary>A straight line doesn't stay in front of another kind, so that is no list yet.</summary>
	[Fact]
	public async Task WithoutAModifier_TheStepTakesThePlaceOfTheLine()
	{
		await using var page = await OpenAsync("""{ "kind": "curve" }""");
		await page.ClickAsync("#add-step");
		await PickAsync(page, "Smoothing");
		await page.UntilAsync(() => Stored(page) is SmoothingDto);
		Assert.Equal("add-step", page.FocusedId);

		await page.ClickAsync("#add-step");
		await PickAsync(page, "Stick");
		await page.UntilAsync(() => Stored(page) is ModifierChainDto { Steps: [SmoothingDto, CurveReferenceDto { Curve: "stick" }] });
		await page.ClickAsync("#stage-step-add");
		await PickAsync(page, "Only while");
		await page.ClickAsync(page.All(".pick-row").First());
		await page.UntilAsync(() => Stored(page) is ModifierChainDto { Steps: [SmoothingDto, CurveReferenceDto, WhenPressedDto { NotPressed: null }] });
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Stored(page) is ModifierChainDto { Steps.Length: 2 });
	}

	[Fact]
	public async Task TheSearch_AddsSmoothingToTheSelectedRoute()
	{
		await using var page = await OpenAsync(Stick);
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("add smoothing");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Stored(page) is ModifierChainDto { Steps: [CurveReferenceDto { Curve: "stick" }, SmoothingDto] });
	}

	[Fact]
	public async Task WhatIsToCheck_StandsBelowTheStep()
	{
		await using var page = await OpenAsync(Chain(Half, Lever));
		await page.UntilAsync(() => page.Has("#stage-step-1-problem"));
		Assert.Equal("The steps before this one have no effect.", page.Text("#stage-step-1-problem"));
		Assert.False(page.One("#stage-step-1-name").Has("aria-invalid"));
	}

	[Fact]
	public async Task AStepWithAnError_IsRed()
	{
		await using var page = await OpenAsync(Chain(Half, """{ "kind": "curve", "exponent": 0 }"""));
		await page.UntilAsync(() => page.Has("#stage-step-1-problem"));
		Assert.Equal((false, true), (page.One("#stage-step-0-name").Has("aria-invalid"), page.One("#stage-step-1-name").Has("aria-invalid")));
	}

	private static async Task<(EditorPage Page, LiveRun Run)> RunAsync(string modifier, bool isOld = false)
	{
		var host = new EditorHost(Profile(modifier)) { IsRunning = true };
		var run = new LiveRun(host) { IsOldLibrary = isOld };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=chain]");
		await page.UntilAsync(() => run.Asked.Count > 0 && page.Has("#live-mode"));
		return (page, run);
	}

	private static Task ShowsAsync(EditorPage page, params string[] values) => page.UntilAsync(() => Values(page).SequenceEqual(values), $"the values are {string.Join(' ', values)}");

	[Fact]
	public async Task LiveValues_AreTheReportedOnes_OrThoseThatPlainCurvesMakeOfThem()
	{
		var (page, run) = await RunAsync(Chain(Half, Blend, Stick));
		await using var _ = page;
		// What the blend gives is made up, so that it can't come from the page.
		run.SetSteps("chain", LiveRun.Axis(1.0, 0.2), new(1.0, 0.5, null), new(0.5, 0.4, 0.25), new(0.4, 0.2, null));
		await ShowsAsync(page, "0.500", "0.400", "0.200");
		Assert.Equal((Now, Now), (Tip(page, 0), Tip(page, 1)));
		await page.ClickAsync("#stage-step-1");
		Assert.Contains("25%", page.Text("#stage-share-step1"), StringComparison.Ordinal);

		// A change after the blend: worked out from what the blend gives.
		await page.ClickAsync("#stage-step-2");
		await page.ClickAsync("#stage-unique-step2");
		await page.EnterAsync("#p-exponent-step2", "2");
		await ShowsAsync(page, "0.500", "0.400", "0.160");
		Assert.Equal(Now, Tip(page, 2));

		// A change before it: nobody knows what the blend makes of that.
		await page.ClickAsync("#stage-step-0");
		await page.EnterAsync("#p-max-step0", "0.6");
		await ShowsAsync(page, "0.600", "–", "–");
		Assert.Equal("The changes aren’t applied yet. Apply to see this value.", Tip(page, 1));
		await page.ClickAsync("#steps-tab-all");
		Assert.False(page.Has("#dot"));
		Assert.StartsWith("M12 ", page.One("#steps-path")["d"], StringComparison.Ordinal);
		await page.ClickAsync("#stage-step-1");
		Assert.Contains("–", page.Text("#stage-share-step1"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheCurveOfAllSteps_FollowsTheLever()
	{
		var (page, run) = await RunAsync(Chain(Half, Blend));
		await using var _ = page;
		run.SetSteps("chain", LiveRun.Axis(1.0, 0.5), new(1.0, 0.5, null), new(0.5, 0.5, 0.0));
		await page.ClickAsync("#steps-tab-all");
		await page.UntilAsync(() => run.Asked[^1].Controls);
		run.Move("left", Axis.Slider1, -1.0);
		await page.UntilAsync(() => page.One("#steps-path")["d"]!.EndsWith("L376 73", StringComparison.Ordinal));
		run.Move("left", Axis.Slider1, 1.0);
		await page.UntilAsync(() => page.One("#steps-path")["d"]!.EndsWith("L376 121.8", StringComparison.Ordinal));
	}

	[Fact]
	public async Task AnOlderLibrary_ReportsOnlyTheResult()
	{
		var (page, run) = await RunAsync(Chain(Blend, Half), isOld: true);
		await using var _ = page;
		run.SetSteps("chain", LiveRun.Axis(1.0, 0.4));
		await ShowsAsync(page, "–", "0.400");
		Assert.Equal("The profile runs with an older version of the library, which doesn’t report the values of single steps.", Tip(page, 0));
	}

	[Fact]
	public async Task WhileTheLiveModeDoesNotUseTheRoute_ItsInputStillMoves()
	{
		var (page, run) = await RunAsync(Chain(Half, Blend, Square));
		await using var _ = page;
		run.SetSteps("chain", LiveRun.Axis(1.0, isActive: false));
		await ShowsAsync(page, "0.500", "0.500", "0.250");
		Assert.Equal("What would come out of this step now. The live mode doesn’t use this route.", Tip(page, 1));
	}

	[Fact]
	public async Task InsideABlend_OnlyPlainCurvesHaveLiveValues()
	{
		var (page, run) = await RunAsync($$"""{ "kind": "blended", "normal": {{Chain(Half, Blend)}}, "precision": { "kind": "curve" }, "factors": [{{Lever}}] }""");
		await using var _ = page;
		run.Set("chain", LiveRun.Axis(1.0, 0.4));
		await page.UntilAsync(() => Values(page, "-normal").SequenceEqual(["0.500", "–"]));
		Assert.Equal("The running profile doesn’t report the values of these steps.", Tip(page, 1, "-normal"));
	}

	[Fact]
	public async Task CodeThatThePageCanNotRun_HasNoSimulatedValue()
	{
		await using var page = await OpenAsync(Chain(Half, """{ "kind": "custom", "type": "Own.Thing", "values": {} }""", Square));
		await page.FillAsync("#sim", "100");
		Assert.Equal(["0.500", "–", "–"], Values(page));
		Assert.Equal("The page can’t run C# code. Start the profile to see this value.", Tip(page, 1));
		Assert.Equal("A step before this one has C# code, which the page can’t run. Start the profile to see this value.", Tip(page, 2));
		await page.ClickAsync("#steps-tab-all");
		Assert.False(page.Has("#dot"));
	}

	[Fact]
	public async Task TwoWindows_ThatChangeTheSteps_AskWhichOnesCount()
	{
		await using var windows = await TwoWindows.OpenAsync(new(Profile(Chain(Half, Stick))));
		var (here, there) = windows;
		await windows.DoAsync(static page => page.ClickAsync("main [data-route=chain]"));
		await there.EnterAsync("#p-max-step0", "0.4");
		await here.EnterAsync("#p-max-step0", "0.3");
		await windows.UntilAsync(() => here.Has("#conflict-bar") || there.Has("#conflict-bar"));
		var (mine, other) = here.Has("#conflict-bar") ? (here, there) : (there, here);
		await mine.ClickAsync("#conflict-show");
		Assert.Contains("step 1", mine.One("#conflict-0").Parent!.Text, StringComparison.OrdinalIgnoreCase);
		await mine.ClickAsync("#conflict-0");
		await windows.UntilAsync(() => !mine.Has("#conflict-bar") && mine.One("#p-max-step0").Value == other.One("#p-max-step0").Value);
	}
}