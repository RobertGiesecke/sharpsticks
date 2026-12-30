using SharpSticks.Config;
using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Whether a blend holds its value while the lever moves, and "only while a button is held" when the button switches.</summary>
public sealed class HoldPageTests
{
	private const string Lever = """[{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "y", "mode": "unsigned" } }]""";
	private const string Blend = $$"""{ "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.5 }, "factors": {{Lever}} }""";
	private const string While = """{ "kind": "whenPressed", "buttons": [ { "kind": "button", "device": "left", "button": 2 } ], "pressed": { "kind": "curve", "max": 0.5 } }""";
	private const string NoFade = "The held value doesn't fade, because “Fades from” isn't below “Fades to”.";

	private static ProfileDocument With(string modifier, string parts = "") => Change("Hold", parts, AxisRoute("held", "left", "x", "slider2", more: $""", "modifier": {modifier} """));

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile)
	{
		var page = await EditorPage.OpenAsync(profile);
		await page.ClickAsync("main [data-route=held]");
		return page;
	}

	private static ModifierDto? Stored(EditorPage page) => ((AxisRouteDto)page.Host.Stored("hold").Routes!.Value.Single(static route => route.Id == "held")).Modifier;
	private static Task StoredAsync(EditorPage page, Func<ModifierDto?, bool> isRight) => page.UntilAsync(() => isRight(Stored(page)));

	[Fact]
	public async Task ABlend_ShowsItsNumbers_OnlyWhileItHolds_AndKeepsThem()
	{
		await using var page = await OpenAsync(With(Blend));
		Assert.False(page.Has("#blend-fades"));

		await page.ClickAsync("#blend-holds");
		Assert.Equal(["Fades from", "Fades to"], page.All("#blend-fades label span").Select(static label => label.Text));
		await page.ClickAsync("#blend-advanced");
		await page.EnterAsync("#blend-fades-from", "0.9");
		await page.EnterAsync("#blend-smooth", "20");
		await StoredAsync(page, static modifier => modifier is BlendedCurveDto { Stateful: true, OffsetFadeStart: 0.9, OffsetFadeEnd: null, LeverSmoothingMs: 20 });

		await page.ClickAsync("#blend-holds");
		Assert.False(page.Has("#blend-fades"));
		await StoredAsync(page, static modifier => modifier is BlendedCurveDto { Stateful: null, OffsetFadeStart: 0.9, LeverSmoothingMs: 20 });

		// Each number and each click is a step.
		await page.PressAsync("Ctrl+z");
		Assert.Equal(("0.9", "20"), (page.One("#blend-fades-from").Value, page.One("#blend-smooth").Value));
		await page.PressAsync("Ctrl+z", "Ctrl+z");
		Assert.True(page.Has("#blend-fades"));
		await page.PressAsync("Ctrl+z");
		Assert.False(page.Has("#blend-fades"));
		await StoredAsync(page, static modifier => modifier is BlendedCurveDto { Stateful: null, OffsetFadeStart: null, LeverSmoothingMs: null });
	}

	[Fact]
	public async Task NumbersThatDontFade_AreSaidBelowTheFields()
	{
		await using var page = await OpenAsync(With(Blend));
		await page.ClickAsync("#blend-holds");
		Assert.False(page.Has("#blend-fades-problem"));

		await page.EnterAsync("#blend-fades-to", "0.8");
		await page.UntilAsync(() => page.Has("#blend-fades-problem") && page.Text("#blend-fades-problem") == NoFade);
		await page.EnterAsync("#blend-fades-from", "0.6");
		await page.UntilAsync(() => !page.Has("#blend-fades-problem"));
	}

	[Theory]
	[InlineData($$"""{ "kind": "chain", "steps": [ {{Blend}}, { "kind": "curve" } ] }""", "-step0")]
	[InlineData($$"""{ "kind": "blended", "normal": {{Blend}}, "precision": { "kind": "curve" }, "factors": {{Lever}} }""", "-normal")]
	[InlineData($$"""{ "kind": "blended", "normal": { "kind": "chain", "steps": [ {{Blend}}, { "kind": "curve" } ] }, "precision": { "kind": "curve" }, "factors": {{Lever}} }""", "-normal-step0")]
	public async Task ABlendInsideOfSomethingElse_HasThemToo(string modifier, string key)
	{
		await using var page = await OpenAsync(With(modifier));
		await page.ClickAsync($"#blend-holds{key}");
		await page.EnterAsync($"#blend-fades-from{key}", "0.7");
		await page.UntilAsync(() => Inner(Stored(page)) is { Stateful: true, OffsetFadeStart: 0.7 });

		static BlendedCurveDto? Inner(ModifierDto? modifier) => modifier switch
		{
			ModifierChainDto { Steps: [var first, ..] } => Inner(first),
			BlendedCurveDto { Normal: BlendedCurveDto or ModifierChainDto } outer => Inner(outer.Normal),
			_ => modifier as BlendedCurveDto,
		};
	}

	[Fact]
	public async Task ASharedBlend_ChangesForAllThatUseIt()
	{
		await using var page = await OpenAsync(With("""{ "kind": "ref", "curve": "both" }""",
			$$""" "curves": { "stick": { "kind": "curve", "name": "Stick" }, "precision": { "kind": "curve", "name": "Precision" }, "both": {{Blend}} } """));
		await page.ClickAsync("#blend-holds");
		await page.EnterAsync("#blend-fades-from", "0.7");
		await page.UntilAsync(() => page.Host.Stored("hold").Curves!["both"] is BlendedCurveDto { Stateful: true, OffsetFadeStart: 0.7 });
		Assert.IsType<CurveReferenceDto>(Stored(page));
	}

	[Fact]
	public async Task WhileItRuns_ANumberIsSentAlone_AndWhatTheRunningProfileCantChange_NeedsApply()
	{
		var host = new EditorHost(With(Blend.Replace("\"factors\"", "\"stateful\": true, \"factors\"", StringComparison.Ordinal))) { IsRunning = true };
		_ = new LiveRun(host);
		var sent = new List<string>();
		host.Instead = (request, ask) =>
		{
			if (request["type"]!.ToString() == "curve.tune")
			{
				sent.Add($"{request["curve"]} {request["values"]!.ToJsonString()}");
			}

			return ask();
		};
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=held]");
		await page.UntilAsync(() => page.Has("#tune"));
		await page.ClickAsync("#tune");

		await page.EnterAsync("#blend-fades-from", "0.9");
		await page.UntilAsync(() => sent.Count > 0);
		Assert.Equal("""route:held {"offsetFadeStart":0.9}""", sent[^1]);
		Assert.False(page.Has("#tune-note"));

		await page.ClickAsync("#blend-advanced");
		await page.EnterAsync("#blend-smooth", "20");
		await page.UntilAsync(() => page.Has("#tune-note"));
		Assert.StartsWith("This change needs Apply.", page.Text("#tune-note"), StringComparison.Ordinal);
		await page.EnterAsync("#blend-fades-from", "0.8");
		await page.UntilAsync(() => !page.Has("#tune-note"));

		// Another curve is another profile, but its numbers can be sent.
		await page.ChooseAsync("#blend-lever-curve", "Own curve");
		Assert.StartsWith("This change needs Apply.", page.Text("#tune-note"), StringComparison.Ordinal);
		var before = sent.Count;
		await page.EnterAsync("#p-exponent-lever-curve", "0.3");
		await page.UntilAsync(() => sent.Count > before);
		Assert.StartsWith($"{CurveTunes.Inside("route:held", CurveTunes.FactorCurve)} ", sent[^1], StringComparison.Ordinal);
		Assert.Contains("\"exponent\":0.3", sent[^1]);

		await page.ClickAsync("#blend-holds");
		Assert.StartsWith("This change needs Apply.", page.Text("#tune-note"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AButton_HasFourChoices()
	{
		await using var page = await OpenAsync(With(While));
		Assert.Equal(["No", "While held", "While not held", "Both"], page.All("#stage-hold option").Select(static choice => choice.Text));
		Assert.Equal("None", page.One("#stage-hold").Value);

		await page.ChooseAsync("#stage-hold", "Both");
		await StoredAsync(page, static modifier => modifier is WhenPressedDto { Stateful: WhenButtonPressedStateful.Both });
		Assert.StartsWith("The output never goes back to the curves by itself", page.Text("#stage-hold-note"), StringComparison.Ordinal);
		await page.ChooseAsync("#stage-hold", "No");
		Assert.False(page.Has("#stage-hold-note"));
		await StoredAsync(page, static modifier => modifier is WhenPressedDto { Stateful: null });
		await page.PressAsync("Ctrl+z");
		Assert.Equal("Both", page.One("#stage-hold").Value);
	}

	[Fact]
	public void AComparison_CallsThemAsThePageDoes_AndLeavesOutWhatDoesNothing()
	{
		var plain = With(Blend);
		var fades = With(Blend.Replace("\"factors\"", "\"offsetFadeStart\": 0.9, \"factors\"", StringComparison.Ordinal));
		Assert.Empty(ShownChanges.Compare(plain, fades));

		var holds = With(Blend.Replace("\"factors\"", "\"stateful\": true, \"offsetFadeStart\": 0.9, \"leverSmoothingMs\": 20, \"factors\"", StringComparison.Ordinal));
		Assert.Equal(["Fades from: 1 → 0.9", "Hold the value while the lever moves: off → on", "Smooth lever, ms: 0 → 20"], Said(plain, holds));

		var button = With(While);
		Assert.Equal(["Hold the value: No → While held"], Said(button, With(While.Replace("\"buttons\"", "\"stateful\": \"whenPressed\", \"buttons\"", StringComparison.Ordinal))));

		static IEnumerable<string> Said(ProfileDocument before, ProfileDocument after) => ShownChanges.Compare(before, after)
			.Select(change => $"{ChangeText.Of(after, before, change).Setting}: {ChangeText.Value(before, change.Path, change.Before)} → {ChangeText.Value(after, change.Path, change.After)}").Order(StringComparer.Ordinal);
	}

	[Theory]
	[InlineData("offsetFadeEnd", null, "blend-fades-to")]
	[InlineData("restThreshold", null, "blend-rest")]
	[InlineData("factorCurve", null, "blend-lever-curve")]
	[InlineData("precision/steps[1]/stateful", "precision/step1", "stage-hold-precision-step1")]
	public void AProblem_LeadsToTheField_AndOpensWhatItIsIn(string path, string? stage, string field)
	{
		var modifier = $$"""{ "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "chain", "steps": [ { "kind": "curve" }, {{While}} ] }, "factors": {{Lever}} }""";
		var document = With(modifier);
		var index = document.Routes!.Value.ToList().FindIndex(static route => route.Id == "held");
		var problem = new ProfileProblem { Severity = ProblemSeverity.Warning, Code = "test", Path = $"routes[{index}].modifier.{path.Replace('/', '.')}", Message = "", Ids = ["held"] };

		Assert.Equal((stage, field), (ProblemPlace.Target(new("hold", 1, document), problem)?.Stage, ProblemField.Of(document, problem, "main")));
	}
}