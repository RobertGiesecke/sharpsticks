using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Numbers that an extension measures: in the formula of a rule, in the tree, and in the lists.</summary>
public sealed class MeasuredValuePageTests
{
	private const string Kinds =
		"""
		{ "type": "demo.value", "category": "source", "output": "value", "package": "Demo.Game", "label": "Demo Game value", "properties": [{ "name": "field", "value": "text", "required": true }],
		  "entries": [
		    { "name": "CrimeStat", "group": "You", "values": { "field": "crime" }, "number": { "whole": true, "from": 0, "to": 5 } },
		    { "name": "Height over ground", "group": "Flight", "values": { "field": "height" }, "number": { "unit": "m", "from": 0, "to": 200 } }] },
		{ "type": "demo.old", "category": "source", "output": "axis", "centered": false, "package": "Demo.Game", "label": "Demo Game axis", "properties": [{ "name": "field", "value": "text", "required": true }],
		  "entries": [{ "name": "Crimes of before", "group": "You", "values": { "field": "before" }, "unit": "x" }] },
		{ "type": "demo.state", "category": "source", "output": "button", "package": "Demo.Game", "label": "Demo Game state", "properties": [{ "name": "field", "value": "text", "required": true }],
		  "entries": [{ "name": "Landed", "group": "Flight", "values": { "field": "landed" } }] },
		{ "type": "demo.lamp", "category": "valueOutput", "package": "Demo.Game", "label": "Lamp", "shown": { "name": "value", "value": "integer", "required": true, "min": 0, "max": 9 }, "properties": [] }
		""";

	private const string Lamp = """
		"valueOutputs": [{ "id": "lamp", "type": "demo.lamp", "package": "Demo.Game", "values": {}, "rules": [
		  { "id": "red", "when": { "kind": "input", "source": { "kind": "group", "of": "all", "parts": [{ "kind": "button", "device": "left", "button": 1 }] } }, "value": 9 }] }]
		""";

	private const string Crime = """ "crime": { "type": "demo.value", "package": "Demo.Game", "name": "Crime", "settings": { "field": "crime" } }, "height": { "type": "demo.value", "package": "Demo.Game", "name": "Height", "settings": { "field": "height" } } """;
	private const string Field = "#rule-0-condition-formula";

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(string computed = "")
	{
		var host = new EditorHost(Kinds, Change("Numbers", $$"""{{Lamp}}, "computed": { {{computed}} }, "packages": [{ "id": "Demo.Game", "version": "1.0.0" }] """)).With(Connected);
		var run = new LiveRun(host) { IsWatch = true, ComputedValues = ["crime", "height"] };
		return (await EditorPage.OpenAsync(host), run);
	}

	private static async Task OpenRuleAsync(EditorPage page)
	{
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);
		await page.ClickAsync("#rule-0-when");
		await page.ClickAsync("#rule-0-condition-as-formula");
		await page.FocusAsync(Field);
		await page.FillAsync(Field, "");
	}

	private static string Waits(EditorPage page) => page.Host.Edited("numbers") is var profile && profile.ValueOutputs!.Value[0].Rules.OrEmpty() is [{ When: InputConditionDto { Source: var source } }]
		? ProfileJson.Write(profile) is var text && source is not null ? text[text.IndexOf("\"when\"", StringComparison.Ordinal)..] : "" : "";

	/// <summary>Only with the keyboard, and the game isn't even running.</summary>
	[Fact]
	public async Task CrimeStat_IsTyped_TakenAndCompared()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await OpenRuleAsync(page);
		await page.TypeAsync("crimes");
		await page.UntilAsync(() => page.All(".offer").Count == 2);
		// Enter takes the one that can be compared. Of the other, all of the reason is there, and not what it says now.
		Assert.Equal("CrimeStat", page.One(".offer.cur .nm").Text);
		var refused = page.One(".offer.refused");
		Assert.Equal("This extension only gives it as an axis.", refused.One(".offer-why").Text);
		Assert.Empty(refused.All(".offer-now"));
		await page.PressAsync("Enter");
		Assert.Equal("[Demo Game.CrimeStat] ", page.One(Field).Value.Replace('\u00a0', ' '));
		Assert.Equal("<|>|=|<>", string.Join('|', page.All(".offer").Select(static offer => offer.All(".nm").First().Text)));
		await page.TypeAsync("> ");
		Assert.Contains("Compare CrimeStat with a number, usually 0 to 5", page.Text("#rule-0-condition-says"), StringComparison.Ordinal);
		// What is in use is still the button, and says so.
		Assert.False(page.Has("#rule-0-condition-waits"));
		await page.TypeAsync("2");
		Assert.Equal("Press Enter to use it.", page.Text("#rule-0-condition-waits"));
		await page.PressAsync("Enter");
		Assert.False(page.Has("#rule-0-condition-waits"));
		await page.UntilAsync(() => Waits(page).Contains("\"number\": 2", StringComparison.Ordinal));
		Assert.False(page.Has("#to-fix"));

		// Nothing was added to the profile for it.
		Assert.DoesNotContain("\"computed\": {", ProfileJson.Write(page.Host.Edited("numbers")), StringComparison.Ordinal);
	}

	/// <summary>Only what fits in its place is listed, beginning with what is there. Choosing that changes nothing.</summary>
	[Fact]
	public async Task AClickOnAValue_BeginsWithIt_AndListsWhatFits()
	{
		var (page, _) = await OpenAsync(Crime);
		await using var closes = page;
		await OpenRuleAsync(page);
		await page.TypeAsync("[Height] > 150 and [Demo Game.Landed] and [Trigger] and [Landing]");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Waits(page).Contains("\"number\": 150", StringComparison.Ordinal));
		var (text, waits) = (page.One(Field).Value, Waits(page));

		// A number: no state, no button, and no mode.
		await page.ClickAsync(page.All("aside .formula-box")[0]);
		Assert.Equal("Height", page.One(".offer.cur .nm").Text);
		Assert.Equal(["Crime", "Height"], page.All(".offer").Select(static offer => offer.All(".nm").First().Text));
		await page.PressAsync("Enter");
		Assert.False(page.Has(".offer"));
		Assert.Equal((text, waits), (page.One(Field).Value, Waits(page)));

		// Something that is true or false: no number, and no axis.
		foreach (var (box, name) in ((int, string)[])[(1, "Landed"), (2, "Trigger"), (3, "Landing")])
		{
			await page.ClickAsync(page.All("aside .formula-box")[box]);
			Assert.Equal(name, page.One(".offer.cur .nm").Text);
			string[] names = [..page.All(".offer").Select(static offer => offer.All(".nm").First().Text)];
			Assert.Contains("Landed", names);
			Assert.Contains("Landing", names);
			Assert.DoesNotContain("Crime", names);
			Assert.DoesNotContain("CrimeStat", names);
			Assert.DoesNotContain("Brake lever", names);
			await page.ClickAsync(".offer.cur");
			Assert.False(page.Has(".offer"));
			Assert.Equal((text, waits), (page.One(Field).Value, Waits(page)));
		}

		// Another one, from where it is.
		await page.ClickAsync(page.All("aside .formula-box")[0]);
		await page.TypeAsync("crimestat");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.One(Field).Value.StartsWith("[Crime]", StringComparison.Ordinal));
	}

	/// <summary>The same card as at its name anywhere else, also in a formula that is only shown.</summary>
	[Fact]
	public async Task AValue_HasItsCard_ButNotWhileSomebodyTypes()
	{
		var (page, _) = await OpenAsync(Crime);
		await using var closes = page;
		await OpenRuleAsync(page);
		await page.TypeAsync("[Height] > 150 and [Landing]");
		await page.PressAsync("Enter");
		await page.HoverAsync(page.All("aside .formula-box")[0]);
		Assert.False(page.Has("#control-card"));
		await page.PassAsync(450);
		Assert.Equal("Height", page.Text("#control-card .card-title"));
		await page.HoverAsync(page.All("aside .formula-box")[1]);
		await page.PassAsync(450);
		Assert.Equal("Landing", page.Text("#control-card .card-title"));
		await page.FocusAsync(Field);
		await page.TypeAsync(" ");
		Assert.False(page.Has("#control-card"));
	}

	/// <summary>The card says what it is now, and goes on saying it. Nobody has asked for those values before.</summary>
	[Fact]
	public async Task ACard_SaysTheValueOfNow()
	{
		var (page, run) = await OpenAsync(Crime);
		await using var closes = page;
		await OpenRuleAsync(page);
		await page.TypeAsync("[Height] > 150 and [Landing]");
		await page.PressAsync("Enter");
		await page.HoverAsync(page.All("aside .formula-box")[0]);
		await page.PassAsync(450);
		await page.UntilAsync(() => page.Has("#control-card") && run.Asked[^1].Controls);
		run.MoveComputed("height", 1966.0);
		await page.UntilAsync(() => Now() == "1966 m");
		run.MoveComputed("height", null);
		await page.UntilAsync(() => Now() == "no data");
		await page.HoverAsync(page.All("aside .formula-box")[1]);
		await page.PassAsync(450);
		await page.UntilAsync(() => page.Text("#control-card .card-title") == "Landing" && Now() == "false");

		string Now() => page.Has("#control-card [data-line=Now]") ? page.Text("#control-card [data-line=Now]").Trim() : "";
	}

	/// <summary>Also those that the profile doesn't read yet.</summary>
	[Fact]
	public async Task TheStatesOfAnExtension_SayInTheListWhatTheyAreNow()
	{
		var (page, run) = await OpenAsync();
		await using var closes = page;
		run.Offers = [("demo.value", "Demo.Game", [OfferedState.Number, OfferedState.NoData]), ("demo.old", "Demo.Game", [OfferedState.NoData]), ("demo.state", "Demo.Game", [OfferedState.On])];
		await OpenRuleAsync(page);
		await page.TypeAsync("landed");
		await page.UntilAsync(() => page.Text(".offer .offer-now") == "true");
		run.Offers[2].Values[0] = OfferedState.Off;
		run.SendOffers();
		await page.UntilAsync(() => page.Text(".offer .offer-now") == "false");
	}

	/// <summary>The profile calls it "How high". Who types the game's word for it finds it too.</summary>
	[Fact]
	public async Task ANamedValue_IsFoundByTheNameOfTheGameToo()
	{
		var (page, _) = await OpenAsync(Crime.Replace("\"name\": \"Height\"", "\"name\": \"How high\"", StringComparison.Ordinal));
		await using var closes = page;
		await OpenRuleAsync(page);
		await page.TypeAsync("height");
		await page.UntilAsync(() => page.Has(".offer.cur"));
		Assert.Contains("How high", page.Text(".offer.cur"), StringComparison.Ordinal);
		Assert.Contains("Height over ground", page.Text(".offer.cur"), StringComparison.Ordinal);
		await page.PressAsync("Enter");
		Assert.Equal("[How high] ", page.One(Field).Value.Replace('\u00a0', ' '));
	}

	/// <summary>The extension is named only if something else has the name too, and a long comparison isn't broken inside.</summary>
	[Theory]
	[InlineData("", "CrimeStat")]
	[InlineData(""" "other": { "type": "demo.value", "package": "Demo.Game", "name": "CrimeStat", "settings": { "field": "before" } } """, "CrimeStatDemo Game")]
	public async Task ARowOfTheList_NamesTheExtension_OnlyWhereItHasTo(string computed, string row)
	{
		var (page, _) = await OpenAsync(computed);
		await using var closes = page;
		await OpenRuleAsync(page);
		await page.FillAsync(Field, "[Demo Game.CrimeStat] > 2 and 10 < [Demo Game.Height over ground] < 120.5");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Waits(page).Contains("120.5", StringComparison.Ordinal));
		await page.ClickAsync("#rule-0-condition-as-list");
		Assert.Equal([row, "Height over ground"], page.All(".term-what").Select(static what => what.Text.Trim()));
		await page.ClickAsync("#rule-0-condition-as-formula");
		Assert.Equal(["[Demo Game.CrimeStat] > 2", "and", "10 < [Demo Game.Height over ground] < 120.5"], page.One(Field).Value.Split(' ').Select(static part => part.Replace('\u00a0', ' ')));
	}

	[Fact]
	public async Task AUnit_StandsBehindTheLastNumber_AndInTheTree()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await OpenRuleAsync(page);
		await page.TypeAsync("height");
		await page.PressAsync("Enter");
		await page.TypeAsync("< 50");
		Assert.Equal("m", page.Text(".formula-text .unit").Trim());
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Waits(page).Contains("\"number\": 50", StringComparison.Ordinal));
		await page.ClickAsync("#rule-0-condition-as-list");
		await page.UntilAsync(() => page.Has(".term-unit"));
		Assert.Equal("m", page.Text(".term-unit"));
		Assert.Equal("50", page.One(".term input[id$=-number]").Value);
	}

	[Fact]
	public async Task TheLists_HaveTheNumber_AndNoBar()
	{
		var (page, run) = await OpenAsync(Crime);
		await using var closes = page;
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Computed]");
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		run.MoveComputed("crime", 3);
		run.MoveComputed("height", 61.4);
		await page.UntilAsync(() => page.All(".live-number").Any(static number => number.Text == "61 m"));
		var row = page.All("main .row.ctl").Single(static row => row["data-control"] == "CRIME");
		Assert.Equal("3", row.One(".live-number").Text);
		Assert.Empty(row.All(".live-bar"));
		Assert.Contains("Value", row.Text, StringComparison.Ordinal);
		await page.ClickAsync(row);
		Assert.Equal("A whole number, usually 0 to 5.", page.Text("#computed-value"));
		// It is lost, and not 0.
		run.MoveComputed("height", null);
		await page.UntilAsync(() => page.All("main .row.ctl").Single(static row => row["data-control"] == "HEIGHT").One(".live-number").Text.Length == 0);
	}

	/// <summary>Each time that a part is complete, the rule is stored and the page drawn again. What is typed next still goes to the end.</summary>
	[Fact]
	public async Task TypingGoesOn_WhileTheRuleIsStored()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await OpenRuleAsync(page);
		await page.TypeAsync("[Trigger] or [Pinky] or [Demo Game.Landed] or [Gimbal button]");
		Assert.Equal("[Trigger] or [Pinky] or [Demo Game.Landed] or [Gimbal button]", page.One(Field).Value.Replace('\u00a0', ' '));
	}

	/// <summary>The extension is only there where two things have the same name.</summary>
	[Theory]
	[InlineData("", "Landed or Height over ground < 50 m")]
	[InlineData(""" "other": { "type": "demo.old", "package": "Demo.Game", "name": "Landed", "settings": { "field": "before" } } """, "Demo Game.Landed or Height over ground < 50 m")]
	public async Task AListNamesWhatARuleReads_WithoutTheExtension(string computed, string expected)
	{
		var (page, _) = await OpenAsync(computed);
		await using var closes = page;
		await OpenRuleAsync(page);
		await page.TypeAsync("[Demo Game.Landed] or [Demo Game.Height over ground] < 50");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Waits(page).Contains("\"number\": 50", StringComparison.Ordinal));
		Assert.Contains(expected, page.Text("#controls .row.ctl"), StringComparison.Ordinal);
		// A line breaks before "or", not inside of the comparison.
		Assert.Contains("ground]\u00a0<\u00a050", await ReopenedAsync(), StringComparison.Ordinal);

		async Task<string> ReopenedAsync()
		{
			await page.ClickAsync("#rule-0-condition-as-list");
			await page.ClickAsync("#rule-0-condition-as-formula");
			return page.One(Field).Value;
		}
	}

	/// <summary>A number that is in a name too is still a number.</summary>
	[Fact]
	public async Task ANumberBehindASign_IsNeverTakenForAName()
	{
		var (page, _) = await OpenAsync(Crime.Replace("\"name\": \"Height\"", "\"name\": \"2 up\"", StringComparison.Ordinal));
		await using var closes = page;
		await OpenRuleAsync(page);
		await page.TypeAsync("crime");
		await page.PressAsync("Enter");
		await page.TypeAsync("> ");
		Assert.Contains("2 up", page.Text(".offers"), StringComparison.Ordinal);
		await page.TypeAsync("2");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Waits(page).Contains("\"number\": 2", StringComparison.Ordinal));
		Assert.Equal("[Crime] > 2", page.One(Field).Value.Replace('\u00a0', ' ').Trim());
	}

	/// <summary>Also of one that the profile doesn't read yet.</summary>
	[Fact]
	public async Task TheListBelowTheFormula_HasTheNumberOfNow()
	{
		var (page, run) = await OpenAsync();
		await using var closes = page;
		run.Offers = [("demo.value", "Demo.Game", [OfferedState.Number, OfferedState.Number])];
		run.OfferedNumber = 33;
		await OpenRuleAsync(page);
		await page.TypeAsync("height");
		await page.UntilAsync(() => page.Text(".offer.cur").Contains("33 m", StringComparison.Ordinal));
		run.Offers = [("demo.value", "Demo.Game", [OfferedState.Number, OfferedState.NoData])];
		run.SendOffers();
		await page.UntilAsync(() => page.Text(".offer.cur").Contains("no data", StringComparison.Ordinal));
		await page.PressAsync("Escape");
		await page.UntilAsync(() => run.Asked[^1].Extensions.IsEmpty);
	}

	[Fact]
	public async Task TheListOfTheExtension_HasTheUnitToo()
	{
		var (page, run) = await OpenAsync();
		await using var closes = page;
		run.Offers = [("demo.value", "Demo.Game", [OfferedState.Number, OfferedState.Number])];
		run.OfferedNumber = 12.5;
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All(".ctl-devices .b").Single(static tab => tab.Text == "Demo Game"));
		await page.UntilAsync(() => page.Text("#controls").Contains("13 m", StringComparison.Ordinal));
	}

	/// <summary>A route needs an axis, so the values stand below those, and choosing one makes an axis.</summary>
	[Fact]
	public async Task WhatNeedsAnAxis_MakesOneFromAValue()
	{
		var (page, _) = await OpenAsync(Crime);
		await using var closes = page;
		await page.ClickAsync("#tab-routes");
		await page.PressAsync("Insert");
		await page.UntilAsync(() => page.Has("#picker"));
		Assert.Contains("Make an axis from…", page.Text("#pick-list"), StringComparison.Ordinal);
		var rows = page.All("#picker .pick-row").Select(static row => row.Text).ToList();
		var first = rows.FindIndex(static row => row.EndsWith("Value", StringComparison.Ordinal));
		Assert.True(first > 0);
		Assert.DoesNotContain(rows[first..], static row => row.EndsWith("Axis", StringComparison.Ordinal));
		await page.FillAsync("#picker-text", "height over");
		Assert.Contains("Make an axis from…", page.Text("#pick-list"), StringComparison.Ordinal);
		// The output is asked next, as for any other axis.
		await page.PressAsync("Enter");
		Assert.True(page.Has("#picker"));
		await page.FillAsync("#picker-text", "roll");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Host.Edited("numbers").Computed?.Values.Any(static source => source.Type == BuiltInSources.ValueAxis) == true);
		var profile = page.Host.Edited("numbers");
		var (id, axis) = profile.Computed!.Single(static entry => entry.Value.Type == BuiltInSources.ValueAxis);
		Assert.Contains(profile.Routes!.Value, route => route is AxisRouteDto { Source: ComputedAxisSourceDto { Source: var source } } && source == id);
		Assert.Equal([new(0, 0), new(200, 1)], BuiltInSources.PointsIn(axis)!.Value);
		// The axis reads it directly: no entry for the value.
		Assert.DoesNotContain(profile.Computed!, static entry => entry.Value.Type == "demo.value" && !DirectSources.IsDirect(entry.Key) && entry.Key is not ("crime" or "height"));
	}
}
