using System.Text.Json.Nodes;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The States tab: zones, programs and buttons that can be used like a button.</summary>
public sealed class StatesPageTests
{
	private static readonly ProfileDocument _States = Change("States", """ "activation": { "programs": ["Game.exe"] } """,
		"""
		{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" }, "zones": [
		  { "id": "z1", "min": 0.5, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } },
		  { "id": "z2", "min": 0, "max": 0.25, "inverted": true, "target": { "kind": "outputButton", "output": "vjoy", "button": 10 } }] }
		""");

	// Landing presses the key that switches to it.
	private static readonly ProfileDocument _Circle = Change("Circle",
		"""
		"layers": [{ "id": "main" }, { "id": "landing", "name": "Landing", "onActivated": [{ "kind": "pressKey", "key": "F9" }] }],
		"layerControls": [{ "kind": "hold", "id": "hold", "source": { "kind": "key", "key": "F9" }, "layer": "landing" }],
		"routes": []
		""");

	private static async Task<EditorPage> OpenAsync()
	{
		var page = await EditorPage.OpenAsync(new EditorHost(_States).With(Connected));
		await page.ClickAsync("#tab-states");
		return page;
	}

	private static string Setting(string name) => $"[id^=custom-computed-][id$=-settings-{name}]";
	private static string[] Rows(EditorPage page) => [..page.All("main .row.ctl").Select(static row => row.Parts)];
	private static string[] OpenTabs(EditorPage page) => [..page.All("button[id^=tab-].on").Select(static tab => tab.Text)];

	private static Task ChooseControlAsync(EditorPage page, string text) =>
		page.ClickAsync(page.All("main .row.ctl").First(row => row.Text.Contains(text, StringComparison.Ordinal)));

	private static async Task PickAsync(EditorPage page, string text)
	{
		await page.FillAsync("#picker-text", text);
		await page.PressAsync("Enter");
	}

	private static async Task AddZoneAsync(EditorPage page, int zone)
	{
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("main [data-route=zones]");
		await page.ClickAsync($"#zone-{zone}-state-add");
	}

	[Fact]
	public async Task AnEmptyTab_SaysWhatAStateIs()
	{
		await using var page = await OpenAsync();

		Assert.Equal(["Routes", "Inputs", "States", "Outputs", "Devices", "Profile"], page.All("button[id^=tab-]").Select(static tab => tab.Text));
		Assert.StartsWith("No states yet. A state is true or false:", page.Text("#controls-empty"), StringComparison.Ordinal);
		Assert.Equal(["States"], OpenTabs(page));
		Assert.False(page.Has("main [data-device]"));
		Assert.False(page.Has("#controls-follow"));
		Assert.Contains("group=states", page.Address, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AZoneOfARoute_CanBeUsedAsAState()
	{
		await using var page = await OpenAsync();
		await AddZoneAsync(page, 0);

		Assert.Contains("Brake lever 0 to 1", Assert.Single(Rows(page)), StringComparison.Ordinal);
		Assert.True(page.Has("#state-details"));
		Assert.Equal(["States"], OpenTabs(page));

		await page.ClickAsync("#back");
		Assert.Equal("Also the state “Brake lever 0 to 1”", page.Text("#zone-0-state"));

		await page.ClickAsync("#zone-1-state-add");
		Assert.Contains(Rows(page), static row => row.Contains("Brake lever outside −1 to −0.5", StringComparison.Ordinal));
		Assert.True(page.One("#state-invert").IsChecked);

		await page.ClickAsync("#state-remove");
		Assert.Single(Rows(page));
		Assert.False(page.Has("#state-details"));
	}

	[Fact]
	public async Task TheEdgesAndTheName_CanBeTyped_AndTheNameNamesTheZoneToo()
	{
		await using var page = await OpenAsync();
		await AddZoneAsync(page, 0);

		await page.EnterAsync(Setting("min"), "-0.5");
		Assert.Contains("Brake lever −0.5 to 1", Rows(page)[0], StringComparison.Ordinal);

		await page.EnterAsync("#state-name", "Brake pulled");
		Assert.Contains("Brake pulled", Rows(page)[0], StringComparison.Ordinal);
		Assert.Contains("Brake lever −0.5 to 1", Rows(page)[0], StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheMargin_IsTheUsualOne_UntilOneIsTyped_AndEmptyMakesItThatAgain()
	{
		await using var page = await OpenAsync();
		await AddZoneAsync(page, 0);
		await page.UntilAsync(() => page.Host.Stored("states").Computed is { Count: 1 });
		JsonNode? Stored() => page.Host.Stored("states").Computed!.Values.Single().Settings["margin"];
		Assert.Null(Stored());
		Assert.Equal(("", "0.02", "0"), (page.One(Setting("margin")).Value, page.One(Setting("margin"))["placeholder"], page.One(Setting("margin"))["min"]));

		await page.EnterAsync(Setting("margin"), "0.05");
		await page.UntilAsync(() => Stored()?.ToJsonString() == "0.05");

		await page.EnterAsync(Setting("margin"), "-1");
		await page.UntilAsync(() => Stored()?.ToJsonString() == "0");
		Assert.False(page.Has("#to-fix"));

		await page.EnterAsync(Setting("margin"), "");
		await page.UntilAsync(() => Stored() is null);
	}

	[Fact]
	public async Task AProgram_IsThatOfTheProfile_AndTheTabSaysWhenItsEndIsNeverSeen()
	{
		await using var page = await OpenAsync();

		await page.ClickAsync("#state-add-program");
		Assert.Contains("Game.exe in front", Rows(page)[0], StringComparison.Ordinal);
		Assert.Contains("never sees this state turn false", page.Text("#state-unseen"), StringComparison.Ordinal);

		await page.ChooseAsync(Setting("when"), "while it runs");
		Assert.Contains("Game.exe running", Rows(page)[0], StringComparison.Ordinal);
		Assert.False(page.Has("#state-unseen"));

		await page.ClickAsync("#state-invert");
		Assert.Contains("Game.exe not running", Rows(page)[0], StringComparison.Ordinal);
	}

	[Fact]
	public async Task AButton_CanSwitchAStateOrHoldIt_AndHasOnlyOne()
	{
		await using var page = await OpenAsync();

		await page.ClickAsync("#state-add-button");
		Assert.Equal("Button for the state", page.One("#picker")["aria-label"]);
		await PickAsync(page, "Pinky");
		Assert.Contains("Pinky switched on", Rows(page)[0], StringComparison.Ordinal);
		await page.ChooseAsync(Setting("how"), "while it is held");
		Assert.Contains("Pinky held", Rows(page)[0], StringComparison.Ordinal);

		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");
		await ChooseControlAsync(page, "Pinky");
		await page.ClickAsync("#state-of-this");
		Assert.Single(Rows(page));
		Assert.Equal("Pinky held", page.One("#state-name").Value);
	}

	[Fact]
	public async Task AnAxisInInputs_LeadsToItsState_AndCountsAsUsed()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#tab-inputs");
		Assert.Equal(["Inputs"], OpenTabs(page));
		Assert.False(page.Has("[data-device=States]"));
		await page.ClickAsync("[data-device='Right stick']");
		await ChooseControlAsync(page, "Twist");

		await page.ClickAsync("#state-of-this");
		Assert.Contains("Twist 0.8 to 1", Assert.Single(Rows(page)), StringComparison.Ordinal);

		await page.ClickAsync("#tab-inputs");
		Assert.Contains("Right stick", page.All("main [data-device].on").Select(static device => device.Text));
		await ChooseControlAsync(page, "Twist");
		Assert.Contains("state Twist 0.8 to 1", string.Join(' ', page.All("main .row.ctl").Select(static row => row.Text)), StringComparison.Ordinal);
		Assert.Equal("Zone as state | Twist 0.8 to 1", page.One("#states-of").Parts);
		await page.ClickAsync("#states-of .q");
		Assert.Equal("Twist 0.8 to 1", page.One("#state-name").Value);
	}

	[Fact]
	public async Task AState_CanBeTheButtonOfAMode_AndThenStays()
	{
		await using var page = await OpenAsync();
		await AddZoneAsync(page, 0);
		await page.EnterAsync("#state-name", "Brake pulled");

		await page.ClickAsync("[data-mode=landing]");
		await page.ClickAsync("#mode-button-0");
		await page.FillAsync("#picker-text", "brake pulled");
		Assert.Contains("States", page.Text("#picker"), StringComparison.Ordinal);
		await page.PressAsync("Enter");

		await page.ClickAsync("#tab-states");
		await ChooseControlAsync(page, "Brake pulled");
		Assert.Contains("Switches to Landing", page.Text("#state-details"), StringComparison.Ordinal);
		Assert.True(page.One("#state-remove").IsDisabled);
		Assert.Contains("still used", page.One("#state-remove")["title"], StringComparison.Ordinal);

		await page.ClickAsync("#state-add-program");
		await page.ClickAsync("[data-scope=Mode]");
		Assert.Contains("Brake pulled", Assert.Single(Rows(page)), StringComparison.Ordinal);
		await page.ClickAsync("[data-scope=All]");
		Assert.Equal(2, Rows(page).Length);

		await page.FocusAsync("#controls-scroll");
		await page.TypeAsync("game");
		Assert.Contains("Program 1", Assert.Single(Rows(page)), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheSearch_FindsAState_AndAddsOneFromAnyTab()
	{
		await using var page = await OpenAsync();
		await AddZoneAsync(page, 0);
		await page.EnterAsync("#state-name", "Brake pulled");
		await page.ClickAsync("#tab-routes");

		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("brake pulled");
		await page.UntilAsync(() => page.Has("#search-row-0"));
		Assert.Contains("States, Zone 1", page.Text("[role=dialog]"), StringComparison.Ordinal);
		await page.PressAsync("Escape");

		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("add axis zone");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has("#picker"));
		Assert.Equal("Axis for the zone", page.One("#picker")["aria-label"]);
		await PickAsync(page, "Seesaw");
		Assert.Contains("Seesaw", page.One("#state-name").Value, StringComparison.Ordinal);
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task States_AreSavedAmongTheComputedInputs_AndAReloadComesBackToTheTab()
	{
		await using var page = await OpenAsync();
		await AddZoneAsync(page, 0);
		await page.ClickAsync("#state-add-program");

		await page.UntilAsync(() => page.Host.Stored("states").Computed?.Count == 2);
		Assert.Equal(["program1", "zone1"], page.Host.Stored("states").Computed!.Keys.Select(static id => id.Split('-')[0]).Order());

		await page.ReloadAsync();
		await page.UntilAsync(() => Rows(page).Length == 2);
		Assert.Equal(["States"], OpenTabs(page));
	}

	[Fact]
	public async Task AModeThatPressesItsOwnKey_IsAWarning_UntilItIsMarkedAsIntended()
	{
		await using var page = await EditorPage.OpenAsync(_Circle);

		Assert.Equal("1 to check", page.Text("#to-fix"));
		await page.ClickAsync("#to-fix");
		await page.ClickAsync(page.All("button").Single(static button => button.Text == "This is intended"));
		Assert.False(page.Has("#to-fix"));

		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Keyboard]");
		await ChooseControlAsync(page, "F9");
		Assert.Contains("Read back on purpose", page.Text("#read-back"), StringComparison.Ordinal);
		await page.ClickAsync("#read-back button");
		Assert.False(page.Has("#read-back"));
		Assert.Equal("1 to check", page.Text("#to-fix"));
	}
}
