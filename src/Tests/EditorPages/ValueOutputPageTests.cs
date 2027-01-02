using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Outputs that show a value, such as a light with a color: their place among the outputs, their rules, and which rule counts now.</summary>
public sealed class ValueOutputPageTests
{
	internal const string Kinds =
		"""
		{ "type": "contoso.light", "category": "valueOutput", "package": "Contoso.Stick", "label": "Stick light", "description": "A light of the stick.",
		  "shown": { "name": "value", "value": "parts", "required": true, "preview": "color",
		    "grid": { "across": ["green"], "down": ["red"], "shows": true },
		    "parts": [
		      { "name": "red", "value": "enum", "required": false, "default": "off", "options": ["off", "half", "full"] },
		      { "name": "green", "value": "enum", "required": false, "default": "off", "options": ["off", "half", "full"] }],
		    "previews": { "off,off": "#000000", "off,half": "#008000", "off,full": "#00FF00", "half,off": "#800000", "half,half": "#808000", "half,full": "#80FF00", "full,off": "#FF0000", "full,half": "#FF8000", "full,full": "#FFFF00" } },
		  "test": { "red": "full", "green": "full" },
		  "properties": [
		    { "name": "stick", "value": "inputDevice", "required": true },
		    { "name": "light", "value": "integer", "required": false, "description": "1 to 4 for the grip.", "default": 1, "min": 1, "max": 5 }] },
		{ "type": "contoso.keeper", "category": "valueOutput", "package": "Contoso.Stick", "label": "Lasting light",
		  "shown": { "name": "value", "value": "parts", "required": true, "preview": "color", "parts": [
		      { "name": "red", "value": "enum", "required": false, "default": "off", "options": ["off", "half", "full"] },
		      { "name": "green", "value": "enum", "required": false, "default": "off", "options": ["off", "half", "full"] }],
		    "previews": { "off,off": "#000000", "off,half": "#008000", "off,full": "#00FF00", "half,off": "#800000", "half,half": "#808000", "half,full": "#80FF00", "full,off": "#FF0000", "full,half": "#FF8000", "full,full": "#FFFF00" } },
		  "properties": [
		    { "name": "light", "value": "integer", "required": false, "default": 1, "min": 1, "max": 5 },
		    { "name": "rest", "value": "parts", "required": false, "shownWithoutRule": true, "default": { "red": "half", "green": "off" }, "label": "Without a rule", "preview": "color", "parts": [
		      { "name": "red", "value": "enum", "required": false, "default": "off", "options": ["off", "half", "full"] },
		      { "name": "green", "value": "enum", "required": false, "default": "off", "options": ["off", "half", "full"] }] }] },
		{ "type": "globals.needle", "category": "valueOutput", "shown": { "name": "value", "value": "integer", "required": true, "min": 0, "max": 9 }, "properties": [
		    { "name": "idle", "value": "integer", "required": false, "shownWithoutRule": true, "default": 2, "min": 0, "max": 9 }] },
		{ "type": "globals.gauge", "category": "valueOutput", "shown": { "name": "value", "value": "integer", "required": true, "min": 0, "max": 9 }, "properties": [{ "name": "path", "value": "text", "required": false, "default": "" }] }
		""";

	private const string GearRules =
		"""
		"rules": [
		  { "id": "amber", "when": { "kind": "input", "source": { "kind": "button", "device": "left", "button": 1 } }, "value": { "red": "full", "green": "half" } },
		  { "id": "green", "when": { "kind": "mode", "layer": "gimbals" }, "value": { "red": "off", "green": "full" } }]
		""";

	private static string Light(string id, int number, string more) =>
		$$"""{ "id": "{{id}}", "type": "contoso.light", "package": "Contoso.Stick", "values": { "stick": "left", "light": {{number}} }{{(more.Length > 0 ? ", " + more : "")}} }""";

	private static ProfileDocument Profile(params string[] outputs) => Change("Lights",
		$$""" "packages": [{ "id": "Contoso.Stick", "version": "1.0.0" }], "valueOutputs": [{{string.Join(", ", outputs)}}] """);

	internal static ProfileDocument Gear() => Profile(Light("gear", 3, GearRules));

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(ProfileDocument profile, bool isRunning = false)
	{
		var host = new EditorHost(Kinds, profile) { IsRunning = isRunning }.With(Connected);
		var run = new LiveRun(host);
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-outputs");
		await page.UntilAsync(() => page.Has("[data-device=Extensions]"));
		await page.ClickAsync("[data-device=Extensions]");
		return (page, run);
	}

	private static async Task<(EditorPage Page, LiveRun Run)> OpenLightAsync(ProfileDocument profile, bool isRunning = false)
	{
		var (page, run) = await OpenAsync(profile, isRunning);
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);
		return (page, run);
	}

	private static ValueOutputDto Edited(EditorPage page, int index = 0) => page.Host.Edited("lights").ValueOutputs.OrEmpty().ElementAtOrDefault(index) ?? new() { Id = "", Type = "", Values = [] };
	private static string[] RuleIds(EditorPage page) => [..Edited(page).Rules.OrEmpty().Select(static rule => rule.Id)];
	private static string[] Rules(EditorPage page) => [..page.All("#value-rules .rule-when").Select(static rule => rule.Text)];
	private static string? Shows(EditorPage page) => page.One("#value-output .shown-light")["data-shows"];
	private static int Counts(EditorPage page) => page.All("#value-rules [data-counts=true]").Count;
	private static string ToFix(EditorPage page) => page.Has("#to-fix") ? page.Text("#to-fix") : "";

	[Fact]
	public async Task TheListOfOutputs_HasIt_WithWhatItsRulesWaitFor()
	{
		var (page, _) = await OpenAsync(Profile(Light("gear", 3, GearRules), Light("other", 4, """ "name": "Second light" """)));
		await using var _1 = page;

		string[] rows = [..page.All("#controls .row.ctl").Select(static row => row.Parts)];

		Assert.Equal(2, rows.Length);
		Assert.StartsWith("Stick light | Left stick, ", rows.Single(static row => row.Contains("3", StringComparison.Ordinal)), StringComparison.Ordinal);
		Assert.Contains("Left trigger", rows[0] + rows[1], StringComparison.Ordinal);
		Assert.Contains("mode Gimbals", rows[0] + rows[1], StringComparison.Ordinal);
		var second = rows.Single(static row => row.Contains("Second light", StringComparison.Ordinal));
		Assert.Contains("No rule", second, StringComparison.Ordinal);
		Assert.DoesNotContain("No route", rows[0] + rows[1], StringComparison.Ordinal);
	}

	private static async Task<(EditorPage Page, List<string> Said)> OpenToTestAsync(ProfileDocument profile, bool isRunning)
	{
		var host = new EditorHost(Kinds, profile) { IsRunning = isRunning }.With(Connected);
		_ = new LiveRun(host);
		var said = new List<string>();
		host.Instead = (request, ask) =>
		{
			if (request["type"]!.ToString() == "output.test")
			{
				said.Add(request["test"] is { } test ? $"{test["output"]!["values"]!["light"]} {test["value"]!.ToJsonString()}" : "end");
			}

			return ask();
		};
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-outputs");
		await page.UntilAsync(() => page.Has("[data-device=Extensions]"));
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);
		return (page, said);
	}

	/// <summary>It says so again and again while the button is held: the profile lets go when it hears nothing.</summary>
	[Fact]
	public async Task HoldToTest_ShowsTheRuleThatIsOpen_AtANumberThatIsntApplied_UntilTheKeyIsUp()
	{
		var (page, said) = await OpenToTestAsync(Gear(), isRunning: true);
		await using var _1 = page;
		await page.UntilAsync(() => !page.One("#output-test").IsDisabled);
		Assert.Equal("Will show: Red full, green half", page.Text("#output-test-state"));

		await page.EnterAsync("#custom-valueOutputs-0--values-light", "4");
		await page.FocusAsync("#output-test");
		await page.PressAsync(" ");
		await page.UntilAsync(() => said.Count > 2);
		Assert.Equal("true", page.One("#output-test")["aria-pressed"]);
		Assert.StartsWith("Shows: ", page.Text("#output-test-state"), StringComparison.Ordinal);
		Assert.All(said, static one => Assert.Equal("""4 {"red":"full","green":"half"}""", one));
		await page.ReleaseAsync(" ");
		await page.UntilAsync(() => said[^1] == "end");

		await page.ClickAsync(page.All("#value-rules .swatch-pick")[1]);
		await page.FocusAsync("#output-test");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => said[^1] == """4 {"red":"off","green":"full"}""");

		// Another output is opened, or the page goes to another tab: nobody is left who could let go.
		await page.ClickAsync("#tab-inputs");
		await page.UntilAsync(() => said[^1] == "end");
	}

	/// <summary>It stays there after the button is let go, until it is held again.</summary>
	[Fact]
	public async Task HoldToTest_SaysWhyTheDeviceShowsNothing()
	{
		var host = new EditorHost(Kinds, Gear()) { IsRunning = true }.With(Connected);
		var run = new LiveRun(host);
		run.Say();
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-outputs");
		await page.UntilAsync(() => page.Has("[data-device=Extensions]"));
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);
		await page.UntilAsync(() => !page.One("#output-test").IsDisabled);

		await page.FocusAsync("#output-test");
		await page.PressAsync(" ");
		run.Say((SetupPartKind.Test, "gear", "Close the other tool."));
		await page.UntilAsync(() => page.Text("#output-test-state") == "Close the other tool.");
		await page.ReleaseAsync(" ");
		run.Say();
		Assert.Equal("Close the other tool.", page.Text("#output-test-state"));
		await page.PressAsync(" ");
		Assert.StartsWith("Shows: ", page.Text("#output-test-state"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task HoldToTest_WithoutARule_ShowsWhatTheExtensionSays()
	{
		var (page, said) = await OpenToTestAsync(Profile(Light("gear", 3, "")), isRunning: true);
		await using var _1 = page;
		await page.UntilAsync(() => page.Text("#output-test-state") == "Will show: Red full, green full");
		await page.FocusAsync("#output-test");
		await page.PressAsync(" ");
		await page.UntilAsync(() => said.Contains("""3 {"red":"full","green":"full"}"""));
		await page.ReleaseAsync(" ");
		await page.UntilAsync(() => said[^1] == "end");
	}

	/// <summary>The editor doesn't choose one itself: nobody could see a light that is off.</summary>
	[Fact]
	public async Task HoldToTest_WithoutARule_NeedsOne_IfTheExtensionSaysNothing()
	{
		var (page, _) = await OpenToTestAsync(Profile("""{ "id": "g", "type": "globals.gauge", "values": { "path": "a" } }"""), isRunning: true);
		await using var _1 = page;
		await page.UntilAsync(() => page.Text("#output-test-state") == "Add a rule to test it.");
		Assert.True(page.One("#output-test").IsDisabled);
	}

	/// <summary>The button stays where it is.</summary>
	[Fact]
	public async Task HoldToTest_SaysWhyItCant()
	{
		var (page, said) = await OpenToTestAsync(Gear(), isRunning: false);
		await using var _1 = page;
		Assert.Equal((true, "Start the profile to test it."), (page.One("#output-test").IsDisabled, page.Text("#output-test-state")));
		Assert.Empty(said);

		var (other, _) = await OpenToTestAsync(Gear(), isRunning: true);
		await using var _2 = other;
		await other.UntilAsync(() => !other.One("#output-test").IsDisabled);
		await other.EnterAsync("#custom-valueOutputs-0--values-light", "9");
		Assert.Equal((true, "Its settings have a problem."), (other.One("#output-test").IsDisabled, other.Text("#output-test-state")));
	}

	/// <summary>The details stay open while the profile starts and stops.</summary>
	[Fact]
	public async Task HoldToTest_CanBeUsed_AsSoonAsTheProfileRuns()
	{
		var host = new EditorHost(Kinds, Gear()) { IsRunning = true }.With(Connected);
		host.Control!.Stop();
		_ = new LiveRun(host) { IsWatch = true };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-outputs");
		await page.UntilAsync(() => page.Has("[data-device=Extensions]"));
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);
		Assert.Equal("Start the profile to test it.", page.Text("#output-test-state"));

		host.Control.Run(Gear().Id);
		await page.UntilAsync(() => !page.One("#output-test").IsDisabled);
		host.Control.Stop();
		await page.UntilAsync(() => page.Text("#output-test-state") == "Start the profile to test it.");
	}

	/// <summary>A profile that runs without any extension has a program that doesn't have the code.</summary>
	[Fact]
	public async Task HoldToTest_OfTheFirstOutput_NeedsAnApply()
	{
		var host = new EditorHost(Kinds, Profile()) { IsRunning = true }.With(Connected);
		_ = new LiveRun(host);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-outputs");
		await page.UntilAsync(() => page.Has("[data-device=Extensions]"));
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync("#output-add");
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.One(".nm").Text == "Stick light"));
		await page.UntilAsync(() => ToFix(page) == "1 to fix");
		await page.ChooseAsync("#custom-valueOutputs-0--values-stick", "Left stick");
		await page.UntilAsync(() => page.Text("#output-test-state") == "Apply first.");
		Assert.True(page.One("#output-test").IsDisabled);
	}

	/// <summary>The app may still have to build the code when the tab is open already.</summary>
	[Fact]
	public async Task ItsGroup_IsThere_AsSoonAsTheTypesAre()
	{
		var host = new EditorHost(Kinds, Profile()) { Holds = "kinds.get" }.With(Connected);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-outputs");
		Assert.False(page.Has("[data-device=Extensions]"));

		host.LetGo();

		await page.UntilAsync(() => page.Has("[data-device=Extensions]"));
	}

	/// <summary>From an empty list to a light that works, without leaving the tab.</summary>
	[Fact]
	public async Task AddingOne_AsksForItsSettings_ThenForARule_AndThenForWhatItShows()
	{
		var (page, _) = await OpenAsync(Profile());
		await using var _1 = page;

		await page.ClickAsync("#output-add");
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.One(".nm").Text == "Stick light"));
		await page.UntilAsync(() => ToFix(page) == "1 to fix");
		await page.ChooseAsync("#custom-valueOutputs-0--values-stick", "Left stick");
		await page.UntilAsync(() => ToFix(page) == "");
		Assert.Equal("No rule yet, so the device decides.", page.Text("#rule-else .nm"));

		await page.ClickAsync("#rule-add");
		await page.ClickAsync(page.All("#pick-list .pick-row").First(static row => row.One(".nm").Text == "Left trigger"));
		Assert.Equal(["Left trigger"], Rules(page));
		// The grid is open at once, with what the extension has as its defaults.
		var plot = page.One(".palette .cg-plot");
		Assert.Equal(("3", "3", "0,0"), (plot["data-columns"], plot["data-rows"], plot["data-chosen"]));
		await page.PointerAsync($"#{plot["id"]}", "down", 5.0, x: 50.0);
		await page.PointerAsync($"#{plot["id"]}", "up", 5.0, x: 50.0);

		await page.UntilAsync(() => Edited(page) is { Rules: [{ When: InputConditionDto } rule] } && rule.Value!["green"]?.ToString() == "full" && rule.Value!["red"]?.ToString() == "off");
		Assert.Contains("#00FF00", page.One("#value-rules .swatch-pick .swatch")["style"], StringComparison.Ordinal);
		Assert.Equal(("#00FF00", "Green full"), (page.Text("#value-rules .swatch-pick .nm"), page.One("#value-rules .swatch-pick")["title"]));
	}

	[Fact]
	public async Task ARule_CanWaitForAMode()
	{
		var (page, _) = await OpenLightAsync(Gear());
		await using var _1 = page;

		await page.ClickAsync("#rule-0-when");
		await page.ClickAsync(page.All("#pick-list .pick-row").First(static row => row.One(".nm").Text == "Landing"));

		Assert.Equal(["mode Landing", "mode Gimbals"], Rules(page));
		Assert.Equal("Landing: go to this mode", page.One("#rule-0 > a.go")["aria-label"]);
		// Nothing runs, so the device shows none of that.
		Assert.True(page.Has("#rules-off"));
		await page.UntilAsync(() => Edited(page).Rules is [{ When: LayerConditionDto { Layer: "landing" } }, _]);
		await page.ClickAsync("#undo");
		Assert.Equal(["Left trigger", "mode Gimbals"], Rules(page));
	}

	/// <summary>The first rule that holds decides, a mode also counts while one below it is active, and without a rule the device decides.</summary>
	[Fact]
	public async Task TheRuleThatCountsNow_IsMarked_AndTheLightHasItsColor()
	{
		var (page, run) = await OpenLightAsync(Gear(), isRunning: true);
		await using var _1 = page;
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);
		run.Press("left", 1, false);
		await page.UntilAsync(() => Shows(page) == "nothing");
		Assert.NotNull(page.One("#rule-else .live-dot")["data-counts"]);

		run.Enter("gimbals-fine");
		await page.UntilAsync(() => Shows(page) == "#00FF00");
		Assert.NotNull(page.One("#rule-1 > .live-dot")["data-counts"]);

		run.Press("left", 1);
		await page.UntilAsync(() => Shows(page) == "#FF8000");
		Assert.NotNull(page.One("#rule-0 > .live-dot")["data-counts"]);
		Assert.Equal(1, Counts(page));
		Assert.False(page.Has("#rules-off"));
		// The list has the same light.
		Assert.Equal("#FF8000", page.One("#controls .row.ctl .shown-light")["data-shows"]);
	}

	private static string Keeper(string values = "", string rules = GearRules) =>
		$$"""{ "id": "keeper", "type": "contoso.keeper", "package": "Contoso.Stick", "values": { {{values}} }{{(rules.Length > 0 ? ", " + rules : "")}} }""";

	/// <summary>A device that keeps what it was told last: what it shows without a rule is the last line of the rules, and not a setting above them.</summary>
	[Fact]
	public async Task WhatItShowsWithoutARule_IsTheLastLine_AndIsShownWhileNoneCounts()
	{
		var (page, run) = await OpenLightAsync(Profile(Keeper()), isRunning: true);
		await using var _1 = page;
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);
		Assert.Equal("Otherwise", page.Text("#rule-else > .nm"));
		Assert.DoesNotContain("Without a rule", page.Text("#value-output"), StringComparison.Ordinal);

		run.Press("left", 1, false);
		await page.UntilAsync(() => Shows(page) == "#800000");
		Assert.NotNull(page.One("#rule-else > .live-dot")["data-counts"]);
		Assert.Equal("#800000", page.One("#controls .row.ctl .shown-light")["data-shows"]);
		run.Press("left", 1);
		await page.UntilAsync(() => Shows(page) == "#FF8000");

		// It is changed like the value of a rule.
		await page.ClickAsync("#rule-else .swatch-pick");
		await page.ChooseAsync("#custom-valueOutputs-0--values-rest-red", "Full");
		await page.UntilAsync(() => Edited(page).Values["rest"]?["red"]?.ToString() == "full" && Edited(page).Values["rest"]?["green"]?.ToString() == "off");
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Edited(page).Values["rest"] is null);
	}

	[Fact]
	public async Task WhatItShowsWithoutARule_IsSentOnlyWhileTheProfileRuns()
	{
		var (page, _) = await OpenLightAsync(Profile(Keeper("\"rest\": { \"red\": \"full\", \"green\": \"full\" }")));
		await using var _1 = page;
		Assert.EndsWith("running, so nothing is sent.", page.Text("#rules-off"), StringComparison.Ordinal);
		await page.ClickAsync("#rule-1-remove");
		await page.ClickAsync("#rule-0-remove");
		Assert.Equal("No rule yet, so nothing is sent.", page.Text("#rules-none"));
	}

	[Fact]
	public async Task ANumberWithoutARule_HasItsOwnField()
	{
		var (page, run) = await OpenLightAsync(Profile("""{ "id": "needle", "type": "globals.needle", "values": {}, "rules": [ { "id": "a", "when": { "kind": "input", "source": { "kind": "button", "device": "left", "button": 1 } }, "value": 7 } ] }"""), isRunning: true);
		await using var _1 = page;
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);
		run.Press("left", 1, false);
		await page.UntilAsync(() => page.One("#value-output .shown-value")["data-shows"] == "2");
		await page.EnterAsync("#rule-else input", "4");
		await page.UntilAsync(() => page.One("#value-output .shown-value")["data-shows"] == "4" && Edited(page).Values["idle"]?.ToString() == "4");
	}

	/// <summary>Two entries for one light can't both decide, whatever they show without a rule.</summary>
	[Fact]
	public async Task WhatItShowsWithoutARule_MakesNoOtherOutputOfIt()
	{
		var (page, _) = await OpenAsync(Profile(Keeper(), Keeper("\"rest\": { \"red\": \"full\" }", "").Replace("\"keeper\"", "\"second\"", StringComparison.Ordinal)));
		await using var _1 = page;
		await page.UntilAsync(() => ToFix(page) == "1 to fix");
	}

	[Fact]
	public async Task Rules_AreMovedAndCopied_WithTheKeysOfTheSteps()
	{
		var (page, _) = await OpenLightAsync(Gear());
		await using var _1 = page;

		await page.FocusAsync("#rule-0-grip");
		await page.PressAsync("Alt+ArrowDown");
		Assert.Equal(["mode Gimbals", "Left trigger"], Rules(page));
		Assert.Equal("rule-1-grip", page.FocusedId);
		await page.PressAsync("Alt+ArrowDown");
		await page.UntilAsync(() => RuleIds(page) is ["green", "amber"]);

		await page.PressAsync("Ctrl+d");
		Assert.Equal(["mode Gimbals", "Left trigger", "Left trigger"], Rules(page));
		await page.UntilAsync(() => RuleIds(page) is ["green", "amber", not "amber"]);
		await page.ClickAsync("#rule-0-remove");
		Assert.Equal(["Left trigger", "Left trigger"], Rules(page));
	}

	[Fact]
	public async Task ThePalette_IsUsedWithArrows_AndClosedWithEscape()
	{
		var (page, _) = await OpenLightAsync(Gear());
		await using var _1 = page;
		var pick = page.One("#rule-1 .swatch-pick")["id"];
		await page.ClickAsync($"#{pick}");
		Assert.Equal("2,0", page.One(".cg-plot")["data-chosen"]);

		await page.FocusAsync($"#{pick}-grid-plot");
		await page.PressAsync("ArrowLeft");
		Assert.Equal("1,0", page.One(".cg-plot")["data-chosen"]);
		await page.UntilAsync(() => Edited(page).Rules!.Value[1].Value!["green"]?.ToString() == "half");
		await page.PressAsync("Escape");
		Assert.False(page.Has(".palette"));
		Assert.Equal(pick, page.FocusedId);
	}

	/// <summary>Only one list of rules can decide about a light.</summary>
	[Fact]
	public async Task TheSameOneTwice_IsAProblem_AndEachLeadsToTheOther()
	{
		var (page, _) = await OpenAsync(Profile(Light("gear", 3, GearRules), Light("again", 3, """ "name": "Again" """)));
		await using var _1 = page;
		await page.UntilAsync(() => ToFix(page) != "");

		await page.ClickAsync("#to-fix");
		await page.ClickAsync(".row.problem");
		var first = page.One("#value-output")["data-control"];
		await page.ClickAsync("#value-output-other");
		var second = page.One("#value-output")["data-control"];
		Assert.NotEqual(first, second);
		await page.ClickAsync("#value-output-other");
		Assert.Equal(first, page.One("#value-output")["data-control"]);
	}

	[Fact]
	public async Task AnInputOfARule_SaysWhatItIsUsedFor()
	{
		var (page, _) = await OpenAsync(Gear());
		await using var _1 = page;
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");

		var row = page.All("#controls .row.ctl").Single(static row => row.Text.Contains("Left trigger", StringComparison.Ordinal)).Text;
		Assert.Contains("Stick light 3", row, StringComparison.Ordinal);
		// It is a light of this device.
		Assert.DoesNotContain("Left stick", row, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AnInputOfAnotherDevice_SaysWhichDeviceTheLightIsOn()
	{
		var gear = ProfileEditor.ValueOutputEdits.ChangeRules(Gear(), "gear", static rules => rules.SetItem(0, rules[0] with { When = new InputConditionDto { Source = new DeviceButtonSourceDto { Device = "right", Button = 9 } } }));
		var (page, _) = await OpenAsync(gear);
		await using var _1 = page;
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Right stick']");

		var row = page.One("#controls [data-control='Button 9']");
		Assert.Contains("Left stick ·", row.One(".ctl-use-device").Text, StringComparison.Ordinal);
		Assert.Contains("Stick light 3", row.One(".ctl-use-name").Text, StringComparison.Ordinal);
		await page.ClickAsync("#controls [data-control='Button 9']");
		Assert.Contains("Rule of Stick light 3, Left stick", page.Text("aside"), StringComparison.Ordinal);
	}

	/// <summary>Its rules would otherwise wait for a mode that nobody can enter.</summary>
	[Fact]
	public void DeletingAMode_TakesItsRulesAlong()
	{
		var document = ProfileEditor.ModeEdits.Delete(Gear(), "gimbals");

		Assert.Equal(["amber"], document.ValueOutputs!.Value[0].Rules!.Value.Select(static rule => rule.Id));
	}

	[Fact]
	public void AChangeOfARule_IsSaidAsAWhole()
	{
		var before = Gear();
		var after = ProfileEditor.ValueOutputEdits.ChangeRules(before, "gear", static rules => rules.SetItem(1, rules[1] with { Value = System.Text.Json.Nodes.JsonNode.Parse("""{ "red": "half", "green": "half" }""")! }));
		using var json = System.Text.Json.JsonDocument.Parse($"[{Kinds}]");
		var work = new Workspace("lights", 1, after);
		work.SetCustom(new() { Status = CustomBuildStatus.Ok, Kinds = CustomKinds.ReadSchemas(json.RootElement) });

		var item = Assert.Single(VersionChanges.Compare(work, before, after));
		Assert.Equal(("Outputs", "Stick light: Left stick, light 3"), (item.Kind, item.Name));
		var setting = Assert.Single(item.Settings);
		Assert.Equal(("Rule 2, shows", "Green full", "Red half, green half"), (setting.Name, setting.Before, setting.After));
		Assert.NotNull(item.Place);
	}

	/// <summary>A value without parts has a plain field in its rule.</summary>
	[Fact]
	public async Task AValueThatIsANumber_HasItsFieldInTheRule_AndStandsWhereALightHasItsColor()
	{
		var (page, run) = await OpenLightAsync(Profile("""{ "id": "gauge", "type": "globals.gauge", "values": {}, "rules": [{ "id": "one", "when": { "kind": "mode", "layer": "main" }, "value": 4 }] }"""), isRunning: true);
		await using var _1 = page;

		await page.EnterAsync("#rule-0 input[type=number]", "7");

		await page.UntilAsync(() => Edited(page).Rules!.Value[0].Value!.ToString() == "7");
		run.Enter("main");
		await page.UntilAsync(() => page.Text("#value-output .shown-value") == "7");
		Assert.Equal("7", page.Text("#controls .row.ctl .shown-value"));
		Assert.False(page.Has(".palette"));
	}

	[Fact]
	public async Task OneWhoseExtensionIsGone_KeepsItsRules()
	{
		var page = await EditorPage.OpenAsync(new EditorHost("""{ "type": "globals.lamp", "category": "output", "properties": [] }""", Gear()).With(Connected));
		await using var _1 = page;
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);

		Assert.Equal(["Left trigger", "mode Gimbals"], Rules(page));
		Assert.Equal(2, page.All("#value-rules .rule-value").Count(static value => value.Text == "kept"));
		await page.ClickAsync("#rule-0-remove");
		await page.UntilAsync(() => Edited(page).Rules is [{ Value: { } kept }] && kept["green"]?.ToString() == "full");
	}
}
