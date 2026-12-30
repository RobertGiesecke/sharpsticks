using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What Undo and Redo say about a change that can't be seen, and the way there.</summary>
public sealed class UndoneNoticePageTests
{
	private const string Notice = ".toast[data-about=undone]";
	private const int Stay = 8000;

	private static string? Said(EditorPage page) => page.All($"{Notice} .toast-text") is [var text] ? text.Parts : null;
	private static string Mode(EditorPage page) => page.Text("[data-mode].on .nm");
	private static string? Route(EditorPage page) => page.All("#routes-scroll .rt-row.on").SingleOrDefault()?["data-route"];
	private static Task ShowAsync(EditorPage page) => page.ClickAsync(page.All($"{Notice} button").Single(static button => button.Text == "Show"));

	private static async Task RenameModeAsync(EditorPage page, string mode, string name)
	{
		await page.ClickAsync($"[data-mode={mode}]");
		await page.EnterAsync("#mode-name", name);
	}

	[Fact]
	public async Task ARenamedMode_IsNamedOnAnotherTab_AndShowLeadsToItsName_AndBackReturns()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await RenameModeAsync(page, "landing", "Lower");
		await page.ClickAsync("[data-mode=main]");
		await page.ClickAsync("#tab-devices");

		await page.PressAsync("Ctrl+z");

		Assert.Equal("Undone: mode “Landing” | Name: | Lower | Landing", Said(page));
		Assert.Equal("Lower", page.Text($"{Notice} s"));
		Assert.Equal("on", page.One("#tab-devices")["class"]!.Split(' ')[^1]);
		Assert.Equal("Main", Mode(page));

		await ShowAsync(page);
		Assert.Equal(("Landing", "Landing", "mode-name"), (Mode(page), page.One("#mode-name").Value, page.FocusedId));
		Assert.Null(Said(page));

		await page.ClickAsync("#back");
		await page.UntilAsync(() => page.Has("#devices-list"));
		Assert.Equal("Main", Mode(page));
	}

	[Fact]
	public async Task FiveSteps_OverThreeTabs_HaveOneNotice_WhichGoesWithAStepInSight()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("main [data-route=roll]");
		await page.EnterAsync("#p-scale", "0.5");
		await RenameModeAsync(page, "landing", "Lower");
		await page.ClickAsync("#tab-devices");
		await LibraryPages.SelectAsync(page, "Pedals");
		await page.EnterAsync("#device-name", "Rudder");
		await RenameAxisAsync("Slider 1", "Zoom lever");
		await RenameAxisAsync("X", "Sideways");

		var said = new List<string?>();
		for (var step = 0; step < 5; step++)
		{
			await page.PressAsync("Ctrl+z");
			Assert.True(page.All(Notice).Count <= 1);
			said.Add(Said(page));
		}

		// The first is the selected input.
		Assert.Equal([null, "Undone: device “Left stick” | Slider 1, name: | Zoom lever | Brake lever", "Undone: device “Pedals” | Name: | Rudder | Pedals", "Undone: mode “Landing” | Name: | Lower | Landing", "Undone: route “Right stick · X → Roll” in Main | Scale: | 0.5 | default"], said);
		Assert.True(page.One("#undo").IsDisabled);

		await page.PressAsync("Ctrl+y", "Ctrl+y", "Ctrl+y", "Ctrl+y");
		Assert.Equal("Redone: device “Left stick” | Slider 1, name: | Brake lever | Zoom lever", Said(page));
		await page.PressAsync("Ctrl+y");
		Assert.Null(Said(page));

		async Task RenameAxisAsync(string axis, string name)
		{
			await page.FollowAsync($"profile=flight&tab=inputs&group=device/LEFT&origin={axis}");
			await page.ClickAsync("#control-selected");
			await page.PressAsync("F2");
			await page.EnterAsync("#control-name", name);
		}
	}

	[Fact]
	public async Task ADeletedRoute_ThatIsBackInAnotherMode_IsShown_AndOneThatIsGoneLeadsToItsMode()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("[data-mode=landing]");
		await page.ClickAsync("main [data-route=landing-brake]");
		await page.PressAsync("Delete");
		await page.ClickAsync("[data-mode=main]");

		await page.PressAsync("Ctrl+z");
		Assert.Equal("Undone: route “Brake lever → Wheel brake” in Landing | + | Added", Said(page));
		await ShowAsync(page);
		Assert.Equal(("Landing", "landing-brake"), (Mode(page), Route(page)));

		await page.ClickAsync("[data-mode=main]");
		await page.PressAsync("Ctrl+y");
		Assert.Equal("Redone: route “Brake lever → Wheel brake” in Landing | − | Removed", Said(page));
		await ShowAsync(page);
		Assert.Equal(("Landing", (string?)null), (Mode(page), Route(page)));
	}

	[Fact]
	public async Task ARoute_ThatComesBackIntoTheList_NeedsNoNotice()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("main [data-route=zoom]");
		await page.PressAsync("Delete");
		Assert.False(page.Has("main [data-route=zoom]"));

		await page.PressAsync("Ctrl+z");

		Assert.True(page.Has("main [data-route=zoom]"));
		Assert.Null(Said(page));
	}

	[Fact]
	public async Task ADeadzone_IsNotInTheRow_SoItIsNamedWhenNothingIsSelected()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("main [data-route=roll]");
		await page.EnterAsync("#p-deadzone", "0.2");

		await page.PressAsync("Ctrl+z");
		Assert.Null(Said(page));
		await page.PressAsync("Ctrl+y");
		Assert.Null(Said(page));

		await page.FollowAsync("profile=flight");
		Assert.True(page.Has("main [data-route=roll]"));
		Assert.Null(Route(page));
		await page.PressAsync("Ctrl+z");
		Assert.Equal("Undone: route “Right stick · X → Roll” in Main | Deadzone: | 0.2 | default", Said(page));
		await ShowAsync(page);
		Assert.Equal(("roll", "p-deadzone"), (Route(page), page.FocusedId));
	}

	[Fact]
	public async Task AFieldThatIsScrolledAway_IsNotSeen()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("main [data-route=roll]");
		await page.EnterAsync("#p-scale", "0.5");
		await page.PlaceAsync("#p-scale", 1200.0);

		await page.PressAsync("Ctrl+z");

		Assert.Equal("Undone: route “Right stick · X → Roll” in Main | Scale: | 0.5 | default", Said(page));
	}

	[Fact]
	public async Task AStepInTheLibrary_SaysSo()
	{
		await using var page = await LibraryPages.OpenAsync(LibraryPages.Following("""{ "left": {}, "right": {}, "pedals": {} }"""));
		await LibraryPages.SelectAsync(page, "Pedals");
		await page.EnterAsync("#device-name", "Rudder");
		await page.UntilAsync(() => page.Host.Library["pedals"].Name == "Rudder");
		await page.ClickAsync("#tab-routes");
		await page.HoverAsync("#undo");
		await page.PassAsync(500);
		Assert.Equal("Undo in the device library: device “Rudder”, name (Ctrl+Z)", page.Text("#tip"));

		await page.PressAsync("Ctrl+z");
		Assert.Equal("Undone in the device library: device “Pedals” | Name: | Rudder | Pedals", Said(page));
		await page.PressAsync("Ctrl+y");
		Assert.Equal("Redone in the device library: device “Rudder” | Name: | Pedals | Rudder", Said(page));
		await ShowAsync(page);
		Assert.Equal("device-name", page.FocusedId);
		Assert.Equal("Rudder", page.One("#device-name").Value);
	}

	[Fact]
	public async Task SeveralThings_AreSummedUpLikeAVersion()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("[data-mode=landing]");
		await page.ClickAsync("#mode-delete");
		await page.ClickAsync("#tab-devices");

		await page.PressAsync("Ctrl+z");

		Assert.Equal("Undone: 3 routes in Landing and more", Said(page));
		await ShowAsync(page);
		Assert.Equal("Landing", Mode(page));
		Assert.NotNull(Route(page));
	}

	[Fact]
	public async Task ItLeavesAfterItsTime_ButNotWhileThePointerOrTheFocusIsOnIt()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await RenameModeAsync(page, "landing", "Lower");
		await page.ClickAsync("#tab-devices");
		await page.FocusAsync("#devices-list");
		await page.PressAsync("Ctrl+z");
		Assert.Equal("devices-list", page.FocusedId);

		await page.HoverAsync(Notice);
		await page.PassAsync(Stay + 1000);
		await page.FocusAsync($"{Notice} button");
		await page.HoverAsync((string?)null);
		await page.PassAsync(Stay + 1000);
		Assert.NotNull(Said(page));

		await page.FocusAsync("#devices-list");
		await page.PassAsync(Stay - 1000);
		Assert.NotNull(Said(page));
		await page.PassAsync(2000);
		Assert.Null(Said(page));
	}

	[Fact]
	public async Task AfterItIsClosed_ThePageStillHasTheKeys()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await RenameModeAsync(page, "landing", "Lower");
		await page.EnterAsync("#mode-name", "Lowest");
		await page.ClickAsync("#tab-devices");
		await page.PressAsync("Ctrl+z");

		await page.ClickAsync($"{Notice} [aria-label=Dismiss]");
		Assert.Null(Said(page));
		await page.PressAsync("Ctrl+z");

		Assert.Equal("Undone: mode “Landing” | Name: | Lower | Landing", Said(page));
	}

	[Fact]
	public async Task AnEdit_TakesTheNoticeAway()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await RenameModeAsync(page, "landing", "Lower");
		await page.ClickAsync("#tab-devices");
		await page.PressAsync("Ctrl+z");
		Assert.NotNull(Said(page));

		await LibraryPages.SelectAsync(page, "Pedals");
		await page.EnterAsync("#device-name", "Rudder");

		Assert.Null(Said(page));
	}

	[Fact]
	public async Task TheTooltips_SayWhatWouldBeUndone()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await RenameModeAsync(page, "landing", "Lower");
		Assert.Equal("Undo the last change (Ctrl+Z)", page.One("#undo")["title"]);

		Assert.Equal("Undo: mode “Lower”, name (Ctrl+Z)", await TipAsync("#undo"));
		await page.ClickAsync("#undo");
		Assert.Equal("Redo: mode “Landing”, name (Ctrl+Y or Ctrl+Shift+Z)", await TipAsync("#redo"));

		await page.ClickAsync("[data-mode=main]");
		await page.ClickAsync("main [data-route=zoom]");
		await page.PressAsync("Delete");
		Assert.Equal("Undo: route “Brake lever → Zoom” in Main, removed (Ctrl+Z)", await TipAsync("#undo"));

		async Task<string> TipAsync(string button)
		{
			await page.HoverAsync((string?)null);
			await page.HoverAsync(button);
			await page.PassAsync(500);
			return page.Text("#tip");
		}
	}

	[Theory]
	[InlineData(false, "Invert: | on | default | Deadzone: | 0.2 | default | Scale: | 0.5 | default | Offset: | 0.1 | default", "invert, deadzone, scale, offset")]
	[InlineData(true, "Invert: | on | default | Deadzone: | 0.2 | default | Scale: | 0.5 | default | and 2 more", "invert, deadzone, scale, and 2 more")]
	public async Task FourSettings_AreAllNamed_AndOfFiveTheLastTwoAreCounted(bool hasFive, string settings, string named)
	{
		var other = Flight with { Routes = [..Flight.Routes!.Value.Select(route => route is AxisRouteDto { Id: "roll", Source: DeviceAxisSourceDto source } roll
			? roll with { Scale = 0.5, Offset = 0.1, Source = source with { Deadzone = 0.2, Invert = true }, Modifier = hasFive ? new CurveReferenceDto { Curve = "precision" } : roll.Modifier }
			: route)] };
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight).WithVersion("20201220-100000-000", other));
		await page.ClickAsync("#tab-profile");
		await page.ClickAsync("#pf-version-20201220-100000-000");
		await page.UntilAsync(() => page.Has("#ver-take-0"));
		await page.ClickAsync("#ver-take-0");
		await page.ClickAsync("#tab-devices");
		await page.HoverAsync("#undo");
		await page.PassAsync(500);
		Assert.Equal($"Undo: route “Right stick · X → Roll” in Main, {named} (Ctrl+Z)", page.Text("#tip"));

		await page.PressAsync("Ctrl+z");

		Assert.Equal($"Undone: route “Right stick · X → Roll” in Main | {settings}", Said(page));
	}

	[Fact]
	public async Task AChangeFromAnotherWindow_IsCalledThat()
	{
		await using var windows = await TwoWindows.OpenAsync(new(Flight));
		var (here, there) = windows;
		await windows.UntilAsync(() => here.Has("#others") && there.Has("#others"));
		await here.ClickAsync("[data-mode=landing]");
		await here.EnterAsync("#mode-name", "Lower");
		await windows.UntilAsync(() => there.All("[data-mode=landing] .nm")[0].Text == "Lower");

		await there.PressAsync("Ctrl+z");

		Assert.Equal("Undone, from another window: mode “Landing” | Name: | Lower | Landing", Said(there));
	}
}