using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What goes back to the mode before, what a mode says and takes over, and the mode a profile starts in and what pauses it.</summary>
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
	public async Task InMain_AButtonIsChosen_AndEveryModeShowsIt()
	{
		await using var page = await OpenAsync("landing");
		Assert.False(page.Has("#mode-back-0"));
		await page.ClickAsync("[data-mode=main]");
		Assert.Equal("Choose…", page.Text("#mode-back-0"));

		await PickAsync(page, "#mode-back-0", "left trigger");
		await BackAsync(page, "Left trigger");
		Assert.Equal("Left trigger", page.Text("#mode-back-0"));
		AssertNoProblems(page);

		foreach (var mode in new[] { "landing", "gimbals-fine" })
		{
			await page.ClickAsync($"[data-mode={mode}]");
			Assert.Equal("Left trigger", page.Text("#mode-back-0"));
		}

		await page.ClickAsync(page.All(".mode-active").Last().One("[aria-label='Remove button']"));
		await BackAsync(page);
		Assert.False(page.Has("#mode-back-0"));
		await page.ClickAsync("#undo");
		await BackAsync(page, "Left trigger");
		await page.ClickAsync("#undo");
		await BackAsync(page);
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task TheButtonOfAMode_GoesBack_AndAgainToTheMode()
	{
		await using var page = await OpenAsync("landing");
		await page.ChooseAsync(".mode-active select", "back");
		await BackAsync(page, "Pinky");
		Assert.Equal(("Choose…", "Pinky"), (page.Text("#mode-button-0"), page.Text("#mode-back-0")));
		AssertNoProblems(page);

		await page.ChooseAsync(".mode-active select", "while");
		await BackAsync(page);
		Assert.Equal("Pinky", page.Text("#mode-button-0"));
		await ThatAsync(page, static profile => profile.LayerControls!.Value.OfType<HoldLayerDto>().Any(static hold => hold is { Source: DeviceButtonSourceDto { Button: 11 }, Layer: "landing" }));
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