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

	// The same place on the brake lever in two modes, which read it with different ranges.
	private static readonly ProfileDocument _Shared = Change("Shared", more:
		"""
		{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" }, "zones": [
		  { "id": "m1", "min": 0.5, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } }] },
		{ "kind": "zones", "id": "also", "layer": "gimbals", "source": { "kind": "axis", "device": "left", "axis": "slider1" }, "zones": [
		  { "id": "z1", "min": 0, "max": 1 }] }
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

	private static async Task AddAsync(EditorPage page, params string[] answers)
	{
		await page.ClickAsync("#state-add");
		foreach (var answer in answers)
		{
			await PickAsync(page, answer);
		}
	}

	/// <summary>With the arrow behind the name of the state.</summary>
	private static Task GoToStateAsync(EditorPage page, int zone) => page.ClickAsync($"[data-zone=z{zone + 1}] .zone-state .go");

	private static async Task AddZoneAsync(EditorPage page, int zone)
	{
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("main [data-route=zones]");
		await page.ClickAsync($"#zone-{zone}-state-add");
		await GoToStateAsync(page, zone);
	}

	[Fact]
	public async Task AnEmptyTab_SaysWhatAStateIs()
	{
		await using var page = await OpenAsync();

		Assert.Equal(["Routes", "Inputs", "States", "Outputs", "Modifiers", "Devices", "Profile"], page.All("button[id^=tab-]").Select(static tab => tab.Text));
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
		Assert.Equal(("", "Not named"), (page.One("#zone-0-state-name").Value, page.One("#zone-0-state-name")["placeholder"]));

		// It presses outside of the zone, and the state is true inside.
		await page.ClickAsync("#zone-1-state-add");
		await GoToStateAsync(page, 1);
		Assert.Contains(Rows(page), static row => row.Contains("Brake lever −1 to −0.5", StringComparison.Ordinal));
		Assert.False(page.One("#state-invert").IsChecked);

		// That a zone follows it is no reason to keep it.
		await page.ClickAsync("#state-remove");
		Assert.Single(Rows(page));
		Assert.False(page.Has("#state-details"));
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("main [data-route=zones]");
		Assert.True(page.Has("#zone-1-state-add"));
		Assert.Equal(("0", "0.25"), (page.One("#zone-1-from").Value, page.One("#zone-1-to").Value));
	}

	[Fact]
	public async Task TheEdges_AreThoseOfTheStateAndOfTheZone_UntilItIsUnlinked()
	{
		await using var page = await OpenAsync();
		await AddZoneAsync(page, 0);
		await page.EnterAsync("#state-name", "Brake pulled");
		await page.EnterAsync(Setting("min"), "-0.5");

		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("main [data-route=zones]");
		Assert.Equal("0.25", page.One("#zone-0-from").Value);
		await page.EnterAsync("#zone-0-from", "0.75");
		Assert.Equal("Brake pulled", page.One("#zone-0-state-name").Value);
		Assert.Equal("Give this zone edges of its own again. The state stays.", page.One("#zone-0-state-unlink")["title"]);
		await GoToStateAsync(page, 0);
		Assert.Equal("0.5", page.One(Setting("min")).Value);

		await page.ClickAsync("#back");
		await page.EnterAsync("#zone-0-state-name", "");
		await GoToStateAsync(page, 0);
		Assert.Equal("Brake lever 0.5 to 1", page.One("#state-name")["placeholder"]);
		await page.ClickAsync("#back");
		await page.EnterAsync("#zone-0-state-name", " Brake pulled ");
		await page.ClickAsync("#zone-0-state-unlink");
		Assert.True(page.Has("#zone-0-state-add"));
		await page.EnterAsync("#zone-0-from", "0.6");
		await page.ClickAsync("#tab-states");
		await ChooseControlAsync(page, "Brake pulled");
		Assert.Equal("0.5", page.One(Setting("min")).Value);
	}

	[Fact]
	public async Task AState_SaysWhichRoutesHaveItsEdges()
	{
		await using var page = await OpenAsync();
		await AddZoneAsync(page, 0);
		Assert.Equal("Edges shared with | Main | : Brake lever | 0.5 to 1", page.One("#state-shared").Parts);
		Assert.Equal("Moving an edge here moves it there too.", page.One("#state-shares-0")["title"]);
		// It isn't used by that route, so it can go.
		Assert.False(page.One("#state-remove").IsDisabled);

		await page.ClickAsync("#state-shares-0");
		Assert.Equal(["Routes"], OpenTabs(page));
		Assert.True(page.Has("#zone-0-state-name"));
		await page.ClickAsync("#zone-0-state-unlink");
		await page.ClickAsync("#tab-states");
		await ChooseControlAsync(page, "Brake lever 0 to 1");
		Assert.False(page.Has("#state-shared"));
		Assert.Contains("Not used in any mode.", page.Text("#state-details"), StringComparison.Ordinal);
	}

	private static async Task<EditorPage> OpenSharedAsync()
	{
		var page = await EditorPage.OpenAsync(new EditorHost(_Shared).With(Connected));
		foreach (var (mode, route) in _Sharing)
		{
			await ShowRouteAsync(page, mode, route);
			await page.ClickAsync("#zone-0-state-add");
		}

		await GoToStateAsync(page, 0);
		return page;
	}

	private static readonly (string Mode, string Route)[] _Sharing = [("main", "zones"), ("gimbals", "also")];

	private static async Task ShowRouteAsync(EditorPage page, string mode, string route)
	{
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync($"[data-mode={mode}]");
		await page.ClickAsync($"main [data-route={route}]");
	}

	[Fact]
	public async Task SharedEdges_HaveTheNumbersOfTheRoute_WhereTheyAreOthers()
	{
		await using var page = await OpenSharedAsync();
		Assert.Equal("Edges shared with | Main | : Brake lever | 0.5 to 1 | Gimbals | : Brake lever", page.One("#state-shared").Parts);
		Assert.Contains("No route has it as its input.", page.Text("#state-details"), StringComparison.Ordinal);
		Assert.DoesNotContain("Not used", page.Text("#state-details"), StringComparison.Ordinal);

		// 0.66665 of the route: the state rounds what it has, and both look like three digits of it.
		await page.EnterAsync(Setting("min"), "0.3333");
		Assert.Equal("Edges shared with | Main | : Brake lever | 0.667 to 1 | Gimbals | : Brake lever", page.One("#state-shared").Parts);
		await ShowRouteAsync(page, "gimbals", "also");
		await page.EnterAsync("#zone-0-from", "0.33334");
		await GoToStateAsync(page, 0);
		Assert.EndsWith("| Gimbals | : Brake lever", page.One("#state-shared").Parts, StringComparison.Ordinal);
	}

	[Fact]
	public async Task RemovingAState_LeavesAllZonesTheirEdges_AndIsOneStep()
	{
		await using var page = await OpenSharedAsync();
		await page.EnterAsync(Setting("min"), "0.2");
		await page.ClickAsync("#state-remove");
		Assert.Empty(Rows(page));
		await AssertZonesAsync(isLinked: false);

		await page.ClickAsync("#undo");
		await AssertZonesAsync(isLinked: true);
		await page.ClickAsync("#tab-states");
		Assert.Single(Rows(page));

		async Task AssertZonesAsync(bool isLinked)
		{
			Assert.False(page.Has("#to-fix"));
			foreach (var ((mode, route), from) in _Sharing.Zip(["0.6", "0.2"]))
			{
				await ShowRouteAsync(page, mode, route);
				Assert.Equal((from, "1"), (page.One("#zone-0-from").Value, page.One("#zone-0-to").Value));
				Assert.Equal((isLinked, !isLinked), (page.Has("#zone-0-state-name"), page.Has("#zone-0-state-add")));
			}
		}
	}

	[Fact]
	public async Task AnInheritedZone_OnlyLeadsToItsState()
	{
		await using var page = await OpenAsync();
		await AddZoneAsync(page, 0);
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("[data-mode=gimbals]");
		await page.ClickAsync("main [data-route=zones]");
		Assert.Equal("State | not named", page.One("[data-zone=z1] .zone-state").Parts);
		Assert.False(page.Has("#zone-0-state-name"));
		Assert.False(page.Has("#zone-1-state-add"));
		await page.ClickAsync("[data-zone=z1] .zone-state .q");
		await page.EnterAsync("#state-name", "Brake pulled");
		await page.ClickAsync("#back");
		Assert.Equal("State | “Brake pulled”", page.One("[data-zone=z1] .zone-state").Parts);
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

		await AddAsync(page, "program…", "Game.exe");
		Assert.Contains("Game.exe in front", Rows(page)[0], StringComparison.Ordinal);
		Assert.Contains("never sees this state turn false", page.Text("#state-unseen"), StringComparison.Ordinal);

		await page.ChooseAsync(Setting("when"), "while it runs");
		Assert.Contains("Game.exe running", Rows(page)[0], StringComparison.Ordinal);
		Assert.False(page.Has("#state-unseen"));

		await page.ClickAsync("#state-invert");
		Assert.Contains("Game.exe not running", Rows(page)[0], StringComparison.Ordinal);
	}

	private static string[] Offered(EditorPage page) => [..page.All("#pick-list .pick-row").Select(static row => row.One(".nm").Text)];

	[Fact]
	public async Task Add_AsksForTheKindFirst_AndEscapeComesBackToIt()
	{
		await using var page = await OpenAsync();
		await page.PressAsync("Insert");
		Assert.Equal("What makes it true?", page.Question());
		Assert.Equal(["Axis zone…", "Button…", "Program…", "Custom expression…"], Offered(page));

		await PickAsync(page, "zone");
		Assert.Equal("Axis for the zone", page.Question());
		await page.PressAsync("Escape");
		Assert.Equal(("What makes it true?", "zone"), (page.Question(), page.One("#picker-text").Value));
		await page.FillAsync("#picker-text", "");
		// There is nothing before this one.
		await page.PressAsync("Backspace");
		Assert.Equal("What makes it true?", page.Question());

		await PickAsync(page, "program…");
		await page.FillAsync("#picker-text", "G");
		await page.PressAsync("Backspace");
		Assert.NotEqual("What makes it true?", page.Question());
		await page.FillAsync("#picker-text", "");
		await page.PressAsync("Backspace");
		Assert.Equal("What makes it true?", page.Question());
		await page.PressAsync("Escape");
		Assert.False(page.Has("#picker"));
		Assert.Empty(Rows(page));
	}

	[Theory]
	[InlineData("twist", "Zone on Twist", "Twist 0.8 to 1")]
	[InlineData("pinky", "Pinky as a state", "Pinky switched on")]
	[InlineData("game.exe", "Program Game.exe", "Game.exe in front")]
	[InlineData("Other.exe", "Program Other.exe", "Other.exe in front")]
	public async Task Add_FindsTheThingItself(string typed, string offered, string state)
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#state-add");
		await page.FillAsync("#picker-text", typed);
		Assert.Equal(offered, page.One("#pick-list .pick-row.on .nm").Text);
		Assert.False(page.Has("#picker-none"));
		await page.PressAsync("Enter");
		Assert.Contains(state, Assert.Single(Rows(page)), StringComparison.Ordinal);
		Assert.True(page.Has("#state-details"));
	}

	[Fact]
	public async Task AButton_CanSwitchAStateOrHoldIt_AndHasOnlyOne()
	{
		await using var page = await OpenAsync();

		await AddAsync(page, "button…");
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
		Assert.Equal("Pinky held", page.One("#state-name")["placeholder"]);
	}

	[Fact]
	public async Task AZoneOfAnAxis_StaysWithIt_UntilSomebodyListsIt()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#tab-inputs");
		Assert.Equal(["Inputs"], OpenTabs(page));
		Assert.False(page.Has("[data-device=States]"));
		await page.ClickAsync("[data-device='Right stick']");
		await ChooseControlAsync(page, "Twist");

		await page.ClickAsync("#state-of-this");
		// It is on the bar of its axis, and selected.
		Assert.Equal(["Inputs"], OpenTabs(page));
		Assert.Equal("Twist 0.8 to 1", page.One("#state-name")["placeholder"]);
		Assert.Null(page.One("#state-listed")["checked"]);
		await page.ClickAsync("#tab-states");
		Assert.Empty(Rows(page));

		await page.ClickAsync("#tab-inputs");
		await ChooseControlAsync(page, "Twist");
		await page.ClickAsync("#state-chosen button");
		await page.ClickAsync("#state-listed");
		await page.ClickAsync("#tab-states");
		Assert.Contains("Twist 0.8 to 1", Assert.Single(Rows(page)), StringComparison.Ordinal);

		await page.ClickAsync("#tab-inputs");
		Assert.Contains("Right stick", page.All("main [data-device].on").Select(static device => device.Text));
		await ChooseControlAsync(page, "Twist");
		Assert.Contains("state Twist 0.8 to 1", string.Join(' ', page.All("main .row.ctl").Select(static row => row.Text)), StringComparison.Ordinal);
		Assert.True(page.Has("#zones-of"));
		var use = Assert.Single(page.All("[data-use]"), static use => use.Text == "State Twist 0.8 to 1");
		await page.ClickAsync(use);
		Assert.Equal(["States"], OpenTabs(page));
		Assert.Equal("Twist 0.8 to 1", page.One("#state-name")["placeholder"]);

		// Without the check its row goes, and the page goes along to where the zone still is.
		await page.ClickAsync("#state-listed");
		Assert.Equal(["Inputs"], OpenTabs(page));
		Assert.Equal("Twist 0.8 to 1", page.One("#state-name")["placeholder"]);
		await page.ClickAsync("#undo");
		await page.ClickAsync("#tab-states");
		Assert.Single(Rows(page));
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

		await AddAsync(page, "program…", "Game.exe");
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
		Assert.Contains("States, Zone", page.Text("[role=dialog]"), StringComparison.Ordinal);
		await page.PressAsync("Escape");

		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("add axis zone");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has("#picker"));
		Assert.Equal("Axis for the zone", page.One("#picker")["aria-label"]);
		await PickAsync(page, "Seesaw");
		Assert.Contains("Seesaw", page.One("#state-name")["placeholder"], StringComparison.Ordinal);
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task States_AreSavedAmongTheComputedInputs_AndAReloadComesBackToTheTab()
	{
		await using var page = await OpenAsync();
		await AddZoneAsync(page, 0);
		await AddAsync(page, "program…", "Game.exe");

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
