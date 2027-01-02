using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Modifiers with others inside: one only while a button is held, one that follows another axis, and both as a side of a blend.</summary>
public sealed class ModifierStagesPageTests
{
	private static readonly ProfileDocument _Profile = Change("Stages", more: AxisRoute("blend", "left", "x", "slider2", more:
		""", "modifier": { "kind": "blended", "normal": { "kind": "ref", "curve": "stick" }, "precision": { "kind": "ref", "curve": "precision" }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "y", "mode": "unsigned" } }] }"""));

	private static async Task<EditorPage> OpenAsync(string route)
	{
		var page = await EditorPage.OpenAsync(_Profile);
		await page.ClickAsync($"main [data-route={route}]");
		return page;
	}

	private static string[] Stages(EditorPage page) => [..page.All("#stages .m").Select(static stage => stage.Text)];
	private static string Chosen(EditorPage page, string list) => page.All($"{list} option").First(option => option["value"] == page.One(list).Value).Text;

	private static Task StoredAsync(EditorPage page, string route, Func<ModifierDto?, bool> isRight) =>
		page.UntilAsync(() => isRight(((AxisRouteDto)page.Host.Stored("stages").Routes!.Value.Single(other => other.Id == route)).Modifier));

	private static async Task ChooseWhileAsync(EditorPage page, string list)
	{
		await page.ChooseAsync(list, "Only while a button is held…");
		Assert.Equal("Only while which button is held?", page.Question());
		await page.AnswerAsync("Pinky");
	}

	[Fact]
	public async Task OnlyWhileAButtonIsHeld_KeepsTheCurveForWhenItIsNot()
	{
		await using var page = await OpenAsync("roll");
		await ChooseWhileAsync(page, "#curve-select");
		await StoredAsync(page, "roll", static modifier => modifier is WhenPressedDto { Buttons: [_], Pressed: CurveDto { Exponent: null }, NotPressed: CurveReferenceDto { Curve: "stick" } });
		Assert.Contains("Pinky", page.Text("#stage-while"), StringComparison.Ordinal);
		Assert.StartsWith("Only while", Chosen(page, "#curve-select"), StringComparison.Ordinal);
		Assert.True(page.One("#stage-tab-else").HasClass("on"));

		await page.ClickAsync("#stage-tab-held");
		Assert.Equal(("line", "1"), (page.One("#stage-select-held").Value, page.One("#p-max-held").Value));
		await page.EnterAsync("#p-max-held", "0.3");
		Assert.True(page.One("#stage-tab-held").HasClass("on"));
		// What is shown is what the values count with.
		await page.FillAsync("#sim", "100");
		Assert.Equal("0.300", Stages(page)[3]);
		await page.ClickAsync("#stage-tab-else");
		Assert.Equal("1.000", Stages(page)[3]);
		Assert.Contains(await page.ActionsAsync("only while"), static title => title.Contains("Remove “only while”", StringComparison.Ordinal));
		Assert.Contains(await page.ActionsAsync("while the button"), static title => title.StartsWith("Show what applies while the button is held", StringComparison.Ordinal));

		await page.ClickAsync("#stage-button-add");
		await page.AnswerAsync("Left trigger");
		Assert.Contains("| or |", page.One("#stage-while").Parts, StringComparison.Ordinal);
		await StoredAsync(page, "roll", static modifier => modifier is WhenPressedDto { Buttons: [_, _], Pressed: CurveDto { Max: 0.3 } });
		await page.ClickAsync("#stage-button-remove-0");
		await StoredAsync(page, "roll", static modifier => modifier is WhenPressedDto { Buttons: [_] });

		await page.ClickAsync("#stage-remove");
		await StoredAsync(page, "roll", static modifier => modifier is CurveReferenceDto { Curve: "stick" });
		Assert.False(page.Has("#stage-while"));
		Assert.True(page.Has("#p-max"));
	}

	[Fact]
	public async Task SeveralModifiersOneAfterTheOther_AreShownAndKept()
	{
		await using var page = await EditorPage.OpenAsync(Change("Stages", more: AxisRoute("chain", "left", "x", "slider2", more:
			""", "modifier": { "kind": "chain", "steps": [{ "kind": "curve", "max": 0.5 }, { "kind": "ref", "curve": "stick" }] }""")));
		await page.ClickAsync("main [data-route=chain]");
		Assert.Equal("max 0.5, then Stick", Chosen(page, "#curve-select"));
		Assert.Contains("max 0.5, then Stick", page.One("main [data-route=chain]").Text, StringComparison.Ordinal);
		await page.FillAsync("#sim", "100");
		Assert.Equal(Math.Pow(0.5, 1.8).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture), Stages(page)[3]);

		await page.EnterAsync("#p-scale", "0.5");
		await page.UntilAsync(() => page.Host.Stored("stages").Routes!.Value.Single(static route => route.Id == "chain") is AxisRouteDto { Scale: 0.5, Modifier: ModifierChainDto { Steps: [CurveDto { Max: 0.5 }, CurveReferenceDto { Curve: "stick" }] } });
	}

	[Fact]
	public async Task TheValueOfAnotherAxis_HasAModifierOfItsOwn()
	{
		await using var page = await OpenAsync("roll");
		await ChooseWhileAsync(page, "#curve-select");
		await page.ClickAsync("#stage-tab-held");

		await page.ChooseAsync("#stage-select-held", "Value of another axis…");
		Assert.Equal("The value of which axis?", page.Question());
		await page.AnswerAsync("Seesaw");
		Assert.Contains("Seesaw", page.Text("#stage-axis-held"), StringComparison.Ordinal);
		await page.FillAsync("#stage-move-held", "50");
		Assert.Equal("0.500", Stages(page)[3]);

		await page.EnterAsync("#p-max-held-axis", "0.5");
		await StoredAsync(page, "roll", static modifier => modifier is WhenPressedDto { Pressed: AxisValueDto { Source: DeviceAxisSourceDto { Device: "pedals", Axis: Axis.Z }, Modifier: CurveDto { Max: 0.5 } } });
		await page.ClickAsync("#stage-remove-held");
		await StoredAsync(page, "roll", static modifier => modifier is WhenPressedDto { Pressed: CurveDto { Max: 0.5 } });
	}

	[Fact]
	public async Task ASideOfABlend_CanBeOneToo()
	{
		await using var page = await OpenAsync("blend");
		await page.ClickAsync("#tab-precision");
		await ChooseWhileAsync(page, "#side-select");
		await StoredAsync(page, "blend", static modifier => modifier is BlendedCurveDto { Normal: CurveReferenceDto { Curve: "stick" }, Precision: WhenPressedDto { NotPressed: CurveReferenceDto { Curve: "precision" } } });
		Assert.True(page.Has("#stage-blend"));
		Assert.True(page.Has("#stage-lever"));
		await page.ClickAsync("#stage-tab-normal");
		Assert.Equal("s:stick", page.One("#stage-select-normal").Value);
		Assert.True(page.Has("#stage-unique-normal"));

		await page.ClickAsync("#stage-tab-precision");
		Assert.Equal("s:precision", page.One("#stage-select-precision-else").Value);
		// It is shared, so it changes for all.
		await page.EnterAsync("#p-max-precision-else", "0.2");
		await page.UntilAsync(() => page.Host.Stored("stages").Curves!["precision"] is CurveDto { Max: 0.2 });
		await page.ClickAsync("#stage-unique-precision-else");
		await StoredAsync(page, "blend", static modifier => modifier is BlendedCurveDto { Precision: WhenPressedDto { NotPressed: CurveDto { Max: 0.2 } } });

		await page.ChooseAsync("#stage-select-precision", Text(page, "#stage-select-precision", "s:precision"));
		await StoredAsync(page, "blend", static modifier => modifier is BlendedCurveDto { Precision: CurveReferenceDto { Curve: "precision" } });
		Assert.True(page.Has("#tab-normal"));
		Assert.False(page.Has("#stage-blend"));
	}

	/// <summary>The search leads to a curve in its tab, and from there to where it is used. That can be the other side of a blend.</summary>
	[Fact]
	public async Task ACurveOnThePrecisionSide_IsShownThere_AndTheAddressSaysSo()
	{
		await using var page = await EditorPage.OpenAsync(Change("Stages", $$"""
			"layers": [{ "id": "main" }], "layerControls": [], "routes": [ {{AxisRoute("other", "right", "y", "y")}}, {{AxisRoute("blend", "right", "x", "x", more:
				""", "modifier": { "kind": "blended", "normal": { "kind": "ref", "curve": "stick" }, "precision": { "kind": "ref", "curve": "precision" }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "y", "mode": "unsigned" } }] }""")}} ]
			"""));
		await page.PressAsync("Ctrl+k");
		await page.FillAsync("#search-text", "Precision");
		await page.ClickAsync(page.All("#search-list .row").First(static row => row.Text.StartsWith("Precision", StringComparison.Ordinal)));
		Assert.Equal("Precision", page.One("#shared-name").Value);
		await page.ClickAsync("#modifier-uses [data-use=blend]");

		Assert.Equal("blend", page.One("main [data-route].on")["data-route"]);
		Assert.True(page.One("#tab-precision").HasClass("on"));
		Assert.Equal("Precision", Chosen(page, "#side-select"));
		Assert.Contains("stage=precision", page.Address, StringComparison.Ordinal);

		await page.ClickAsync("#tab-normal");
		await page.ReloadAsync();
		Assert.True(page.One("#tab-precision").HasClass("on"));
	}

	[Fact]
	public async Task TheListOfCurves_EndsWithExtensions_AndEscapeLeavesAllAsItWas()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost("", _Profile));
		await page.ClickAsync("main [data-route=roll]");
		await page.UntilAsync(() => page.All("#curve-select option").Last().Text == "Add an extension…");
		Assert.StartsWith("New custom", page.All("#curve-select option")[^2].Text, StringComparison.Ordinal);

		await page.ChooseAsync("#curve-select", "Add an extension…");
		Assert.Contains("nuget.org", page.Question(), StringComparison.Ordinal);
		await page.PressAsync("Escape");
		Assert.False(page.Has("#picker"));
		Assert.Equal(("Stick", true), (Chosen(page, "#curve-select"), page.One("#undo").IsDisabled));
	}

	private static string Text(EditorPage page, string list, string value) => page.All($"{list} option").Single(option => option["value"] == value).Text;
}