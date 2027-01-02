using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The places of the library itself that follow settings which are set once: presses, steps and zones of an axis, and macros that repeat.</summary>
public sealed class SharedPlacesPageTests
{
	private const string Trigger = """{ "kind": "button", "device": "right", "button": 1 }""";
	private const string Taps = """ "defaults": [{ "type": "tapTimes", "values": { "longestMs": 250, "heldMs": 600 } }] """;
	private const string Quick = """ "namedSettings": { "quick": { "type": "tapTimes", "name": "Quick", "values": { "longestMs": 120 } } } """;

	private static string Pressed(string how, string more = "") =>
		$$"""{ "kind": "button", "id": "r", "layer": "main", "source": { "kind": "press", "how": "{{how}}", "source": {{Trigger}}{{more}} }, "target": { "kind": "outputButton", "output": "vjoy", "button": 20 } }""";

	private static async Task<EditorPage> OpenAsync(string parts, string route, string? click = "main [data-route=r]")
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Change("places", parts, route)).With(Connected));
		if (click is not null)
		{
			await page.ClickAsync(click);
		}

		return page;
	}

	private static ProfileDocument Edited(EditorPage page) => page.Host.Edited("places");
	private static T Route<T>(EditorPage page) where T : RouteDto => Edited(page).Routes!.Value.OfType<T>().Single(static route => route.Id == "r");
	private static PressSourceDto Press(EditorPage page) => (PressSourceDto)Route<ButtonRouteDto>(page).Source;

	/// <summary>What a field has, what it shows in gray, and where it says that is from.</summary>
	private static (string? Value, string? Counts, string From) Shown(EditorPage page, string field) => (page.One(field).Value, page.One(field)["placeholder"], page.Text($"{field}-from"));

	[Theory]
	[InlineData("tapped", "250", "from this profile")]
	[InlineData("heldFor", "600", "from this profile")]
	[InlineData("pressedTwice", "300", "usual")]
	[InlineData("toggledOrHeld", "250", "from this profile")]
	public async Task EachWayOfAPress_FollowsItsOwnTime(string how, string counts, string from)
	{
		await using var page = await OpenAsync(Taps, Pressed(how));
		Assert.Equal(("", counts, from), Shown(page, "#p-when-ms"));
	}

	[Fact]
	public async Task ATimeOfAPress_StaysAlsoIfItIsTheSame_AndCanGoToTheProfile()
	{
		await using var page = await OpenAsync(Taps, Pressed("tapped"));
		await page.EnterAsync("#p-when-ms", "250");
		await page.UntilAsync(() => Press(page).Ms == 250.0);
		await page.EnterAsync("#p-when-ms", "180");
		await page.UntilAsync(() => Press(page).Ms == 180.0);
		Assert.Equal("only here", Shown(page, "#p-when-ms").From);

		await page.MenuAsync("#p-when-ms-from");
		await page.ChooseInMenuAsync("Use for the whole profile");
		await page.UntilAsync(() => Press(page).Ms is null && Edited(page).Defaults is [{ Values: { } values }] && values["longestMs"]!.GetValue<double>() == 180.0);
		Assert.Equal(("", "180", "from this profile"), Shown(page, "#p-when-ms"));
	}

	[Fact]
	public async Task APress_TakesNamedTimes_OnlyIfThereAreAny()
	{
		await using var without = await OpenAsync(Taps, Pressed("tapped"));
		Assert.False(without.Has("#p-when-settings"));

		await using var page = await OpenAsync($"{Taps}, {Quick}", Pressed("tapped", ", \"pulseMs\": 70"));
		await page.ChooseAsync("#p-when-settings", "Quick");
		await page.UntilAsync(() => Press(page).Settings == "quick");
		Assert.Equal(("", "120", "from Quick"), Shown(page, "#p-when-ms"));

		await page.ChooseAsync("#p-when-settings", "New…");
		await page.UntilAsync(() => page.FocusedId == "p-when-settings-name");
		await page.TypeAsync("Short");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Edited(page).NamedSettings!.Count == 2 && Press(page) is { PulseMs: null, Settings: not (null or "quick") });
		Assert.Equal(("", "70", "from Short"), Shown(page, "#p-when-pulse"));
	}

	/// <summary>The mode isn't active yet when its button is pressed.</summary>
	[Fact]
	public async Task TheButtonOfAMode_HasTheTimesOfItsParent()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Change("places",
			$$"""
			{{Taps}}, "layers": [{ "id": "main" }, { "id": "gimbals", "name": "Gimbals", "defaults": [{ "type": "tapTimes", "values": { "longestMs": 90 } }] }],
			"layerControls": [{ "kind": "hold", "id": "h", "layer": "gimbals", "source": { "kind": "press", "how": "toggledOrHeld", "source": {{Trigger}} } }]
			""")).With(Connected));
		await page.ClickAsync("[data-mode=gimbals]");
		Assert.Equal(("", "250", "from this profile"), Shown(page, "#" + page.One(".mode-active .press-time input").Id));
	}

	[Fact]
	public async Task APressInAnExpression_FollowsToo()
	{
		await using var page = await OpenAsync($$""" {{Taps}}, {{Quick}}, "computed": { "s": { "name": "Both", "type": "expression", "settings": { "condition": { "kind": "group", "of": "all", "parts": [{ "kind": "press", "how": "tapped", "source": {{Trigger}} }, { "kind": "button", "device": "right", "button": 2 }] } } } } """, "", "#tab-states");
		await page.ClickAsync("main [data-control=S]");
		var field = "#" + page.One("#state-details .press-time input").Id;
		Assert.Equal(("", "250", "from this profile"), Shown(page, field));
		await page.ChooseAsync("#state-details .press-named select", "Quick");
		await page.UntilAsync(() => Shown(page, field) == ("", "120", "from Quick"));
		await page.EnterAsync(field, "200");
		await page.UntilAsync(() => Shown(page, field).From == "only here");
		await page.ClickAsync($"{field}-back");
		await page.UntilAsync(() => Shown(page, field) == ("", "120", "from Quick"));
	}

	private const string Steps = """{ "kind": "steps", "id": "r", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "x" }, "more": { "kind": "outputButton", "output": "vjoy", "button": 20 } }""";

	[Fact]
	public async Task StepsOfAnAxis_HaveTheMarginInPercentOfTheTravel()
	{
		await using var page = await OpenAsync(""" "defaults": [{ "type": "zoneSettings", "values": { "margin": 0.03, "pulseMs": 80 } }] """, Steps);
		Assert.Equal(("", "3", "from this profile"), Shown(page, "#steps-margin"));
		Assert.Equal(("", "80", "from this profile"), Shown(page, "#steps-pulse"));
		Assert.False(page.Has("#steps-named"));
		await page.CardAsync("#steps-margin-from");
		Assert.Contains("3 % of the travel, counts", page.Card, StringComparison.Ordinal);

		// The steps have the distance in the file, and what goes to the defaults is the part of the travel.
		await page.EnterAsync("#steps-margin", "5");
		await page.UntilAsync(() => Route<StepsRouteDto>(page).Margin == 0.1);
		await page.MenuAsync("#steps-margin-from");
		await page.ChooseInMenuAsync("Use for the whole profile");
		await page.UntilAsync(() => Route<StepsRouteDto>(page).Margin is null && Edited(page).Defaults!.Value[0].Values!["margin"]!.GetValue<double>() == 0.05);
		Assert.Equal(("", "5", "from this profile"), Shown(page, "#steps-margin"));
	}

	[Fact]
	public async Task StepsOfAnAxis_TakeNamedSettings()
	{
		await using var page = await OpenAsync(""" "namedSettings": { "slow": { "type": "zoneSettings", "name": "Slow", "values": { "pulseMs": 400 } } } """, Steps);
		await page.ChooseAsync("#steps-named", "Slow");
		await page.UntilAsync(() => Route<StepsRouteDto>(page).Settings == "slow");
		Assert.Equal(("", "400", "from Slow"), Shown(page, "#steps-pulse"));
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Route<StepsRouteDto>(page).Settings is null);
	}

	[Fact]
	public async Task ThePauseOfAMacro_FollowsToo()
	{
		await using var page = await OpenAsync(""" "namedSettings": { "slow": { "type": "macroTimes", "name": "Slow", "values": { "pauseMs": 900, "heldMs": 90 } } } """,
			$$"""{ "kind": "macro", "id": "r", "layer": "main", "source": {{Trigger}}, "onPress": [{ "kind": "wait", "durationMs": 30 }], "repeat": { "how": "whileHeld" } }""");
		Assert.Equal("usual", Shown(page, "#macro-pause").From);
		await page.ChooseAsync("#macro-settings", "Slow");
		await page.UntilAsync(() => Route<MacroRouteDto>(page).Repeat!.Settings == "slow");
		Assert.Equal(("", "900", "from Slow"), Shown(page, "#macro-pause"));

		await page.ClickAsync("#macro-press-add");
		await page.FillAsync("#picker-text", "Wait the time of “Slow”");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Route<MacroRouteDto>(page).OnPress is [WaitDto, WaitHeldDto { Settings: "slow" }]);
	}

	/// <summary>As one step that taps, nobody would see that it has settings of its own.</summary>
	[Theory]
	[InlineData("", 1)]
	[InlineData(""", "settings": "slow" """, 3)]
	public async Task ATapWithNamedSettings_ShowsItsWait(string settings, int count)
	{
		await using var page = await OpenAsync(""" "namedSettings": { "slow": { "type": "macroTimes", "name": "Slow", "values": { "heldMs": 90 } } } """,
			$$"""{ "kind": "macro", "id": "r", "layer": "main", "source": {{Trigger}}, "onPress": [{ "kind": "press", "output": "vjoy", "button": 5 }, { "kind": "waitHeld"{{settings}} }, { "kind": "release", "output": "vjoy", "button": 5 }] }""");
		Assert.Equal(count, ModeSteps.Count(Route<MacroRouteDto>(page).OnPress));
		Assert.Equal(count == 3, page.Text("aside").Contains("the time of “Slow” 90 ms", StringComparison.Ordinal));
	}

	/// <summary>The same zone on an axis from -1 to 1 and on one from 0 to 1.</summary>
	[Theory]
	[InlineData("center", "0.02")]
	[InlineData("min", "0.01")]
	public async Task TheMarginOfAZone_IsAPartOfTheTravel(string neutral, string counts)
	{
		await using var page = await OpenAsync($$"""
			"devices": { "stick": { "name": "Stick", "axes": { "x": { "neutral": { "kind": "{{neutral}}" } } } } },
			"computed": { "s": { "name": "Zone", "type": "axisZone", "settings": { "axis": { "kind": "axis", "device": "stick", "axis": "x" }, "min": 0.2, "max": 0.5 } } }
			""", "", "#tab-states");
		await page.ClickAsync("main [data-control=S]");
		var field = "#" + page.One("#state-details .zone-tap input").Id;
		Assert.Equal(("", counts, "usual"), Shown(page, field));
		await page.CardAsync($"{field}-from");
		Assert.Contains($"1 % of the travel, here {counts}", page.Card, StringComparison.Ordinal);
		// Typed as it is there, whatever part of the travel that is.
		await page.EnterAsync(field, "0.05");
		await page.UntilAsync(() => Edited(page).Computed!["s"].Settings["margin"]?.GetValue<double>() == 0.05);
		Assert.Equal(("0.05", counts, "only here"), Shown(page, field));
	}

	/// <summary>In percent, and without a slider for the whole of it.</summary>
	[Fact]
	public async Task TheMarginForTheProfile_IsInPercent()
	{
		await using var page = await OpenAsync("", Steps, "#tab-profile");
		await page.ClickAsync("#custom-defaults-profile-zoneSettings");
		const string margin = ".defaults-fields [data-setting=margin]";
		Assert.Equal("Margin of an axis, %", page.Text($"{margin} label"));
		Assert.False(page.Has($"{margin} input[type=range]"));
		Assert.Equal("1", page.One($"{margin} input")["placeholder"]);
		await page.EnterAsync($"{margin} input", "2.5");
		await page.UntilAsync(() => Edited(page).Defaults is [{ Values: { } values }] && values["margin"]!.GetValue<double>() == 0.025);
		Assert.Contains("margin of an axis 2.5 %", page.Text("#custom-defaults-profile-zoneSettings"), StringComparison.Ordinal);
	}
}
