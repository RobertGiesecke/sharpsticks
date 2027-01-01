using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Rules of an output that go from one value to another along an axis.</summary>
public sealed class AxisRulePageTests
{
	private const string Kinds =
		"""
		{ "type": "contoso.glow", "category": "valueOutput", "label": "Glow",
		  "shown": { "name": "value", "value": "parts", "required": true, "preview": "color", "parts": [
		      { "name": "red", "value": "enum", "required": false, "default": "off", "followsAxis": true, "options": ["off", "half", "full"] },
		      { "name": "green", "value": "enum", "required": false, "default": "off", "followsAxis": true, "options": ["off", "half", "full"] },
		      { "name": "blinks", "value": "bool", "required": false, "default": false }],
		    "previews": { "off,off,false": "#000000", "off,half,false": "#008000", "off,full,false": "#00FF00", "half,off,false": "#800000", "half,half,false": "#808000", "half,full,false": "#80FF00", "full,off,false": "#FF0000", "full,half,false": "#FF8000", "full,full,false": "#FFFF00" } },
		  "properties": [] },
		{ "type": "globals.dpi", "category": "valueOutput", "label": "Mouse speed", "shown": { "name": "value", "value": "integer", "required": true, "default": 800, "min": 100, "max": 3200, "step": 100, "followsAxis": true }, "properties": [] },
		{ "type": "globals.gauge", "category": "valueOutput", "label": "Gauge", "shown": { "name": "value", "value": "integer", "required": true, "min": 0, "max": 9 }, "properties": [] }
		""";

	private const string Lever = """ "along": { "kind": "axis", "device": "left", "axis": "slider1" } """;
	private const string Trigger = """{ "kind": "input", "source": { "kind": "button", "device": "left", "button": 1 } }""";
	private const string InGimbals = """{ "kind": "mode", "layer": "gimbals" }""";
	private const string Fade = $$"""{ "id": "fade", {{Lever}}, "value": { "green": "full" }, "highEnd": { "red": "full" } }""";

	private static ProfileDocument Profile(string type, params string[] rules) =>
		Change("Lights", $$""" "valueOutputs": [{ "id": "glow", "type": "{{type}}", "values": {}, "rules": [{{string.Join(", ", rules)}}] }] """);

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(ProfileDocument profile, bool isRunning = false)
	{
		var host = new EditorHost(Kinds, profile) { IsRunning = isRunning }.With(Connected);
		var run = new LiveRun(host);
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-outputs");
		await page.UntilAsync(() => page.Has("[data-device=Extensions]"));
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);
		if (isRunning)
		{
			await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);
		}

		return (page, run);
	}

	private static OutputRuleDto[] Edited(EditorPage page) => [..page.Host.Edited("lights").ValueOutputs.OrEmpty().Single().Rules.OrEmpty()];
	private static string? Shows(EditorPage page) => page.One("#value-output .shown-light")["data-shows"];

	/// <summary>Only axes are offered, the mouse isn't, and then the first end is the next question.</summary>
	[Fact]
	public async Task FollowAnAxis_AsksForTheAxis_AndThenForTheLowEnd()
	{
		var (page, _) = await OpenAsync(Profile("contoso.glow"));
		await using var _1 = page;
		Assert.Equal("Choose an axis, and what to show along it.", page.One("#rule-follow")["title"]);

		await page.ClickAsync("#rule-follow");
		string[] offered = [..page.All("#pick-list .pick-row .nm").Select(static name => name.Text)];
		Assert.Contains("Brake lever", offered);
		Assert.DoesNotContain("Left trigger", offered);
		Assert.DoesNotContain(offered, static name => name.StartsWith("Move", StringComparison.Ordinal));
		await page.ClickAsync(page.All("#pick-list .pick-row").First(static row => row.One(".nm").Text == "Brake lever"));

		await page.UntilAsync(() => Edited(page) is [{ Along: DeviceAxisSourceDto { Device: "left", Axis: Axis.Slider1 }, When: null, HighEnd: not null }]);
		Assert.Equal("Brake lever", page.Text("#rule-0-when"));
		await page.UntilAsync(() => page.Has("#custom-valueOutputs-0--rules-0--value-red"));
		await page.ChooseAsync("#custom-valueOutputs-0--rules-0--value-red", "Full");
		await page.UntilAsync(() => Edited(page)[0] is var rule && rule.Value!["red"]?.ToString() == "full" && rule.HighEnd!["red"]?.ToString() != "full");
	}

	/// <summary>It has plain zones, and two of them from the beginning.</summary>
	[Fact]
	public async Task WhatCantFade_GetsZonesWithoutAFade()
	{
		var (page, _) = await OpenAsync(Profile("globals.gauge"));
		await using var _1 = page;
		await page.ClickAsync("#rule-follow");
		await page.ClickAsync(page.All("#pick-list .pick-row").First(static row => row.One(".nm").Text == "Brake lever"));

		await page.UntilAsync(() => Edited(page) is [{ Value: null, HighEnd: null, Zones: [{ From: -1.0, To: 0.0, FadeTo: null }, { From: 0.0, To: 1.0, FadeTo: null }] }]);
		await page.UntilAsync(() => page.Has("#rule-0-along-zones"));
		Assert.False(page.Has("#rule-0-along-fade"));
		await page.EnterAsync("#rule-0-along-zones", "3");
		await page.UntilAsync(() => Edited(page)[0].Zones is { Length: 3 });
		Assert.False(page.Has("#to-fix"), page.Has("#to-fix") ? page.Text("#to-fix") : null);
	}

	/// <summary>The steps are those of the device, so a strip of three colors has hard edges.</summary>
	[Fact]
	public async Task TheStrip_HasTheStepsOfTheDevice_AndSaysFromWhatToWhat()
	{
		var (page, _) = await OpenAsync(Profile("contoso.glow", Fade));
		await using var _1 = page;

		var style = page.One("#rule-0 .swatch-pick .along-strip")["style"]!;
		Assert.Equal(["#00FF00", "#808000", "#FF0000"], System.Text.RegularExpressions.Regex.Matches(style, "#[0-9A-F]{6}").Select(static match => match.Value));
		Assert.Equal("Red off → full, green full → off", page.One("#rule-0-ends")["title"]);
		// The device never decides, and there is no rule below that would have to say so.
		Assert.False(page.Has("#rule-else"));
		Assert.False(page.Has("#rule-0-along"));
	}

	/// <summary>It says so at the rule that is never used, and nowhere else.</summary>
	[Fact]
	public async Task BelowAnAxisThatAlwaysCounts_TheRuleSaysWhyItIsNeverUsed()
	{
		var (page, _) = await OpenAsync(Profile("contoso.glow", Fade, $$"""{ "id": "other", "when": {{Trigger}}, "value": { "red": "half" } }"""));
		await using var _1 = page;

		Assert.Equal("Never used: Brake lever above always counts.", page.Text("#rule-1 .rule-problem"));
		Assert.False(page.Has("#rule-0 .rule-problem"));
	}

	/// <summary>The live color is another one, so the text has to say which end that is. A closed end is still the one that was looked at.</summary>
	[Fact]
	public async Task TheTest_IsForTheEndThatWasOpenedLast()
	{
		var (page, _) = await OpenAsync(Profile("contoso.glow", Fade), isRunning: true);
		await using var _1 = page;
		await page.ClickAsync("#rule-0-ends");
		await page.UntilAsync(() => page.Text("#output-test-state") == "Low end: Green full");

		await page.ClickAsync(page.All("#rule-0-along .along-end .swatch-pick")[1]);
		Assert.Equal("High end: Red full", page.Text("#output-test-state"));
		await page.ClickAsync(page.All("#rule-0-along .along-end .swatch-pick")[1]);
		Assert.Equal("High end: Red full", page.Text("#output-test-state"));
	}

	/// <summary>What belongs to the whole rule is there once, and both ends get it.</summary>
	[Fact]
	public async Task Opened_BothEndsCanBeChangedAndSwapped_AndTheRestIsThereOnce()
	{
		var (page, _) = await OpenAsync(Profile("contoso.glow", Fade));
		await using var _1 = page;
		await page.ClickAsync("#rule-0-ends");
		Assert.Equal("no data", page.Text("#rule-0-now"));

		await page.ClickAsync("#rule-0-along-swap");
		await page.UntilAsync(() => Edited(page)[0] is var rule && rule.Value!["red"]?.ToString() == "full" && rule.HighEnd!["green"]?.ToString() == "full");
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Edited(page)[0].Value!["green"]?.ToString() == "full");

		await page.ClickAsync(page.All("#rule-0-along .along-end .swatch-pick")[1]);
		Assert.False(page.Has("#custom-valueOutputs-0--rules-0--value-red"));
		await page.ChooseAsync("#custom-valueOutputs-0--rules-0--highEnd-green", "Half");
		await page.UntilAsync(() => Edited(page)[0].HighEnd!["green"]?.ToString() == "half");

		Assert.Equal(2, page.All("#rule-0-along input[type=checkbox]").Count());
		await page.ClickAsync(page.All("#rule-0-along input[type=checkbox]").Single(static box => box["id"] != "rule-0-along-fade"));
		await page.UntilAsync(() => Edited(page)[0] is var rule && rule.Value!["blinks"]?.ToString() == "true" && rule.HighEnd!["blinks"]?.ToString() == "true");
	}

	[Fact]
	public async Task OnlyWhile_TakesAConditionAndGivesItBack()
	{
		var (page, _) = await OpenAsync(Profile("contoso.glow", Fade));
		await using var _1 = page;
		await page.ClickAsync("#rule-0-ends");
		Assert.Equal("Always", page.Text("#rule-0-along-only"));

		await page.ClickAsync("#rule-0-along-only");
		await page.ClickAsync(page.All("#pick-list .pick-row").First(static row => row.One(".nm").Text == "Left trigger"));
		await page.UntilAsync(() => Edited(page)[0].When is InputConditionDto);
		Assert.Equal("Left trigger", page.Text("#rule-0-along-only"));
		// Now the device decides again while it isn't held.
		Assert.True(page.Has("#rule-else"));
		Assert.Contains("Brake lever while Left trigger", page.One("#controls .row.ctl").Text, StringComparison.Ordinal);

		await page.ClickAsync("#rule-0-along-always");
		await page.UntilAsync(() => Edited(page)[0].When is null);
		Assert.False(page.Has("#rule-else"));
	}

	/// <summary>The color, the mark and the text follow the lever, and without data the next rule gets its turn.</summary>
	[Fact]
	public async Task WhileItRuns_TheLightAndTheMarkFollowTheAxis()
	{
		var (page, run) = await OpenAsync(Profile("contoso.glow", Fade, $$"""{ "id": "red", "when": {{InGimbals}}, "value": { "red": "half" } }"""), isRunning: true);
		await using var _1 = page;
		await page.ClickAsync("#rule-0-ends");
		Assert.Contains("never", page.One("#rule-1")["class"], StringComparison.Ordinal);

		run.Move("left", Axis.Slider1, -1.0);
		await page.UntilAsync(() => Shows(page) == "#00FF00");
		run.Move("left", Axis.Slider1, 0.0);
		await page.UntilAsync(() => Shows(page) == "#808000");
		Assert.StartsWith("M194 ", page.One("#rule-0-along-at")["d"], StringComparison.Ordinal);
		Assert.Equal("#808000", page.Text("#rule-0-now"));
		Assert.NotNull(page.One("#rule-0 > .live-dot")["data-counts"]);
		run.Move("left", Axis.Slider1, 1.0);
		await page.UntilAsync(() => Shows(page) == "#FF0000");

		run.Enter("gimbals");
		run.Unplug("left");
		await page.UntilAsync(() => Shows(page) == "#800000");
		Assert.Equal("no data", page.Text("#rule-0-now"));
		Assert.NotNull(page.One("#rule-1 > .live-dot")["data-counts"]);
	}

	[Fact]
	public async Task ANumber_SaysItsTwoEnds_AndWhereItIsNow()
	{
		var (page, run) = await OpenAsync(Profile("globals.dpi", $$"""{ "id": "slow", {{Lever}}, "when": {{Trigger}}, "value": 1600, "highEnd": 400 }"""), isRunning: true);
		await using var _1 = page;
		Assert.Equal("1600 → 400", page.Text("#rule-0-ends"));

		await page.ClickAsync("#rule-0-ends");
		run.Press("left", 1);
		run.Move("left", Axis.Slider1, 0.1);
		await page.UntilAsync(() => page.Text("#rule-0-now") == "900");
		Assert.Equal("900", page.Text("#value-output .shown-value"));
		Assert.StartsWith("M212.2 ", page.One("#rule-0-along-at")["d"], StringComparison.Ordinal);
		await page.EnterAsync(page.All("#rule-0-along .along-end")[1].One("input[type=number]")["id"] is { } id ? $"#{id}" : "", "200");
		await page.UntilAsync(() => Edited(page)[0].HighEnd!.ToString() == "200");
	}

	private const string Zones = $$"""{ "id": "zones", {{Lever}}, "zones": [{ "from": -1, "to": 0, "value": { "red": "full" } }, { "from": 0.5, "to": 1, "value": { "green": "half" }, "fadeTo": { "green": "full" } }] }""";

	/// <summary>A fade becomes plain values, and one zone over the whole axis is stored as it always was.</summary>
	[Fact]
	public async Task MoreZones_DivideTheFade_AndEachHasItsOwnValue()
	{
		var (page, _) = await OpenAsync(Profile("contoso.glow", Fade));
		await using var _1 = page;
		await page.ClickAsync("#rule-0-ends");
		Assert.Equal("1", page.One("#rule-0-along-zones").Value);

		await page.EnterAsync("#rule-0-along-zones", "4");
		await page.UntilAsync(() => Edited(page)[0] is { Value: null, HighEnd: null, Zones.Length: 4 });
		Assert.Equal(["-1 -0.5", "-0.5 0", "0 0.5", "0.5 1"], Edited(page)[0].Zones!.Value.Select(static zone => FormattableString.Invariant($"{zone.From} {zone.To}")));
		Assert.All(Edited(page)[0].Zones!.Value, static zone => Assert.Null(zone.FadeTo));
		Assert.Equal(4, page.All("#rule-0-along-bar [data-fill]").Count());

		await page.EnterAsync("#rule-0-along-from", "-0.8");
		await page.UntilAsync(() => Edited(page)[0].Zones!.Value[0].From == -0.8);
		// Now there is a place where the next one counts.
		Assert.True(page.Has("#rule-else"));
		await page.ClickAsync("#rule-0-along-equal");
		await page.UntilAsync(() => Edited(page)[0].Zones!.Value[0].From == -1.0);

		await page.EnterAsync("#rule-0-along-zones", "1");
		await page.ClickAsync("#rule-0-along-fade");
		await page.UntilAsync(() => Edited(page)[0] is { Value: not null, HighEnd: not null, Zones: null });
	}

	[Fact]
	public async Task TheKeys_SelectAnotherZone_AndItsValuesAreThere()
	{
		var (page, _) = await OpenAsync(Profile("contoso.glow", Zones));
		await using var _1 = page;
		Assert.Equal("−1 to 0: Red full; 0.5 to 1: Green half → full", page.One("#rule-0-ends")["title"]);
		await page.ClickAsync("#rule-0-ends");
		Assert.Equal("0", page.One("#rule-0-along-to").Value);
		Assert.Single(page.All("#rule-0-along .along-end"));

		await page.FocusAsync("#rule-0-along-bar");
		await page.PressAsync("ArrowRight");
		await page.UntilAsync(() => page.One("#rule-0-along-from").Value == "0.5");
		Assert.Equal(2, page.All("#rule-0-along .along-end").Count());
		await page.ClickAsync(page.All("#rule-0-along .along-end .swatch-pick")[1]);
		await page.ChooseAsync("#custom-valueOutputs-0--rules-0--zones-1--fadeTo-red", "Full");
		await page.UntilAsync(() => Edited(page)[0].Zones!.Value[1].FadeTo!["red"]?.ToString() == "full");
		Assert.Equal("full", Edited(page)[0].Zones!.Value[0].Value["red"]?.ToString());
	}

	private const string Four = $$"""{ "id": "four", {{Lever}}, "zones": [{ "from": -1, "to": -0.5, "value": { "red": "full" } }, { "from": -0.5, "to": 0, "value": { "red": "half", "green": "half" }, "fadeTo": { "green": "full" } }, { "from": 0, "to": 0.5, "value": { "red": "full", "blinks": true } }, { "from": 0.5, "to": 1, "value": { "green": "full" } }] }""";

	/// <summary>Opens the rule and selects the zones from one to another, as on the bar.</summary>
	private static async Task SelectAsync(EditorPage page, int first, int last)
	{
		await page.FocusAsync("#rule-0-along-bar");
		await page.PressAsync("Home");
		for (var zone = 0; zone < last; zone++)
		{
			await page.PressAsync(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowRight", ShiftKey = zone >= first });
		}
	}

	private static string Values(EditorPage page, bool isFadeTo = false) => string.Join(" ", Edited(page)[0].Zones!.Value.Select(zone => (isFadeTo ? zone.FadeTo : zone.Value)?.ToJsonString().Replace("\"", string.Empty) ?? "-"));

	/// <summary>Each fades by itself. The ones that do already keep what they fade to, and one undo takes all of it back.</summary>
	[Fact]
	public async Task SeveralZones_FadeTogether()
	{
		var (page, _) = await OpenAsync(Profile("contoso.glow", Four));
		await using var _1 = page;
		await page.ClickAsync("#rule-0-ends");
		await SelectAsync(page, 0, 2);
		await page.UntilAsync(() => page.Text("#rule-0-along-range") == "−1 to 0.5");
		Assert.Contains("Zones 1 to 3", page.Text("#rule-0-along"), StringComparison.Ordinal);
		Assert.False(page.Has("#rule-0-along-from"));
		Assert.Equal("Let zones 1 to 3 fade to another value", page.One("#rule-0-along-fade")["data-action"]);
		Assert.Equal(("mixed", "true", false), (page.One("#rule-0-along-fade")["aria-checked"], page.One("#rule-0-along-fade")["data-mixed"], page.One("#rule-0-along-fade").IsChecked));
		Assert.Single(page.All("#rule-0-along .along-end"));

		await page.ClickAsync("#rule-0-along-fade");
		await page.UntilAsync(() => Values(page, true) == "{red:full} {green:full} {red:full,blinks:true} -");
		Assert.Equal((null, null, true), (page.One("#rule-0-along-fade")["aria-checked"], page.One("#rule-0-along-fade")["data-mixed"], page.One("#rule-0-along-fade").IsChecked));
		Assert.Equal(2, page.All("#rule-0-along .along-end").Count());

		await page.ClickAsync("#rule-0-along-swap");
		await page.UntilAsync(() => Values(page) == "{red:full} {green:full} {red:full,blinks:true} {green:full}" && Values(page, true).Contains("{red:half,green:half}", StringComparison.Ordinal));
		await page.ClickAsync("#undo");
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Values(page, true) == "- {green:full} - -");
		await page.ClickAsync("#rule-0-along-fade");
		await page.ClickAsync("#rule-0-along-fade");
		await page.UntilAsync(() => Values(page, true) == "- - - -");
	}

	/// <summary>A field changes only its own part, and what isn't the same everywhere says so.</summary>
	[Fact]
	public async Task SeveralZones_KeepWhatWasNotChanged()
	{
		var (page, _) = await OpenAsync(Profile("contoso.glow", Four));
		await using var _1 = page;
		await page.ClickAsync("#rule-0-ends");
		await SelectAsync(page, 1, 3);
		await page.UntilAsync(() => page.Has("#rule-0-along-range"));
		var pick = page.All("#rule-0-along .along-end .swatch-pick").First();
		Assert.Equal(("Different", "what zones 2 to 4 show: Different"), (pick.Text, pick["aria-label"]));
		if (pick["aria-expanded"] != "true")
		{
			await page.ClickAsync(pick);
		}

		var green = page.All("#rule-0-along select").First(static field => field["id"]!.EndsWith("-green", StringComparison.Ordinal));
		Assert.Equal("Different", green.All("option").Single(option => option["value"] == green.Value).Text);
		await page.ChooseAsync(green, "Half");
		await page.UntilAsync(() => Values(page) == "{red:full} {red:half,green:half} {red:full,blinks:true,green:half} {green:half}");
		Assert.Equal("half", page.One($"#{green["id"]}").Value);

		// What can't fade is the same at both ends of a zone.
		var blinks = page.All("#rule-0-along input[type=checkbox]").Single(static box => box["id"] != "rule-0-along-fade");
		Assert.Equal(("mixed", false), (blinks["aria-checked"], blinks.IsChecked));
		await page.ClickAsync(blinks);
		await page.UntilAsync(() => Edited(page)[0].Zones!.Value.Skip(1).All(static zone => zone.Value["blinks"]?.ToString() == "true") && Edited(page)[0].Zones!.Value[1].FadeTo!["blinks"]?.ToString() == "true");
		Assert.Null(Edited(page)[0].Zones!.Value[0].Value["blinks"]);
	}

	[Fact]
	public async Task SeveralZonesWithANumber_SayThatItIsDifferent_AndGetTheSame()
	{
		var (page, _) = await OpenAsync(Profile("globals.dpi", $$"""{ "id": "speed", {{Lever}}, "zones": [{ "from": -1, "to": 0, "value": 400 }, { "from": 0, "to": 1, "value": 800, "fadeTo": 1600 }] }"""));
		await using var _1 = page;
		await page.ClickAsync("#rule-0-ends");
		await SelectAsync(page, 0, 1);
		await page.UntilAsync(() => page.Has("#rule-0-along-range"));
		var number = page.One("#rule-0-along .along-end input[type=number]");
		Assert.Equal(("Different", ""), (number["placeholder"], number.Value ?? ""));

		await page.EnterAsync($"#{number["id"]}", "1000");
		await page.UntilAsync(() => Edited(page)[0].Zones!.Value is [{ FadeTo: null }, { FadeTo: not null }] zones && zones.All(static zone => zone.Value.ToString() == "1000"));
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Values(page) == "400 800");
	}

	[Fact]
	public async Task InAGap_TheNextRuleCounts()
	{
		var (page, run) = await OpenAsync(Profile("contoso.glow", Zones, $$"""{ "id": "other", "when": {{InGimbals}}, "value": { "red": "half" } }"""), isRunning: true);
		await using var _1 = page;
		await page.ClickAsync("#rule-0-ends");
		run.Enter("gimbals");
		run.Move("left", Axis.Slider1, -0.5);
		await page.UntilAsync(() => Shows(page) == "#FF0000");
		run.Move("left", Axis.Slider1, 0.25);
		await page.UntilAsync(() => Shows(page) == "#800000");
		// The hatching says it.
		Assert.False(page.Has("#rule-0-now"));
		run.Move("left", Axis.Slider1, 1.0);
		await page.UntilAsync(() => Shows(page) == "#00FF00");
	}

	/// <summary>The axis is an input like one that a rule waits for.</summary>
	[Fact]
	public async Task TheAxis_SaysWhatItIsUsedFor()
	{
		var (page, _) = await OpenAsync(Profile("contoso.glow", Fade));
		await using var _1 = page;
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");

		Assert.Contains("Glow", page.All("#controls .row.ctl").Single(static row => row.Text.Contains("Brake lever", StringComparison.Ordinal)).Text, StringComparison.Ordinal);
	}

	/// <summary>Also a kind that no extension brings has a name for people.</summary>
	[Fact]
	public void AProblemOfABuiltInState_HasItsName()
	{
		var problem = new ProfileProblem { Severity = ProblemSeverity.Error, Code = "value.refused", Path = "computed.zone", Message = "'axisZone' refuses this: it's too wide." };
		Assert.Equal("Axis zone refuses this: it's too wide.", ProblemText.Message(new("lights", 1, Profile("contoso.glow")), problem));
	}

	[Fact]
	public void AChange_IsSaidInItsWords()
	{
		var before = Profile("contoso.glow", Fade);
		Assert.Equal(("Rule 1, high end", "Red full", "Red half"), Change(static rule => rule with { HighEnd = System.Text.Json.Nodes.JsonNode.Parse("""{ "red": "half" }""") }));
		Assert.Equal(("Rule 1, low end", "Green full", "Green half"), Change(static rule => rule with { Value = System.Text.Json.Nodes.JsonNode.Parse("""{ "green": "half" }""")! }));
		Assert.Equal(("Rule 1, only while", "always", "mode Gimbals"), Change(static rule => rule with { When = new LayerConditionDto { Layer = "gimbals" } }));

		(string, string?, string) Change(Func<OutputRuleDto, OutputRuleDto> change)
		{
			var after = ValueOutputEdits.ChangeRules(before, "glow", rules => rules.SetItem(0, change(rules[0])));
			using var json = System.Text.Json.JsonDocument.Parse($"[{Kinds}]");
			var work = new Workspace("lights", 1, after);
			work.SetCustom(new() { Status = CustomBuildStatus.Ok, Kinds = CustomKinds.ReadSchemas(json.RootElement) });
			var setting = Assert.Single(Assert.Single(VersionChanges.Compare(work, before, after)).Settings);
			return (setting.Name, setting.Before, setting.After);
		}
	}
}
