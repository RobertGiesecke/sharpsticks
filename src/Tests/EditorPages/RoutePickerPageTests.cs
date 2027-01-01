using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Routes, blends, steps, zones and the buttons of modes that are made and changed with the picker, by typing a few letters and Enter.</summary>
public sealed class RoutePickerPageTests
{
	private static readonly ProfileDocument _Routes = Change("Routes", more: string.Join(',',
		AxisRoute("landing-gimbal", "pedals", "z", "rx", "landing"),
		"""
		{ "kind": "macro", "id": "steps", "layer": "landing", "source": { "kind": "button", "device": "left", "button": 9 }, "onPress": [], "onRelease": [] },
		{ "kind": "zones", "id": "zones", "layer": "landing", "source": { "kind": "axis", "device": "pedals", "axis": "slider2" }, "zones": [
		  { "id": "z1", "min": 0.2, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 90 } }] }
		"""));

	private static async Task<EditorPage> OpenAsync(string mode, string? route = null)
	{
		var page = await EditorPage.OpenAsync(_Routes);
		await page.ClickAsync($"[data-mode={mode}]");
		if (route is not null)
		{
			await page.ClickAsync($"main [data-route={route}]");
		}

		return page;
	}

	private static async Task AnswerAsync(EditorPage page, params string[] answers)
	{
		foreach (var answer in answers)
		{
			Assert.True(page.Has("#picker"), $"No picker is open for “{answer}”.");
			await page.FillAsync("#picker-text", answer);
			await page.PressAsync("Enter");
		}
	}

	private static async Task AskAsync(EditorPage page, string opener, params string[] answers)
	{
		await page.ClickAsync(opener);
		await AnswerAsync(page, answers);
		Assert.False(page.Has("#picker"), page.Has("#picker") ? page.One("#picker").Parts : null);
	}

	/// <summary>Undo brings back what was there before, in one step, and Redo what is there now.</summary>
	private static async Task IsOneStepAsync(EditorPage page, Func<string> state, string before)
	{
		var after = state();
		Assert.NotEqual(before, after);
		await page.ClickAsync("#undo");
		Assert.Equal(before, state());
		await page.ClickAsync("#redo");
		Assert.Equal(after, state());
	}

	private static void HasNoProblems(EditorPage page) => Assert.False(page.Has("#to-fix"), page.Has("#to-fix") ? page.Text("#to-fix") : null);
	private static string Routes(EditorPage page) => string.Join('\n', page.All("#routes-scroll .rt-row").Select(static row => row.Text));
	private static string Selected(EditorPage page) => Assert.Single(page.All("#routes-scroll .rt-row.on")).Text;
	private static string Ends(EditorPage page) => $"{page.Text("#origin-in")} → {page.Text("#origin-out")}";

	[Fact]
	public async Task ThePicker_MovesAroundWithTheArrows_FindsLettersWithGaps_AndEscapeGivesTheFocusBack()
	{
		await using var page = await OpenAsync("main");
		await page.ClickAsync("#route-add");
		Assert.Equal("picker-text", page.FocusedId);

		// The expression is the first line, but not the one that is chosen by itself.
		Assert.Equal("true", page.All("#picker .pick-row")[1]["aria-selected"]);
		await page.PressAsync("ArrowUp");
		Assert.Equal("true", page.All("#picker .pick-row")[0]["aria-selected"]);
		await page.PressAsync("ArrowUp");
		Assert.Equal("true", page.All("#picker .pick-row")[^1]["aria-selected"]);
		await page.PressAsync("ArrowDown");
		Assert.Equal("true", page.All("#picker .pick-row")[0]["aria-selected"]);

		await page.TypeAsync("trgr");
		Assert.Equal("Trigger", page.Text("#pick-row-1 .nm"));
		Assert.Equal("Trgr", string.Concat(page.All("#pick-row-1 mark").Select(static mark => mark.Text)));
		// Then it can only be an expression, and something may have that name.
		await page.FillAsync("#picker-text", "zzzz");
		Assert.False(page.Has("#picker-none"));
		Assert.Equal(ProfileEditor.PickerExpressions.CustomText, page.Text("#picker .pick-row.on .nm"));
		Assert.Contains("zzzz", page.Text("#pick-list"), StringComparison.Ordinal);
		await page.FillAsync("#picker-text", "zzzz and");
		Assert.DoesNotContain("zzzz", page.Text("#pick-list"), StringComparison.Ordinal);

		await page.PressAsync("Escape");
		Assert.False(page.Has("#picker"));
		Assert.Equal("route-add", page.FocusedId);
	}

	[Fact]
	public async Task Escape_OnTheSecondPage_AddsNothing()
	{
		await using var page = await OpenAsync("main");
		await page.ClickAsync("#route-add");
		await AnswerAsync(page, "Trigger");
		Assert.True(page.Has("#picker"));

		await page.PressAsync("Escape");

		Assert.False(page.Has("#picker"));
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Theory]
	[InlineData("Left trigger", "Fire 2", "button")]
	[InlineData("Pinky", "wheel up", "button")]
	[InlineData("Second stage", "New macro", "macro")]
	[InlineData("Left toe", "Gimbal Y", "axis")]
	[InlineData("Left toe", "mouse x", "axisToMouse")]
	[InlineData("Left toe", "scroll side", "axisToScroll")]
	[InlineData("Left toe", "Center view", "zones")]
	public async Task ANewRoute_GetsTheKindOfItsEnds_AndIsSelectedAndOneStep(string input, string output, string kind)
	{
		await using var page = await OpenAsync("landing");
		var before = Routes(page);
		string[] known = [.._Routes.Routes!.Value.Select(static route => route.Id)];

		await AskAsync(page, "#route-add", input, output);

		Assert.Contains(input, Selected(page), StringComparison.Ordinal);
		HasNoProblems(page);
		await IsOneStepAsync(page, () => Routes(page), before);
		await page.UntilAsync(() => page.Host.Stored("routes").Routes!.Value.Length > known.Length);
		var stored = ProfileJson.Write(page.Host.Stored("routes") with { Routes = [page.Host.Stored("routes").Routes!.Value.Single(route => !known.Contains(route.Id))] });
		Assert.Contains($"\"kind\": \"{kind}\"", stored, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ANewInputWithItsName_AndItsRoute_AreOneStep()
	{
		await using var page = await OpenAsync("gimbals-fine");
		var before = Routes(page);

		await page.ClickAsync("#route-add");
		await page.TypeAsync("Radio");
		await page.ClickAsync(page.All("#pick-list .pick-row").First(static row => row.Text.Contains("New input", StringComparison.Ordinal)));
		await AnswerAsync(page, "left 7", "button 95");

		Assert.Contains("Radio", Selected(page), StringComparison.Ordinal);
		HasNoProblems(page);
		await IsOneStepAsync(page, () => Routes(page), before);
	}

	[Fact]
	public async Task TheEndsOfAButton_CanBeOthers_AndTheFocusStays()
	{
		await using var page = await OpenAsync("landing", "landing-fire");

		var before = Ends(page);
		await AskAsync(page, "#origin-in", "Gimbal button");
		Assert.Contains("Button 2", page.Text("#origin-in"), StringComparison.Ordinal);
		Assert.Equal("origin-in", page.FocusedId);
		await IsOneStepAsync(page, () => Ends(page), before);

		before = Ends(page);
		await AskAsync(page, "#origin-out", "space");
		Assert.Contains("Space", page.Text("#origin-out"), StringComparison.Ordinal);
		await IsOneStepAsync(page, () => Ends(page), before);

		before = Ends(page);
		await AskAsync(page, "#origin-out", "New macro");
		Assert.Contains("Space", page.Text("#macro-press"), StringComparison.Ordinal);
		HasNoProblems(page);
		await page.ClickAsync("#undo");
		Assert.Equal(before, Ends(page));
		Assert.False(page.Has("#macro-press"));
	}

	[Theory]
	[InlineData("Fire 2", "#zone-strip")]
	[InlineData("mouse y", "#p-sensitivity")]
	public async Task AnAxis_BecomesWhatItsOutputNeeds(string output, string shown)
	{
		await using var page = await OpenAsync("landing", "landing-gimbal");
		Assert.False(page.Has(shown));

		await AskAsync(page, "#origin-out", output);

		Assert.True(page.Has(shown));
		HasNoProblems(page);
		await page.ClickAsync("#undo");
		Assert.False(page.Has(shown));
	}

	[Fact]
	public async Task AnAxis_CanGetAnotherInput_AndAnOutputThatIsInUseIsAProblem()
	{
		await using var page = await OpenAsync("landing", "landing-gimbal");

		await AskAsync(page, "#origin-in", "Left toe");
		Assert.Equal("Pedals, Slider 1", page.Text("#origin-in"));
		HasNoProblems(page);

		await AskAsync(page, "#origin-out", "Wheel brake");
		Assert.Equal("1 to fix", page.Text("#to-fix"));
		Assert.True(page.Has(".rt-row.on .rt-note"));
	}

	[Fact]
	public async Task ABlend_IsMadeWithALeverAndACurve_AndIsOneStep()
	{
		await using var page = await OpenAsync("landing", "landing-gimbal");

		Assert.Equal("Blend…", page.Text("#add-blend"));
		await AskAsync(page, "#add-blend", "Brake lever", "Precision");
		Assert.True(page.Has("#tab-precision"));
		Assert.Contains("Brake lever", page.Text("#blend-lever"), StringComparison.Ordinal);
		HasNoProblems(page);

		var before = page.Text("#blend-lever");
		await AskAsync(page, "#blend-lever", "Left toe");
		await IsOneStepAsync(page, () => page.Text("#blend-lever"), before);
		HasNoProblems(page);

		await page.ClickAsync("#remove-blend");
		Assert.False(page.Has("#tab-precision"));
		HasNoProblems(page);
		await page.ClickAsync("#undo");
		Assert.True(page.Has("#tab-precision"));

		await page.ClickAsync("#undo");
		await page.ClickAsync("#undo");
		Assert.False(page.Has("#tab-precision"));
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task ABlend_CanGetANewCurveWithAName()
	{
		await using var page = await OpenAsync("landing", "landing-gimbal");

		await AskAsync(page, "#add-blend", "Brake lever", "Zoomed in");

		await page.ClickAsync("#tab-precision");
		Assert.Contains(page.All("#side-select option"), static option => option.Text.StartsWith("Zoomed in", StringComparison.Ordinal));
		HasNoProblems(page);
	}

	[Fact]
	public async Task TheStepsOfAMacro_AreAddedChangedAndMovedToTheOtherList()
	{
		await using var page = await OpenAsync("landing", "steps");

		await AskAsync(page, "#macro-press-add", "Fire 2");
		await AskAsync(page, "#macro-press-add", "Wait", "120");
		Assert.Contains("Fire 2", page.Text("#macro-press-0"), StringComparison.Ordinal);
		Assert.Contains("120", page.Text("#macro-press-1"), StringComparison.Ordinal);

		await page.FocusAsync("#macro-press-1-grip");
		await page.PressAsync("Alt+ArrowUp");
		Assert.Equal("macro-press-0-grip", page.FocusedId);
		Assert.Contains("120", page.Text("#macro-press-0"), StringComparison.Ordinal);

		await page.PressAsync("Alt+ArrowDown", "Alt+ArrowDown");
		Assert.False(page.Has("#macro-press-1"));
		Assert.Contains("120", page.Text("#macro-release-0"), StringComparison.Ordinal);

		await AskAsync(page, "#macro-release-0-what", "200");
		Assert.Contains("200", page.Text("#macro-release-0"), StringComparison.Ordinal);
		HasNoProblems(page);
	}

	[Fact]
	public async Task Zones_AreAddedChangedAndRemoved()
	{
		await using var page = await OpenAsync("landing", "zones");

		await page.EnterAsync("#zones-count", "2");
		await AskAsync(page, "#zone-1-output", "Fire 2");
		Assert.Equal(2, page.All(".zone").Count);
		HasNoProblems(page);

		await page.EnterAsync("#zone-0-from", "0.6");
		await page.ChooseAsync("#zone-1-how", page.All("#zone-1-how option").Single(static option => option["value"] == "pulse").Text);
		await AskAsync(page, "#zone-1-output", "space");
		HasNoProblems(page);

		await page.ClickAsync(".zone [aria-label='Remove zone']");
		Assert.Single(page.All(".zone"));
		await page.ClickAsync("#undo");
		Assert.Equal(2, page.All(".zone").Count);
	}

	[Fact]
	public async Task TheButtonOfAMode_CanBeAnotherOneOrNone()
	{
		await using var page = await OpenAsync("gimbals-fine");
		string Buttons() => string.Join(", ", page.All("[id^=mode-button-]").Select(static button => button.Text));

		var before = Buttons();
		await AskAsync(page, "#mode-button-0", "Left trigger");
		Assert.Equal("Left trigger", Buttons());
		HasNoProblems(page);
		await IsOneStepAsync(page, Buttons, before);

		await page.ClickAsync("[aria-label='Remove button']");
		Assert.Equal("Choose…", Buttons());
		await IsOneStepAsync(page, Buttons, "Left trigger");

		await AskAsync(page, "#mode-button-0", "Second stage");
		Assert.Equal("Second stage", Buttons());
		HasNoProblems(page);

		await page.ClickAsync("[data-mode=landing]");
		await AskAsync(page, "#mode-button-0", "Left trigger");
		Assert.Equal("Left trigger", Buttons());
		HasNoProblems(page);
	}

	[Theory]
	[InlineData("enter", "Fire 2", "Fire 2")]
	[InlineData("enter", "Wait", "75", "75")]
	[InlineData("enter", "Enter a mode", "Landing", "Landing")]
	[InlineData("leave", "Leave a mode", "Landing", "Landing")]
	[InlineData("leave", "wheel down", "Down")]
	public async Task AStepOfAMode_IsAdded(string list, params string[] answersAndStep)
	{
		await using var page = await OpenAsync("gimbals");
		string Steps() => string.Join('\n', page.All("#mode-enter .mode-step, #mode-leave .mode-step").Select(static step => step.Text));

		await AskAsync(page, $"#mode-{list}-add", answersAndStep[..^1]);

		Assert.Contains(answersAndStep[^1], page.Text($"#mode-{list}-0"), StringComparison.Ordinal);
		HasNoProblems(page);
		await IsOneStepAsync(page, Steps, string.Empty);
	}

	[Fact]
	public async Task TheOutputOfAStep_CanBeAnother()
	{
		await using var page = await OpenAsync("landing");

		var before = page.Text("#mode-enter-0-what");
		await AskAsync(page, "#mode-enter-0-what", "space");

		Assert.Contains("Space", page.Text("#mode-enter-0-what"), StringComparison.Ordinal);
		HasNoProblems(page);
		await IsOneStepAsync(page, () => page.Text("#mode-enter-0-what"), before);
	}

	[Fact]
	public async Task WithTheKeyboardOnly_ARouteIsAdded_AndTheListTakesTheKeysAgain()
	{
		await using var page = await OpenAsync("landing");
		var before = page.Text("#routes-count");

		await page.FocusAsync("#routes-list");
		await page.PressAsync("Shift+Tab");
		Assert.Equal("route-add", page.FocusedId);
		await page.PressAsync("Enter");
		await AnswerAsync(page, "Gimbal button", "Fire");

		Assert.NotEqual(before, page.Text("#routes-count"));
		Assert.Equal("routes-list", page.FocusedId);
		var added = Selected(page);
		await page.PressAsync("ArrowUp", "ArrowDown");
		Assert.Equal(added, Selected(page));

		await page.PressAsync("Ctrl+z");
		Assert.Equal(before, page.Text("#routes-count"));
		await page.PressAsync("Ctrl+y");
		Assert.NotEqual(before, page.Text("#routes-count"));
	}

	[Fact]
	public async Task ADoubleClickOnAFreeInput_AsksForItsOutput()
	{
		await using var page = await OpenAsync("main");
		await page.ClickAsync("#tab-inputs");

		var free = page.All("main .row.ctl").First(static row => row.Text.Contains("Button 12", StringComparison.Ordinal));
		await page.DoubleClickAsync($"[data-control='{free["data-control"]}']");
		await AnswerAsync(page, "Fire 2");

		await page.ClickAsync("#tab-routes");
		Assert.Contains("Button 12", Selected(page), StringComparison.Ordinal);
		HasNoProblems(page);
	}
}
