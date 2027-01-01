using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>An expression in the places that can have a button too: a mode, the rule of an output, and the input of a route.</summary>
public sealed class ConditionPageTests
{
	private const string Field = "#mode-condition-formula";
	private const string Both = """{ "kind": "group", "of": "all", "parts": [{ "kind": "button", "device": "left", "button": 1 }, { "kind": "compare", "value": { "kind": "axis", "device": "left", "axis": "slider1" }, "sign": "greater", "number": 0.2 }] }""";

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(string parts = "", string mode = "landing", string kinds = "")
	{
		var host = new EditorHost(kinds, Change("Condition", parts)).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync($"[data-mode={mode}]");
		return (page, run);
	}

	private static string When(EditorPage page, string mode = "landing")
	{
		var profile = page.Host.Edited("condition");
		return string.Join(", ", ModeTree.Controls(profile, mode).Select(control => $"{(control is HoldLayerDto { Inverted: true } ? "unless " : "")}{ExpressionText.Describe(profile, control.Source)}"));
	}

	private static string[] Rows(EditorPage page) => [..page.All("#picker .pick-row .nm").Select(static name => name.Text)];
	private static string Chosen(EditorPage page) => page.One("#picker .pick-row[aria-selected=true] .nm").Text;

	[Fact]
	public async Task TheExpression_IsTheFirstLine_ButEnterTakesWhatFits()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await page.ClickAsync("#mode-button-0");
		Assert.Equal(PickerExpressions.CustomText, Rows(page)[0]);
		// What the mode has now.
		Assert.Equal("Pinky", Chosen(page));
		await page.FillAsync("#picker-text", "left trigger");
		Assert.Equal(PickerExpressions.CustomText, Rows(page)[0]);
		Assert.Equal("Left trigger", Chosen(page));
		// Nothing else can be meant by these two.
		await page.FillAsync("#picker-text", "custom");
		Assert.Equal(PickerExpressions.CustomText, Chosen(page));
		await page.FillAsync("#picker-text", "trigger and twist > 0.5");
		Assert.Equal(PickerExpressions.CustomText, Chosen(page));
	}

	/// <summary>The formula is stored when it is complete. Until then the mode keeps its button.</summary>
	[Fact]
	public async Task AMode_KeepsItsButton_UntilTheFormulaHasNoMistake()
	{
		var (page, _) = await OpenAsync(mode: "gimbals");
		await using var closes = page;
		await page.ClickAsync("#mode-button-0");
		await page.FillAsync("#picker-text", "trigger and ");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has(Field));
		// The next part is the question, and not "and" again.
		await page.UntilAsync(() => page.Has(".offer"));
		Assert.DoesNotContain(page.All(".offer .nm"), static offer => offer.Text == "and");
		Assert.Equal(Field[1..], page.FocusedId);
		Assert.Equal("trigger and", page.One(Field).Value.Trim());
		Assert.Equal("Gimbal button", When(page, "gimbals"));
		Assert.Contains("Gimbal button stays", page.Text("#mode-condition-open"), StringComparison.Ordinal);

		await page.FillAsync(Field, "[Left trigger] and [Brake lever] > 0.5");
		await page.UntilAsync(() => When(page, "gimbals") == "Left trigger and Brake lever > 0.5");
		Assert.False(page.Has("#mode-condition-open"));
		Assert.Equal("[Left trigger] and [Brake lever] > 0.5", page.One("#mode-button-0")["aria-label"]!.Replace('\u00a0', ' '));
		Assert.Contains("while", page.One("[data-mode=gimbals]").Text, StringComparison.Ordinal);

		await page.FillAsync(Field, "[Left trigger] and");
		Assert.Equal("Left trigger and Brake lever > 0.5", When(page, "gimbals"));
	}

	/// <summary>It isn't a button, so it can't be one that several modes share.</summary>
	[Fact]
	public async Task AModeInACycle_SaysWhyItCantHaveOne()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await page.ClickAsync("#mode-button-0");
		Assert.Contains("Make a state", page.All("#picker .pick-row")[0].Text, StringComparison.Ordinal);
		await page.PressAsync("Escape");

		await page.ClickAsync("[aria-label='Remove button']");
		await page.ClickAsync("#mode-button-0");
		await page.ClickAsync(page.All("#picker .pick-row")[0]);
		await page.FillAsync(Field, "not [Left trigger] and [Gimbals]");
		await page.UntilAsync(() => When(page) == "not Left trigger and Gimbals");
		await page.ChooseAsync(".mode-active select", "unless");
		await page.UntilAsync(() => When(page) == "unless not Left trigger and Gimbals");
	}

	[Fact]
	public async Task AnExpression_BecomesAState_AndAStateIsCopiedBack()
	{
		var (page, _) = await OpenAsync($$""" "layerControls": [{ "kind": "hold", "id": "h", "source": {{Both}}, "layer": "landing" }] """);
		await using var closes = page;
		await page.ClickAsync("#mode-button-0");
		await page.ClickAsync("#mode-condition-state");
		await page.UntilAsync(() => page.Host.Edited("condition") is { Computed.Count: 1, LayerControls: [{ Source: ComputedButtonSourceDto }] });
		Assert.False(page.Has("#mode-condition"));

		await page.ClickAsync("#tab-states");
		await page.ClickAsync(page.All("main .row.ctl").First(static row => row.Text.Contains("Left trigger", StringComparison.Ordinal)));
		Assert.Equal("Copy into Landing", page.Text("[data-copy-to]"));
		await page.ClickAsync("[data-copy-to]");
		await page.UntilAsync(() => page.Host.Edited("condition").LayerControls is [{ Source: GroupSourceDto }]);
		Assert.Single(page.Host.Edited("condition").Computed!);
		Assert.True(page.Has("#mode-condition"));
	}

	[Fact]
	public async Task EachInput_SaysThatTheModeUsesIt_AndNobodyHoldsAnExpression()
	{
		var (page, _) = await OpenAsync($$""" "layerControls": [{ "kind": "hold", "id": "g", "source": { "kind": "button", "device": "left", "button": 2 }, "layer": "gimbals" }, { "kind": "hold", "id": "h", "source": {{Both}}, "layer": "landing" }] """);
		await using var closes = page;
		Assert.Contains("If Gimbals is active too, Landing wins.", page.Text(".mode-wins"), StringComparison.Ordinal);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");
		Assert.Contains("mode Landing", page.All("#controls .row.ctl").Single(static row => row.Text.Contains("Brake lever", StringComparison.Ordinal)).Text, StringComparison.Ordinal);
	}

	/// <summary>On the Routes tab nothing else asks what the devices report.</summary>
	[Fact]
	public async Task WhatIsTrueNow_IsMarkedAtTheMode()
	{
		var (page, run) = await OpenAsync(mode: "gimbals");
		await using var closes = page;
		await page.ClickAsync("#mode-button-0");
		await page.FillAsync("#picker-text", "[Left trigger] and [Brake lever] > 0.2");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => When(page, "gimbals").Contains("Brake lever", StringComparison.Ordinal));
		await page.ClickAsync("#mode-condition-close");
		await page.UntilAsync(() => !page.Has(Field));

		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		run.Press("left", 1);
		await page.UntilAsync(() => string.Concat(page.All("#mode-button-0 .yes").Select(static part => part.RawText)).Replace('\u00a0', ' ') == "[Left trigger]");
	}

	/// <summary>It can't say itself when it is active. Whoever types it is told so.</summary>
	[Fact]
	public async Task TheModeItself_IsNotOffered()
	{
		var (page, _) = await OpenAsync(mode: "gimbals");
		await using var closes = page;
		await page.ClickAsync("#mode-button-0");
		await page.FillAsync("#picker-text", "trigger and ");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has(".offer"));
		var offered = page.All(".offer .nm").Select(static offer => offer.Text).ToList();
		Assert.Contains("Landing", offered);
		Assert.DoesNotContain("Gimbals", offered);
	}

	[Fact]
	public async Task ARoute_GetsAStateForItsExpression()
	{
		var (page, _) = await OpenAsync(mode: "main");
		await using var closes = page;
		await page.ClickAsync("#route-add");
		await page.FillAsync("#picker-text", "[Left trigger] and [Pinky]");
		await page.PressAsync("Enter");
		await page.FillAsync("#picker-text", "Fire 2");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Host.Edited("condition").Computed is { Count: 1 });
		var profile = page.Host.Edited("condition");
		var (id, state) = profile.Computed!.Single();
		Assert.Equal("Left trigger and Pinky", ExpressionText.Describe(profile, BuiltInSources.ConditionIn(state)!));
		Assert.Contains($"\"source\": \"{id}\"", ProfileJson.Write(profile with { Computed = null }), StringComparison.Ordinal);
		// It has no name yet, so the field only shows what it is.
		await page.UntilAsync(() => page.Has("#nmIn"));
		Assert.Equal(("", "Left trigger and Pinky"), (page.One("#nmIn").Value, page.One("#nmIn")["placeholder"]));
	}

	private const string Lamp = """{ "type": "contoso.lamp", "category": "valueOutput", "label": "Lamp", "shown": { "name": "value", "value": "integer", "required": true, "min": 0, "max": 9 }, "properties": [] }""";

	[Fact]
	public async Task ARule_WaitsForAnExpression_ThatIsEditedBelowIt()
	{
		var (page, run) = await OpenAsync(""" "valueOutputs": [{ "id": "lamp", "type": "contoso.lamp", "values": {} }] """, "main", Lamp);
		await using var closes = page;
		OutputRuleDto[] Rules() => [..page.Host.Edited("condition").ValueOutputs!.Value[0].Rules.OrEmpty()];
		string Waits() => Rules() is [{ When: InputConditionDto { Source: var source } }] ? ExpressionText.Describe(page.Host.Edited("condition"), source) : "";

		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);
		await page.ClickAsync("#rule-add");
		await page.FillAsync("#picker-text", "[Left trigger] and [Brake lever] > 0");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Waits() == "Left trigger and Brake lever > 0");
		await page.UntilAsync(() => page.Has("#rule-0-condition"));

		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		run.Press("left", 1);
		run.Move("left", InputAbstractions.Axis.Slider1, 0.5);
		await page.UntilAsync(() => page.One("#rule-0 > .live-dot")["data-counts"] is not null);
		run.Move("left", InputAbstractions.Axis.Slider1, -0.5);
		await page.UntilAsync(() => page.One("#rule-0 > .live-dot")["data-counts"] is null);

		await page.ClickAsync("#rule-0-condition-state");
		await page.UntilAsync(() => Rules() is [{ When: InputConditionDto { Source: ComputedButtonSourceDto } }]);
		Assert.Single(page.Host.Edited("condition").Computed!);
	}

	/// <summary>The rule around the expression has the same keys, and is dragged too.</summary>
	[Fact]
	public async Task APartOfARulesExpression_IsMovedAndCopied_AndTheRuleStays()
	{
		var (page, _) = await OpenAsync($$"""
			"valueOutputs": [{ "id": "lamp", "type": "contoso.lamp", "values": {}, "rules": [
				{ "id": "one", "when": { "kind": "input", "source": {{Both}} }, "value": 1 }, { "id": "two", "when": { "kind": "input", "source": { "kind": "button", "device": "left", "button": 2 } }, "value": 2 } ] }]
			""", "main", Lamp);
		await using var closes = page;
		string[] Rules() => [..page.Host.Edited("condition").ValueOutputs!.Value[0].Rules.OrEmpty().Select(rule => ExpressionText.Describe(page.Host.Edited("condition"), ((InputConditionDto)rule.When!).Source))];
		const string List = "#rule-0-condition";

		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);
		await page.ClickAsync("#rule-0-when");
		if (!page.Has($"{List}-0"))
		{
			await page.ClickAsync($"{List}-as-list");
		}

		await PlaceAsync();
		await page.PointerAsync($"{List}-0", "down", 41, isCtrl: true);
		await page.PointerAsync(List, "move", 52, isCtrl: true);
		await page.PointerAsync(List, "move", 85, isCtrl: true);
		Assert.Contains("Copy: Left trigger", page.Text($"{List}-ghost"), StringComparison.Ordinal);
		await page.PressAsync("Escape");
		Assert.False(page.Has($"{List}-ghost"));
		await page.PointerAsync(List, "up", 85, isCtrl: true);

		await page.PointerAsync($"{List}-0", "down", 41, isCtrl: true);
		await page.PointerAsync(List, "move", 52, isCtrl: true);
		await page.PointerAsync(List, "move", 85, isCtrl: true);
		await page.PointerAsync(List, "up", 85, isCtrl: true);
		await page.UntilAsync(() => Rules() is ["Left trigger and Brake lever > 0.2 and Left trigger", "Gimbal button"]);

		await page.FocusAsync($"{List}-1-grip");
		await page.PressAsync("Ctrl+d");
		await page.UntilAsync(() => Rules() is ["Left trigger and Brake lever > 0.2 and Brake lever > 0.2 and Left trigger", "Gimbal button"]);
		await page.FocusAsync($"{List}-0-grip");
		await page.PressAsync("Alt+ArrowDown");
		await page.UntilAsync(() => Rules() is ["Brake lever > 0.2 and Left trigger and Brake lever > 0.2 and Left trigger", "Gimbal button"]);

		// Its own grip still moves the rule.
		await page.FocusAsync("#rule-0-grip");
		await page.PressAsync("Alt+ArrowDown");
		await page.UntilAsync(() => Rules() is ["Gimbal button", _]);

		async Task PlaceAsync()
		{
			await page.PlaceAsync(List, 0, 90, 380);
			await page.PlaceAsync($"{List}-all", 0, 28, 380);
			await page.PlaceAsync($"{List}-0", 30, 28, 380);
			await page.PlaceAsync($"{List}-1", 60, 28, 380);
		}
	}
}
