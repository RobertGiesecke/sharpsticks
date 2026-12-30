using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The details of the axis routes with more than two ends.</summary>
public sealed class DetailsKindsPageTests
{
	private const string Input = """{ "kind": "axis", "device": "left", "axis": "x" }""";

	private static async Task<EditorPage> OpenAsync(string id, string route)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Change("Kinds", more: $$"""{ "id": "{{id}}", "layer": "main", {{route}} }""")).With(Connected));
		await page.ClickAsync($"main [data-route={id}]");
		return page;
	}

	private static string[] Labels(EditorPage page, string row) => [..page.All($"{row} .d.small").Select(static label => label.Text)];

	[Theory]
	[InlineData("", false)]
	[InlineData(""", "switchAxes": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } }]""", true)]
	public async Task AFineAxis_HasBothOutputsInTheRowOfItsValues(string levers, bool saysWhetherPulled)
	{
		await using var page = await OpenAsync("fine", $$""" "kind": "fineAxis", "source": {{Input}}, "coarse": { "output": "vjoy", "axis": "rx" }, "fine": { "output": "vjoy", "axis": "ry" }, "fineScale": 0.1 {{levers}} """);

		Assert.Equal(["Raw", "Normalized", "Scaled", "Curved", "Coarse", "Fine"], Labels(page, "#stages"));
		Assert.False(page.Has("#live-parts"));
		Assert.Equal(saysWhetherPulled, page.Has("#fine-state"));
		await page.FillAsync("#sim", "50");
		Assert.Equal("0.500", page.Text("#stages [data-part=coarse]"));
	}

	private static string Fine(string more) =>
		$$""" "kind": "fineAxis", "source": {{Input}}, "coarse": { "output": "vjoy", "axis": "rx" }, "fine": { "output": "vjoy", "axis": "ry" }, "fineScale": 0.1 {{more}} """;

	private static string Lever(string axis) => $$"""{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "{{axis}}", "mode": "unsigned" } }""";
	private static readonly string _Lever = $""", "switchAxes": [{Lever("slider1")}]""";
	private static (string Coarse, string Fine) Outputs(EditorPage page) => (page.Text("#stages [data-part=coarse]"), page.Text("#stages [data-part=fine]").Replace('−', '-'));

	private const string ToCoarse = """, "overflow": "coarseTakesOver" """;

	[Theory]
	[InlineData("100", ToCoarse, "50", "0.500", "0.000", "The lever is pulled: the fine output is used for small values.")]
	[InlineData("100", ToCoarse, "5", "0.000", "0.500", "The lever is pulled: the fine output is used for small values.")]
	[InlineData("100", "", "5", "0.000", "0.500", "The lever is pulled: only the fine output is used.")]
	[InlineData("90", "", "50", "0.000", "1.000", "The lever is pulled: the fine output is at its end.")]
	[InlineData("100", "", "-50", "0.000", "-1.000", "The lever is pulled: the fine output is at its end.")]
	[InlineData("89", "", "50", "0.500", "0.000", "The lever isn’t pulled far enough for the fine output.")]
	public async Task AFineAxisWithALever_SaysWhichOutputMoves(string pull, string overflow, string input, string coarse, string fine, string state)
	{
		await using var page = await OpenAsync("fine", Fine(_Lever + overflow));
		Assert.Equal(("0", "0%", "0% pulled"), (page.One("#lever").Value, page.Text("#lever-text"), page.One("#lever")["aria-valuetext"]));

		await page.FillAsync("#sim", input);
		await page.FillAsync("#lever", pull);
		Assert.Equal(((coarse, fine), state, $"{pull}%"), (Outputs(page), page.Text("#fine-state"), page.Text("#lever-text")));
	}

	/// <summary>Both choices, one after the other, without a running profile.</summary>
	[Theory]
	[InlineData("slider1")]
	[InlineData("slider1", "y")]
	public async Task WithTheLeverPulled_TheChoiceIsSeenAtOnce(params string[] levers)
	{
		await using var page = await OpenAsync("fine", Fine($""", "switchAxes": [{string.Join(", ", levers.Select(Lever))}]"""));
		await page.FillAsync("#sim", "50");
		Assert.Equal(("0.500", "0.000"), Outputs(page));

		await page.FillAsync("#lever", "100");
		Assert.Equal(("0.000", "1.000"), Outputs(page));
		await page.ChooseAsync("#f-overflow", "Go to the coarse output");
		Assert.Equal(("0.500", "0.000"), Outputs(page));
		await page.ChooseAsync("#f-overflow", "Stop at the end of the fine output");
		Assert.Equal(("0.000", "1.000"), Outputs(page));
		// It is no change of the profile.
		Assert.Equal("100", page.One("#lever").Value);
		await page.FillAsync("#lever", "0");
		Assert.Equal(("0.500", "0.000"), Outputs(page));
	}

	[Fact]
	public async Task LargerValuesToTheCoarseOutput_WithoutALever_AreSomethingToCheck_AndThatCanBeCleared()
	{
		await using var page = await OpenAsync("fine", Fine(ToCoarse));
		Assert.False(page.Has("#lever"));

		Assert.Equal("1 to check", page.Text("#to-fix"));
		await page.ClickAsync("#to-fix");
		Assert.Contains("This has no effect without a lever.", page.Text(".problem"), StringComparison.Ordinal);
		Assert.Contains("larger values while pulled", page.Text(".problem"), StringComparison.Ordinal);
		await page.ClickAsync(".problem");
		Assert.Equal("f-overflow", page.FocusedId);
		Assert.Contains("This has no effect without a lever.", page.Text("#f-overflow-problem"), StringComparison.Ordinal);

		await page.ChooseAsync("#f-overflow", "Stop at the end of the fine output");
		Assert.False(page.Has("#f-overflow"));
		Assert.False(page.Has("#f-overflow-problem"));
		Assert.Equal("fine-lever-add", page.FocusedId);
		Assert.False(page.Has("#to-fix"));
	}

	private static string Blend(string levers, string more = """, "stateful": true""", string normal = """{ "kind": "curve" }""") =>
		$$""", "modifier": { "kind": "blended", "normal": {{normal}}, "precision": { "kind": "curve", "max": 0.2 }, "factors": [{{levers}}] {{more}} }""";

	private static string[] Sliders(EditorPage page) => [..page.All(".sliders label").Select(static label => label.All("span").First().Text)];
	private static string Curved(EditorPage page) => page.All("#stages .m")[3].Text;

	/// <summary>The lever of the blend switches too. One slider moves both, and the blend holds what it holds in a running profile.</summary>
	[Theory]
	[InlineData("")]
	[InlineData(ToCoarse)]
	public async Task OneSliderMovesTheBlendAndTheSwitch_AndTheValuesAreThoseOfTheLibrary(string overflow)
	{
		var json = Fine(_Lever + overflow + Blend(Lever("slider1")));
		var document = Change("Kinds", more: $$"""{ "id": "fine", "layer": "main", {{json}} }""");
		var simulation = RouteSimulation.For(document, document.Routes!.Value.Single(static route => route.Id == "fine"), null)!;
		var simulator = simulation.Open();
		var lever = new DeviceAxisSourceDto { Device = "left", Axis = Axis.Slider1 };
		var outputs = new double[2];
		simulator.Step(0.0, TimeSpan.FromMinutes(1.0), outputs);
		await using var page = await OpenAsync("fine", json);
		Assert.Equal(["Simulate input", "Simulate lever"], Sliders(page));

		var (input, pulled) = (0, 0);
		foreach (var (id, value) in new[] { ("sim", 5), ("sim", 50), ("lever", 40), ("lever", 95), ("sim", 47), ("sim", 8), ("sim", 3), ("lever", 70), ("sim", -20), ("lever", 0), ("sim", 30), ("lever", 100) })
		{
			await page.FillAsync($"#{id}", $"{value}");
			(input, pulled) = id == "sim" ? (value, pulled) : (input, value);
			simulation.SetAxis(simulator, lever, pulled / 50.0 - 1.0);
			simulator.Step(input / 100.0, TimeSpan.Zero, outputs);

			Assert.Equal((DetailsText.Live(outputs[0]).Replace('−', '-'), DetailsText.Live(outputs[1]).Replace('−', '-')), (Outputs(page).Coarse.Replace('−', '-'), Outputs(page).Fine));
			Assert.Equal(($"{pulled}%", $"blend {pulled}%"), (page.Text("#lever-text"), page.Text("#stage-share")));
		}
	}

	[Fact]
	public async Task WhatABlendHolds_StaysWhileTheLeverMoves_AndGoesWithTime()
	{
		await using var page = await OpenAsync("fine", Fine(_Lever + Blend(Lever("slider1"))));
		await page.FillAsync("#sim", "50");
		await page.FillAsync("#lever", "100");
		Assert.Equal(("0.500", "The lever is pulled: the fine output is at its end."), (Curved(page), page.Text("#fine-state")));
		Assert.DoesNotContain("doesn’t hold", page.One("#fine-lever")["title"], StringComparison.Ordinal);

		// Another curve holds nothing yet.
		await page.ChooseAsync("#stage-select", "Linear");
		await page.ClickAsync("#undo");
		Assert.Equal("0.100", Curved(page));

		await using var fading = await OpenAsync("fine", Fine(_Lever + Blend(Lever("slider1"), """, "stateful": true, "offsetDecayMs": 200""")));
		await fading.FillAsync("#sim", "50");
		await fading.FillAsync("#lever", "100");
		await fading.UntilAsync(() => Curved(fading) == "0.100");
	}

	[Fact]
	public async Task ABlendWithAnotherLever_HasASliderOfItsOwn_AndTheLabelsSayWhichIsWhich()
	{
		await using var page = await OpenAsync("fine", Fine(_Lever + Blend(Lever("y"), more: "")));
		Assert.Equal(["Simulate input", "Simulate Brake lever", "Simulate Y"], Sliders(page));
		await page.FillAsync("#sim", "50");
		await page.FillAsync("#blend-lever-0", "0");
		await page.FillAsync("#lever", "100");
		Assert.Equal(("0.500", "0%", "100%"), (Curved(page), page.Text("#blend-lever-0-text"), page.Text("#lever-text")));
		await page.FillAsync("#blend-lever-0", "100");
		Assert.Equal(("0.100", ("0.000", "1.000"), "100%"), (Curved(page), Outputs(page), page.Text("#lever-text")));

		// Without a lever that switches, only the blend has one.
		await using var only = await OpenAsync("fine", Fine(Blend(Lever("y"), more: "")));
		Assert.Equal(["Simulate input", "Simulate lever"], Sliders(only));
		Assert.False(only.Has("#lever"));
	}

	[Fact]
	public async Task WhereThePageCanNotRunTheBlend_TheSliderSaysThatItHoldsNothing()
	{
		await using var page = await OpenAsync("fine", Fine(_Lever + Blend(Lever("slider1"), normal: """{ "kind": "custom", "type": "Mine.Unknown", "values": {} }""")));
		Assert.EndsWith("The page doesn’t hold the value that the blend holds in the running profile.", page.One("#fine-lever")["title"], StringComparison.Ordinal);
	}

	[Fact]
	public void TheComparisonOfVersions_NamesTheSettingLikeThePage()
	{
		var before = Change("Kinds", more: $$"""{ "id": "fine", "layer": "main", {{Fine(_Lever)}} }""");
		var after = before with
		{
			Routes = [..before.Routes!.Value.Select(static route => route is FineAxisRouteDto fine ? fine with { Overflow = FineAxisOverflow.CoarseTakesOver } : route)],
		};

		const string label = "Larger values while pulled";
		Assert.Equal(new(label, "Stop at the end of the fine output", "Go to the coarse output"), Changed(before, after));
		Assert.Equal(new(label, "Go to the coarse output", "Stop at the end of the fine output"), Changed(after, before));

		static ChangedSetting Changed(ProfileDocument before, ProfileDocument after) =>
			Assert.Single(Assert.Single(VersionChanges.Compare(new("kinds", 1, after), before, after)).Settings);
	}

	[Fact]
	public async Task ARelativeRoute_HasTheEndsOfItsInput_InTheSettingsOfTheInput()
	{
		await using var page = await OpenAsync("relative", $$""" "kind": "absoluteRelative", "source": {{Input}}, "increase": { "output": "vjoy", "axis": "rx" }, "decrease": { "output": "vjoy", "axis": "ry" } """);

		Assert.Equal(["Input at lowest", "Input at highest"], Labels(page, "#settings .setting-pair"));
		Assert.DoesNotContain("Input", page.All(".group-head").Select(static head => head.Text));

		await page.EnterAsync("#r-sourceInputMinimum", "-1");
		await page.UntilAsync(() => page.Host.Stored("kinds").Routes!.Value.OfType<AbsoluteRelativeRouteDto>().Single().SourceInputMinimum == -1.0);
	}
}
