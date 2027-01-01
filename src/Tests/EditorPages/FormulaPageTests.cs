using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A state made of others, buttons, modes and axes, as a formula.</summary>
public sealed class FormulaPageTests
{
	private const string Id = "#custom-computed-ready-settings-condition", Field = $"{Id}-formula";

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(string more = "")
	{
		var host = new EditorHost("", Change("Formula", $$""" "computed": { {{more}}{{ExpressionPageTests.Ready}} } """)).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-states");
		await page.ClickAsync(page.All("main .row.ctl").First(static row => row["data-control"] == "READY"));
		await page.ClickAsync($"{Id}-as-formula");
		return (page, run);
	}

	private static string Shown(EditorPage page) => page.One(Field).Value.Replace('\u00a0', ' ');

	private static string Stored(EditorPage page) => page.Host.Edited("formula") is var profile && profile.Computed?.Values.Single(static source => source.Type == BuiltInSources.Expression) is { } state
		? ExpressionText.Describe(profile, BuiltInSources.ConditionIn(state)!) : "";

	private static Task UntilAsync(EditorPage page, string stored) => page.UntilAsync(() => Stored(page) == stored);

	private static string Offers(EditorPage page) => string.Join('|', page.All(".offer").Select(static offer => offer.All(".nm").First().Text));

	private static async Task EmptyAsync(EditorPage page)
	{
		await page.FocusAsync(Field);
		await page.FillAsync(Field, "");
	}

	[Fact]
	public async Task TheFormula_HasWhatTheListHas()
	{
		var (page, run) = await OpenAsync();
		await using var closes = page;
		Assert.Equal("not [Gear down] and ([Brake lever] < 0.2 or [Landing])", Shown(page));
		Assert.False(page.Has(".offers"));
		Assert.Equal("andnotor", string.Concat(page.All(".formula-text .kw").Select(static word => word.Text).Order()));
		// What is true now is underlined, a comparison as a whole.
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		run.SetComputed("gear", true);
		run.Move("left", InputAbstractions.Axis.Slider1, -1.0);
		await page.UntilAsync(() => string.Concat(page.All(".formula-text .yes").Select(static piece => piece.RawText)).Replace('\u00a0', ' ') == "[Gear down][Brake lever] < 0.2");
		await page.ClickAsync($"{Id}-as-list");
		Assert.Equal(5, page.All(".term").Count);
		// The next expression is shown in the same way.
		await page.ClickAsync($"{Id}-as-formula");
		await page.PassAsync(2000);
		await page.ReloadAsync();
		Assert.True(page.Has(Field));
	}

	[Fact]
	public async Task WhatIsTyped_IsCompleted()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await EmptyAsync(page);
		Assert.Contains("Gear down", Offers(page), StringComparison.Ordinal);
		Assert.Equal("choose a value", page.Text(".formula-text .ghost"));
		await page.TypeAsync("brake");
		Assert.Equal("Brake lever", Offers(page));
		await page.PressAsync("Tab");
		Assert.Equal("[Brake lever] ", Shown(page));
		Assert.Equal("<|>", Offers(page));
		await page.PressAsync("ArrowDown", "Enter");
		Assert.Equal("[Brake lever] > ", Shown(page));
		Assert.Contains("Compare Brake lever with a number", page.Text(".offers"), StringComparison.Ordinal);
		Assert.Contains("Twist", Offers(page), StringComparison.Ordinal);
		Assert.DoesNotContain("Gear down", Offers(page), StringComparison.Ordinal);
		// The last one without a mistake stays until then.
		Assert.Equal("not Gear down and (Brake lever < 0.2 or Landing)", Stored(page));
		await page.TypeAsync("0.5 ");
		await UntilAsync(page, "Brake lever > 0.5");
		Assert.Equal("and|or", Offers(page));
		await page.TypeAsync("a");
		await page.PressAsync("Enter");
		await page.TypeAsync("pinky or ");
		Assert.Equal("[Brake lever] > 0.5 and [Pinky] or ", Shown(page));
		await page.TypeAsync("LeftStick.tri");
		Assert.Equal("Left trigger", Offers(page));
		await page.PressAsync("Enter");
		await UntilAsync(page, "(Brake lever > 0.5 and Pinky) or Left trigger");
		// It can be over here, so Tab goes on.
		await page.PressAsync("Tab");
		Assert.NotEqual(Field[1..], page.FocusedId);
		Assert.Equal("([Brake lever] > 0.5 and [Pinky]) or [Left trigger]", Shown(page));
	}

	[Fact]
	public async Task Enter_EndsIt_AndShiftEnterBeginsALine()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await EmptyAsync(page);
		await page.TypeAsync("pinky or (brakelever > 0.5)");
		Assert.Equal("[Pinky] or ([Brake lever] > 0.5)", Shown(page));
		await page.PressAsync("Shift+Enter");
		Assert.Equal("[Pinky] or ([Brake lever] > 0.5)", Shown(page).TrimEnd('\n'));
		await page.PressAsync("Enter");
		Assert.Equal("[Pinky] or [Brake lever] > 0.5", Shown(page));
		Assert.False(page.Has(".offers"));
		Assert.Equal(Field[1..], page.FocusedId);
		await UntilAsync(page, "Pinky or Brake lever > 0.5");
	}

	[Fact]
	public async Task ANumberAlone_NeedsASign()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await EmptyAsync(page);
		await page.TypeAsync("pinky and 0.5");
		Assert.False(page.Has(".formula-problem"));
		Assert.False(page.Has(".formula-text .wrong"));
		await page.TypeAsync(" ");
		Assert.Equal("<|>", Offers(page));
		await page.PressAsync("Escape");
		Assert.True(page.Has(".formula-problem"));
	}

	[Fact]
	public async Task ARange_IsTyped_AndTurnedAround()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await EmptyAsync(page);
		await page.TypeAsync("0.5 ");
		await page.PressAsync("Enter");
		Assert.Equal("0.5 < ", Shown(page));
		await page.TypeAsync("twist");
		Assert.DoesNotContain("Pinky", Offers(page), StringComparison.Ordinal);
		await page.PressAsync("Enter");
		Assert.Equal("and|or|<", Offers(page));
		await UntilAsync(page, "Twist > 0.5");
		await page.TypeAsync("<= 0.2");
		await page.PressAsync("Escape");
		await page.ClickAsync(".formula-problem button");
		Assert.Equal("0.2 < [Twist] <= 0.5", Shown(page).Trim());
		await UntilAsync(page, "0.2 < Twist ≤ 0.5");
	}

	/// <summary>Its formula would read like a part of this one.</summary>
	[Fact]
	public async Task AnExpressionWithoutAName_IsCalledByItsNumber()
	{
		const string other = """
			"other": { "type": "expression", "settings": { "condition": { "kind": "group", "of": "any", "parts": [ { "kind": "button", "device": "left", "button": 1 }, { "kind": "button", "device": "left", "button": 11 } ] } } },
			"broken": { "type": "expression", "settings": { "condition": { "kind": "mode", "layer": "gone" } } },
			""";
		var (page, _) = await OpenAsync(other);
		await using var closes = page;
		await EmptyAsync(page);
		var offer = page.All(".offer").Single(static offer => offer.All(".nm").First().Text == "Left trigger or Pinky");
		var name = offer.All(".nm").Last().Text;
		Assert.Matches("^Expression [0-9]$", name);
		Assert.Single(page.All(".offer .offer-now.bad"), static now => now.Text == "to fix");
		await page.ClickAsync(offer);
		Assert.Equal($"[{name}] ", Shown(page));
		Assert.Equal("Left trigger or Pinky", page.One(".formula-tips [title]")["title"]);
		await page.ClickAsync(".formula-tips [title]");
		Assert.Contains("Pinky", Offers(page), StringComparison.Ordinal);
		await page.PressAsync("Escape", "Enter");
		await page.ClickAsync($"{Id}-as-list");
		var part = page.One(".term-what > .pick-what");
		Assert.Equal((name, "Left trigger or Pinky"), (part.Text, part["title"]));
		// The list says briefly as well where it is used.
		Assert.Matches("state Expression [0-9]", page.All("main .row.ctl").Select(static row => row.Text).Single(text => text.StartsWith(name, StringComparison.Ordinal)));
	}

	[Fact]
	public async Task AMistake_IsSaid_AndTheLastFormulaStays()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await EmptyAsync(page);
		await page.TypeAsync("gaerdown");
		Assert.False(page.Has(".offers"));
		Assert.Contains("There is no “gaerdown”.", page.Text(".formula-problem"), StringComparison.Ordinal);
		Assert.Contains("The last formula without an error stays in use.", page.Text(".formula-problem"), StringComparison.Ordinal);
		Assert.Equal("gaerdown", page.Text(".formula-text .wrong"));
		Assert.Equal("not Gear down and (Brake lever < 0.2 or Landing)", Stored(page));
		await page.ClickAsync(".formula-problem button");
		Assert.Equal("[Gear down]", Shown(page));
		await UntilAsync(page, "Gear down");
		Assert.Equal(Field[1..], page.FocusedId);
	}

	[Fact]
	public async Task ABox_IsOneThing()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		// A click into it selects it and shows what could stand there.
		await page.ClickAtAsync(Field, 7);
		Assert.Equal((4, 15), page.RangeIn(Field));
		Assert.Contains("Landing", Offers(page), StringComparison.Ordinal);
		Assert.DoesNotContain("Twist", Offers(page), StringComparison.Ordinal);
		await page.ClickAsync(page.All(".offer").First(static offer => offer.Text.Contains("Landing", StringComparison.Ordinal)));
		await UntilAsync(page, "not Landing and (Brake lever < 0.2 or Landing)");
		Assert.Equal("not [Landing] and ([Brake lever] < 0.2 or [Landing])", Shown(page));
		// Arrows step over it, and it goes as a whole.
		await page.PressAsync("Escape");
		await page.ClickAtAsync(Field, 13);
		await page.PressAsync("ArrowLeft");
		Assert.Equal((4, 4), page.RangeIn(Field));
		await page.PressAsync("ArrowRight");
		Assert.Equal((13, 13), page.RangeIn(Field));
		await page.PressAsync("Backspace");
		Assert.Equal("not  and ([Brake lever] < 0.2 or [Landing])", Shown(page));
		Assert.Equal("not Landing and (Brake lever < 0.2 or Landing)", Stored(page));
		// Two boxes after the mistake are still boxes.
		Assert.Equal(2, page.All(".formula-text .first").Count);
	}

	[Fact]
	public async Task AWord_CountsWhenTheCaretHasLeftIt()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await EmptyAsync(page);
		// "a" is a key, and the first letter of what somebody wants to write.
		await page.TypeAsync("a");
		await page.PassAsync(1000);
		Assert.Equal("not Gear down and (Brake lever < 0.2 or Landing)", Stored(page));
		Assert.False(page.Has(".formula-text .wrong"));
		await page.TypeAsync(" ");
		await UntilAsync(page, "A key");
	}

	[Theory]
	[InlineData("landing", "Landing")]
	[InlineData("pink", "Pinky")]
	public async Task Tab_TakesWhatIsCalledSo_AndNotWhatOnlyContainsIt(string typed, string expected)
	{
		var (page, _) = await OpenAsync(""" "lights": { "type": "buttonState", "name": "No Pinky, no Landing", "settings": { "button": { "kind": "button", "device": "left", "button": 2 }, "how": "held" } }, """);
		await using var closes = page;
		await EmptyAsync(page);
		await page.TypeAsync(typed);
		await page.PressAsync("Tab");
		await UntilAsync(page, expected);
		Assert.Equal($"[{expected}]", Shown(page).Trim());
	}

	[Fact]
	public async Task CtrlZ_TakesBackTheText_AndThenTheProfile()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await EmptyAsync(page);
		await page.TypeAsync("pinky and trigger ");
		await UntilAsync(page, "Pinky and Trigger");
		await page.PressAsync("Ctrl+z");
		Assert.Equal("[Pinky] and trigger", Shown(page));
		await page.PressAsync("Ctrl+z", "Ctrl+z", "Ctrl+z");
		Assert.Equal("", Shown(page));
		await page.PressAsync("Ctrl+z");
		Assert.Equal("not [Gear down] and ([Brake lever] < 0.2 or [Landing])", Shown(page));
		await UntilAsync(page, "not Gear down and (Brake lever < 0.2 or Landing)");
		await page.PressAsync("Ctrl+y", "Ctrl+y");
		Assert.Equal("pinky", Shown(page));
	}

	[Fact]
	public async Task WhatIsPressed_IsOffered()
	{
		var (page, run) = await OpenAsync();
		await using var closes = page;
		await EmptyAsync(page);
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		run.Press("right", 18, true);
		await page.UntilAsync(() => page.Has(".offer.cur") && page.Text(".offer.cur").StartsWith("Hat east", StringComparison.Ordinal));
		Assert.StartsWith("Detected", page.All(".offers > .in")[0].Text, StringComparison.Ordinal);
		await page.PressAsync("Enter");
		await UntilAsync(page, "Hat east");
	}

	[Fact]
	public async Task TheOtherSpelling_CanBeChosen()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await page.DoAsync("Settings: formulas");
		await page.ChooseAsync("#settings-formulas", "&&, ||, !");
		await page.ClickAsync("#settings-close");
		Assert.Equal("![Gear down] && ([Brake lever] < 0.2 || [Landing])", Shown(page));
		await page.PassAsync(2000);
		await page.ReloadAsync();
		Assert.Equal("![Gear down] && ([Brake lever] < 0.2 || [Landing])", Shown(page));
	}
}
