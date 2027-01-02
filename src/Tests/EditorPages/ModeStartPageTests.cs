using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What goes back to the mode before, what a mode says, one without the routes of its parent, and the mode a profile starts in and what pauses it.</summary>
public sealed class ModeStartPageTests
{
	private const string Undone = ".toast[data-about=undone]";

	private static async Task<EditorPage> OpenAsync(string mode, ProfileDocument? profile = null)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(profile ?? Flight).With(Connected));
		await page.ClickAsync($"[data-mode={mode}]");
		return page;
	}

	private static async Task<EditorPage> ProfileTabAsync(ProfileDocument? profile = null)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(profile ?? Flight).With(Connected));
		await page.ClickAsync("#tab-profile");
		return page;
	}

	/// <summary>The app gets an edit a moment after the page has it.</summary>
	private static Task ThatAsync(EditorPage page, Func<ProfileDocument, bool> isSo, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(isSo))] string? what = null) =>
		page.UntilAsync(() => isSo(Edited(page)), what);

	private static Task BackAsync(EditorPage page, params string[] buttons) => page.UntilAsync(() => Backs(page).SequenceEqual(buttons), string.Join(", ", buttons));

	private static ProfileDocument Edited(EditorPage page) => page.Host.Edited("flight");
	private static LayerDto Landing(EditorPage page) => Edited(page).Layers!.Value.Single(static layer => layer.Id == "landing");
	private static string[] Backs(EditorPage page) => [..Edited(page).LayerControls.OrEmpty().OfType<PreviousLayerDto>().Select(back => ExpressionText.Describe(Edited(page), back.Source))];

	private static async Task PickAsync(EditorPage page, string field, string answer)
	{
		await page.ClickAsync(field);
		await page.FillAsync("#picker-text", answer);
		await page.PressAsync("Enter");
		Assert.False(page.Has("#picker"));
	}

	private static async Task FindAsync(EditorPage page, string text)
	{
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync(text);
		await page.PressAsync("Enter");
	}

	private static void AssertNoProblems(EditorPage page) => Assert.Empty(ProfileValidator.Validate(LoadedProfile.FromDocument(Edited(page)), CustomKinds.Empty));

	// ---- Back to the mode before --------------------------------------------------------------------

	[Fact]
	public async Task InMain_AButtonIsChosen_AndOnlyThere()
	{
		await using var page = await OpenAsync("landing");
		Assert.False(page.Has("#mode-back-0"));
		Assert.Equal(["hold", "cycle"], page.One(".mode-active select").All("option").Select(static option => option["value"]).Where(static way => way is "hold" or "unless" or "cycle" or "back"));
		await page.ClickAsync("[data-mode=main]");
		Assert.Equal("Choose…", page.Text("#mode-back-0"));

		await PickAsync(page, "#mode-back-0", "left trigger");
		await BackAsync(page, "Left trigger");
		Assert.Equal("Left trigger", page.Text("#mode-back-0"));
		AssertNoProblems(page);

		// It works in every mode, and has one place.
		await page.ClickAsync("[data-mode=landing]");
		Assert.False(page.Has("#mode-back-0"));
		await page.ClickAsync("[data-mode=main]");
		await page.ClickAsync(page.All(".mode-active").Last().One("[aria-label='Remove button']"));
		await BackAsync(page);
		Assert.Equal("Choose…", page.Text("#mode-back-0"));
		await page.ClickAsync("#undo");
		await BackAsync(page, "Left trigger");
		await page.ClickAsync("#undo");
		await BackAsync(page);
		Assert.True(page.One("#undo").IsDisabled);
	}

	/// <summary>Also for what pauses the profile. Another button keeps the way, and one undo takes the way back.</summary>
	[Theory]
	[InlineData("mode-back-when-0", "#mode-back-0")]
	[InlineData("pf-paused-when", "#pf-paused-while")]
	public async Task WhenItCounts_IsChosenBelow(string list, string button)
	{
		await using var page = await OpenAsync("main", Change("Flight",
			"""
			"pausedWhile": { "kind": "button", "device": "left", "button": 1 },
			"layerControls": [{ "kind": "previous", "id": "b", "source": { "kind": "button", "device": "left", "button": 1 } }]
			"""));
		var isPause = list == "pf-paused-when";
		ButtonSourceDto? Source() => isPause ? Edited(page).PausedWhile : Edited(page).LayerControls!.Value.OfType<PreviousLayerDto>().Single().Source;
		if (isPause)
		{
			await page.ClickAsync("#tab-profile");
		}

		await page.ChooseAsync($"#{list}", "pressed twice");
		await page.UntilAsync(() => Source() is PressSourceDto { How: PressHow.PressedTwice, Source: DeviceButtonSourceDto { Button: 1 } });
		Assert.Equal("Left trigger", page.Text(button));
		AssertNoProblems(page);

		await PickAsync(page, button, "pinky");
		await page.UntilAsync(() => Source() is PressSourceDto { How: PressHow.PressedTwice, Source: DeviceButtonSourceDto { Button: 11 } });
		await page.ClickAsync("#undo");
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Source() is DeviceButtonSourceDto { Button: 1 });
	}

	/// <summary>Only the press counts for what goes to the next mode or back, so nothing is called "held down" there.</summary>
	[Fact]
	public async Task WhereEachPressCounts_TheUsualWayIsPressed()
	{
		await using var page = await OpenAsync("landing", Change("Flight", """ "pausedWhile": { "kind": "button", "device": "left", "button": 1 } """));
		string Usual(string list) => page.One($"#{list}").All("option").First().Text;
		await page.ChooseAsync(".mode-active select", "cycle");
		await page.UntilAsync(() => Usual("mode-when-0") == "pressed");
		await page.ChooseAsync(".mode-active select", "while");
		await page.UntilAsync(() => Usual("mode-when-0") == "held down");

		await page.ClickAsync("[data-mode=main]");
		await PickAsync(page, "#mode-back-0", "left trigger");
		Assert.Equal("pressed", Usual("mode-back-when-0"));
		await page.ClickAsync("#tab-profile");
		Assert.Equal("held down", Usual("pf-paused-when"));
	}

	/// <summary>What is wrong with the button is below the button, and what is wrong with its time below the time.</summary>
	[Theory]
	[InlineData("main", """{ "kind": "previous", "id": "b", "source": SOURCE }""")]
	[InlineData("landing", """{ "kind": "hold", "id": "b", "layer": "landing", "source": SOURCE }""")]
	public async Task WhatIsWrongWithAPress_StandsBelowItsPart(string mode, string control)
	{
		foreach (var (source, isAbove) in new[]
		{
			("""{ "kind": "press", "how": "pressedTwice", "source": { "kind": "button", "device": "gone", "button": 1 } }""", true),
			("""{ "kind": "press", "how": "pressedTwice", "ms": -5, "source": { "kind": "button", "device": "left", "button": 1 } }""", false),
		})
		{
			await using var page = await OpenAsync(mode, Change("Flight", $"\"layerControls\": [{control.Replace("SOURCE", source, StringComparison.Ordinal)}]"));
			var parts = page.One(".mode-active").Children.ToList();
			var list = parts.FindIndex(static part => part.HasClass("press-when"));
			var problem = Assert.Single(parts, static part => part.HasClass("field-problem"));
			Assert.Equal(isAbove, parts.IndexOf(problem) < list);
		}
	}

	[Fact]
	public async Task WhatIsWrong_StandsBelowTheField()
	{
		await using var page = await ProfileTabAsync(Change("Flight", """ "startsIn": { "layer": "gone" }, "pausedWhile": { "kind": "mode", "layer": "landing" } """));
		Assert.Equal("This profile has no mode “Missing mode”.", page.Text(".field-problem[data-path=startsIn]"));
		Assert.Equal("A mode can’t pause the profile.", page.Text(".field-problem[data-path=pausedWhile]"));
		await page.ChooseAsync("#pf-starts-in", "Landing");
		await page.ClickAsync("#pf-paused-remove");
		Assert.False(page.Has(".field-problem"));
	}

	[Fact]
	public async Task TheButton_SaysWhatItDoes_WithTheOthers()
	{
		await using var page = await OpenAsync("main", Change("Flight", $$""" "layerControls": [{ "kind": "previous", "id": "b", "source": { "kind": "button", "device": "left", "button": 1 } }] """));
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");
		Assert.Contains("back to the mode before", page.All("#controls .row.ctl").First(static row => row.Text.Contains("Left trigger", StringComparison.Ordinal)).Text, StringComparison.Ordinal);
	}

	// ---- What a mode says and takes over --------------------------------------------------------------

	[Fact]
	public async Task AMode_SaysItsName_AsAStep()
	{
		await using var page = await OpenAsync("landing");
		Assert.False(page.One("#mode-say").IsChecked);
		await page.ClickAsync("#mode-say");
		await page.UntilAsync(() => Landing(page).OnActivated!.Value[0] is SayDto);
		Assert.True(page.One("#mode-say").IsChecked);
		Assert.Contains("the name of the mode", page.Text("#mode-enter-0"), StringComparison.Ordinal);

		// It is the same step: gone from the list, it is off.
		await page.ClickAsync("#mode-enter-0 [aria-label='Remove step']");
		Assert.False(page.One("#mode-say").IsChecked);
		await page.ClickAsync("#undo");
		await page.ClickAsync("#mode-say");
		await page.UntilAsync(() => !Landing(page).OnActivated!.Value.Any(static step => step is SayDto));

		await page.ClickAsync("[data-mode=main]");
		Assert.False(page.Has("#mode-say"));
		Assert.False(page.Has("#mode-alone"));
	}

	[Fact]
	public async Task AModeThatTakesOverNothing_ShowsNoRoutesOfMain()
	{
		await using var page = await OpenAsync("landing");
		Assert.True(page.Has("main [data-route=seesaw]"));
		Assert.True(page.Has("#mode-hide"));
		Assert.Contains("Use no routes of Main", page.Text(".mode-setup"), StringComparison.Ordinal);

		await page.ClickAsync("#mode-alone");
		await page.UntilAsync(() => Landing(page).TakesOverNothing == true);
		Assert.False(page.Has("main [data-route=seesaw]"));
		Assert.True(page.Has("main [data-route=landing-yaw]"));
		Assert.False(page.Has("#mode-hide"));
		AssertNoProblems(page);

		await page.ClickAsync("[data-mode=main]");
		await page.ClickAsync("#undo");
		Assert.Contains("Landing", page.Text(Undone), StringComparison.Ordinal);
		await page.ClickAsync("[data-mode=landing]");
		Assert.False(page.One("#mode-alone").IsChecked);
		Assert.True(page.Has("main [data-route=seesaw]"));
	}

	// ---- The profile -----------------------------------------------------------------------------------

	[Fact]
	public async Task TheProfile_StartsInAnotherMode_OrInTheOneUsedLast()
	{
		await using var page = await ProfileTabAsync();
		Assert.Equal("main", page.One("#pf-starts-in").Value);

		await page.ChooseAsync("#pf-starts-in", "Landing");
		await ThatAsync(page, static profile => profile.StartsIn == new StartsInDto { Layer = "landing" });
		await page.ChooseAsync("#pf-starts-in", "the mode used last");
		await ThatAsync(page, static profile => profile.StartsIn == new StartsInDto { LastUsed = true });
		await page.ChooseAsync("#pf-starts-in", "Main");
		await ThatAsync(page, static profile => profile.StartsIn is null);

		await page.ClickAsync("#undo");
		await page.ClickAsync("#undo");
		Assert.Equal("landing", page.One("#pf-starts-in").Value);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("#undo");
		Assert.Contains("the mode it starts in", page.Text(Undone), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AStartModeThatIsGone_IsShown_AndReplaced()
	{
		await using var page = await ProfileTabAsync(Change("Flight", """ "startsIn": { "layer": "gone" } """));
		Assert.Equal(("gone", "true"), (page.One("#pf-starts-in").Value, page.One("#pf-starts-in")["aria-invalid"]));
		await page.ChooseAsync("#pf-starts-in", "Landing");
		await ThatAsync(page, static profile => profile.StartsIn!.Layer == "landing");
		AssertNoProblems(page);
	}

	[Fact]
	public async Task AButton_PausesTheProfile()
	{
		await using var page = await ProfileTabAsync();
		Assert.Equal("Choose…", page.Text("#pf-paused-while"));
		Assert.False(page.Has("#pf-paused-remove"));

		await PickAsync(page, "#pf-paused-while", "left trigger");
		await ThatAsync(page, static profile => profile.PausedWhile is DeviceButtonSourceDto { Device: "left", Button: 1 });
		Assert.Equal("Left trigger", page.Text("#pf-paused-while"));
		AssertNoProblems(page);

		await page.ClickAsync("#pf-paused-remove");
		await ThatAsync(page, static profile => profile.PausedWhile is null);
		await page.ClickAsync("#undo");
		Assert.Equal("Left trigger", page.Text("#pf-paused-while"));
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("#undo");
		Assert.Contains("what pauses it", page.Text(Undone), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AnExpression_PausesTheProfile_AndBecomesAState()
	{
		await using var page = await ProfileTabAsync();
		await PickAsync(page, "#pf-paused-while", "left trigger and ");
		await page.UntilAsync(() => page.Has("#pause-condition-formula"));
		Assert.True(page.Has("#pause-condition-open"));
		Assert.Null(Edited(page).PausedWhile);

		await page.FillAsync("#pause-condition-formula", "[Left trigger] and [Pinky]");
		await page.UntilAsync(() => Edited(page).PausedWhile is GroupSourceDto);
		Assert.False(page.Has("#pause-condition-open"));
		Assert.Contains("Pinky", page.Text("#pf-paused"), StringComparison.Ordinal);
		AssertNoProblems(page);

		await page.ClickAsync("#pause-condition-state");
		await page.UntilAsync(() => Edited(page) is { PausedWhile: ComputedButtonSourceDto, Computed.Count: 1 });
		Assert.False(page.Has("#pause-condition-close"));
		AssertNoProblems(page);
	}

	[Fact]
	public async Task SomethingElseInTheProfile_TakesThePlaceOfTheExpression()
	{
		await using var page = await ProfileTabAsync(Change("Flight", """ "pausedWhile": { "kind": "group", "of": "all", "parts": [{ "kind": "button", "device": "left", "button": 1 }, { "kind": "button", "device": "left", "button": 11 }] } """));
		await page.ClickAsync("#pf-paused-while");
		Assert.True(page.Has("#pause-condition-close"));
		await page.ClickAsync("#tab-inputs");
		Assert.False(page.Has("#pause-condition-close"));
		await page.ClickAsync("#tab-profile");
		await page.ClickAsync("#pf-paused-remove");
		Assert.False(page.Has("#pause-condition-close"));
		Assert.Equal("Choose…", page.Text("#pf-paused-while"));
	}

	// ---- The search ------------------------------------------------------------------------------------

	[Theory]
	[InlineData("starts in", "pf-starts-in")]
	[InlineData("what pauses the profile", "pf-paused-while")]
	public async Task TheSearch_LeadsThere(string text, string field)
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight).With(Connected));
		await FindAsync(page, text);
		await page.UntilAsync(() => page.FocusedId == field);
	}

	[Fact]
	public async Task TheSearch_AsksForTheButtonOfThePreviousMode()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight).With(Connected));
		await FindAsync(page, "previous mode");
		await page.UntilAsync(() => page.Has("#picker"));
		await page.FillAsync("#picker-text", "left trigger");
		await page.PressAsync("Enter");
		await BackAsync(page, "Left trigger");
	}

	[Fact]
	public async Task TheSheet_SaysWhatCountsInEveryMode()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Change("Flight",
			"""
			"startsIn": { "layer": "landing" }, "pausedWhile": { "kind": "button", "device": "left", "button": 1 },
			"layerControls": [{ "kind": "previous", "id": "b", "source": { "kind": "button", "device": "left", "button": 11 } }]
			""")).With(Connected));
		await FindAsync(page, "cheat sheet");
		await page.UntilAsync(() => page.Has("#print-always"));
		var text = page.Text("#print-always");
		Assert.Contains("Starts in Landing.", text, StringComparison.Ordinal);
		Assert.Contains("Pinky goes back to the mode before.", text, StringComparison.Ordinal);
		Assert.Contains("Left trigger", text, StringComparison.Ordinal);
	}
}