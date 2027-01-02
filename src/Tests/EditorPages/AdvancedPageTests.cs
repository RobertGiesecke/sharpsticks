using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>"Advanced": the line that opens the settings with [AdvancedSetting], of own code and of a blend.</summary>
public sealed class AdvancedPageTests
{
	private const string Kinds =
		"""
		{ "type": "globals.smooth", "category": "modifier", "properties": [
		  { "name": "strength", "value": "ratio", "required": false, "default": 0.5, "min": 0, "max": 1, "advanced": true },
		  { "name": "time", "value": "integer", "required": false, "integer": true, "default": 20 },
		  { "name": "delayMs", "value": "duration", "required": false, "default": 0, "min": 0, "advanced": true },
		  { "name": "unknown", "value": "integer", "required": false, "integer": true, "advanced": true },
		  { "name": "needed", "value": "integer", "required": true, "integer": true, "advanced": true } ] },
		{ "type": "globals.rare", "category": "modifier", "properties": [{ "name": "one", "value": "integer", "required": false, "integer": true, "default": 1, "advanced": true }] },
		{ "type": "globals.plain", "category": "modifier", "properties": [{ "name": "one", "value": "integer", "required": false, "integer": true, "default": 1 }] }
		""";

	private const string Lever = """[{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "y", "mode": "unsigned" } }]""";
	private const string Advanced = "#blend-advanced";
	private const string OwnAdvanced = "#advanced-custom-routes-0--modifier";

	private static string Blend(string more = "") => $$"""{ "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.5 }, "factors": {{Lever}}{{more}} }""";
	private static string Own(string type, string values) => $$"""{ "kind": "custom", "type": "globals.{{type}}", "values": { {{values}} } }""";

	private static readonly string[] _Targets = ["x", "y", "z", "rx"];

	private static ProfileDocument With(params (string Id, string Modifier)[] routes) => Change("Rare",
		$$"""
		"curves": { "early": { "kind": "curve", "name": "Early", "exponent": 0.3 } }, "layers": [{ "id": "main" }], "layerControls": [],
		"routes": [ {{string.Join(", ", routes.Select(static (route, index) => AxisRoute(route.Id, "left", "x", _Targets[index], more: $""", "modifier": {route.Modifier} """)))}} ]
		""");

	private static async Task<EditorPage> OpenAsync(params (string Id, string Modifier)[] routes)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Kinds, With(routes)).With(Connected));
		await page.ClickAsync("main [data-route=first]");
		return page;
	}

	private static string Field(string setting) => $"#custom-routes-0--modifier-values-{setting}";
	private static ModifierDto? Stored(EditorPage page, string route = "first") => ((AxisRouteDto)page.Host.Stored("rare").Routes!.Value.Single(other => other.Id == route)).Modifier;
	private static Task BlendAsync(EditorPage page, Func<BlendedCurveDto, bool> isRight) => page.UntilAsync(() => Stored(page) is BlendedCurveDto blend && isRight(blend));
	private static string[] Shown(EditorPage page) => [..page.All("aside .custom-form [data-setting]").Select(static setting => setting["data-setting"]!)];

	[Fact]
	public async Task OwnCode_ShowsItsAdvancedSettings_AfterAClick_AndThePageKeepsThatForTheClass()
	{
		await using var page = await OpenAsync(("first", Own("smooth", "\"needed\": 1")), ("second", Own("smooth", "\"needed\": 1")), ("rare", Own("rare", "")), ("plain", Own("plain", "")));
		await page.UntilAsync(() => page.Has(OwnAdvanced));

		// One that has to be set is never hidden.
		Assert.Equal(["time", "needed"], Shown(page));
		Assert.Equal(("▸ Advanced", "false"), (page.Text(OwnAdvanced), page.One(OwnAdvanced)["aria-expanded"]));
		await page.ClickAsync(OwnAdvanced);
		Assert.Equal(["time", "needed", "strength", "delayMs", "unknown"], Shown(page));
		Assert.Equal(("▾ Advanced", "true"), (page.Text(OwnAdvanced), page.One(OwnAdvanced)["aria-expanded"]));

		await page.ClickAsync("main [data-route=second]");
		Assert.Equal(5, Shown(page).Length);
		await page.ClickAsync("main [data-route=rare]");
		Assert.Empty(Shown(page));
		await page.ClickAsync("main [data-route=plain]");
		Assert.False(page.Has("aside .advanced"));

		await page.ReloadAsync();
		await page.ClickAsync("main [data-route=first]");
		await page.UntilAsync(() => Shown(page).Length == 5);
		await page.ClickAsync(OwnAdvanced);
		Assert.Equal(2, Shown(page).Length);
	}

	[Fact]
	public async Task TheClosedLine_SaysHowManyAreChanged_AndWhich()
	{
		await using var page = await OpenAsync(("first", Own("smooth", "\"needed\": 1, \"time\": 5, \"strength\": 0.50, \"delayMs\": 250, \"unknown\": 3")));
		await page.UntilAsync(() => page.Has(OwnAdvanced));

		// The usual value counts as none. One that the page doesn't know can't be told apart from a change.
		Assert.Equal("▸ Advanced, 2 changed", page.Text(OwnAdvanced));
		Assert.Equal("Delay 250 ms, Unknown 3", page.One(OwnAdvanced)["title"]);
	}

	[Fact]
	public async Task AProblem_OpensThem_UntilSomethingElseIsSelected()
	{
		await using var page = await OpenAsync(("first", Own("smooth", "\"needed\": 1, \"strength\": 7")), ("second", Own("smooth", "\"needed\": 1")));
		await page.UntilAsync(() => page.Has("#to-fix") && page.Text("#to-fix") == "1 to fix");
		Assert.False(page.Has(Field("strength")));

		await page.ClickAsync("#to-fix");
		await page.ClickAsync(".row.problem");
		Assert.Equal(Field("strength")[1..], page.FocusedId);

		await page.ClickAsync("main [data-route=second]");
		Assert.Equal(2, Shown(page).Length);
		await page.ClickAsync("main [data-route=first]");
		Assert.Equal(2, Shown(page).Length);
	}

	/// <summary>The details are where the list of problems is. A click on the line that is selected already has to show them too.</summary>
	[Fact]
	public async Task TheListOfProblems_MakesRoom_ForTheLineThatIsClicked()
	{
		await using var page = await OpenAsync(("first", Own("smooth", "\"needed\": 1, \"strength\": 7")), ("second", Own("smooth", "\"needed\": 1")));
		await page.UntilAsync(() => page.Has("#to-fix"));
		await page.ClickAsync("main [data-route=first]");

		await page.ClickAsync("#to-fix");
		Assert.True(page.Has(".problems-head"));
		await page.ClickAsync("main [data-route=first]");
		Assert.False(page.Has(".problems-head"));
		Assert.True(page.Has(OwnAdvanced));

		await page.ClickAsync("#to-fix");
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("#to-fix");
		Assert.True(page.Has(".problems-head"));
		await page.FocusAsync("main [tabindex='0']");
		await page.PressAsync("ArrowDown");
		Assert.False(page.Has(".problems-head"));
	}

	[Fact]
	public async Task TheSearch_LeadsToAHiddenField()
	{
		await using var page = await OpenAsync(("first", Blend()));
		await page.ClickAsync("#search-open");
		await page.TypeAsync("share when pulled");
		await page.UntilAsync(() => page.All("#search-list .row").Any(static row => row.Text.Contains("Share when pulled", StringComparison.Ordinal)));
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.FocusedId == "blend-share-pulled");
		// Closed by hand, it is closed.
		await page.ClickAsync(Advanced);
		Assert.False(page.Has("#blend-share-pulled"));
	}

	[Fact]
	public async Task AnUndoneNumber_IsNamed_AndShowOpensThem()
	{
		await using var page = await OpenAsync(("first", Blend()));
		await page.ClickAsync(Advanced);
		await page.EnterAsync("#blend-share-pulled", "0.8");
		await page.ClickAsync(Advanced);
		Assert.Equal(("▸ Advanced, 1 changed", "Share when pulled 0.8"), (page.Text(Advanced), page.One(Advanced)["title"]));

		await page.PressAsync("Ctrl+z");
		Assert.Equal("▸ Advanced", page.Text(Advanced));
		await page.ClickAsync(page.All(".toast[data-about=undone] button").Single(static button => button.Text == "Show"));
		Assert.Equal("blend-share-pulled", page.FocusedId);
	}

	[Fact]
	public async Task ABlend_HasThoseThatOnlyMatterWhileItHolds_OnlyThen()
	{
		await using var page = await OpenAsync(("first", Blend(""", "restThreshold": 0.05, "leverSmoothingMs": 20, "factorHigh": 0.8""")));
		Assert.Equal("▸ Advanced, 2 changed", page.Text(Advanced));
		await page.ClickAsync(Advanced);
		Assert.Equal(["Share at rest", "Share when pulled", "Smooth lever, ms"], Labels());

		await page.ClickAsync("#blend-holds");
		Assert.Equal(["Share at rest", "Share when pulled", "At rest up to", "Fade time, ms", "Smooth lever, ms"], Labels());
		await page.EnterAsync("#blend-fade-time", "200");
		await BlendAsync(page, static blend => blend.OffsetDecayMs == 200);
		await page.EnterAsync("#blend-share-rest", "0.1");
		await page.EnterAsync("#blend-share-pulled", "1");
		await page.EnterAsync("#blend-rest", "0.001");
		await page.EnterAsync("#blend-fade-time", "");
		await BlendAsync(page, static blend => blend is { FactorLow: 0.1, FactorHigh: null, RestThreshold: null, OffsetDecayMs: null, LeverSmoothingMs: 20 });

		string[] Labels() => [..page.All("#blend-rare label span").Select(static label => label.Text)];
	}

	[Fact]
	public async Task TheLeverCurve_CanBeAShared_OrAnOwnOneWithItsNumbers()
	{
		await using var page = await OpenAsync(("first", Blend()));
		await page.ClickAsync(Advanced);
		Assert.Equal(["None", "Own curve", "Early"], page.All("#blend-lever-curve option").Select(static option => option.Text));

		await page.ChooseAsync("#blend-lever-curve", "Early");
		await BlendAsync(page, static blend => blend.FactorCurve is CurveReferenceDto { Curve: "early" });
		Assert.False(page.Has("#graph-lever-curve"));

		// It starts as the shared one, which stays as it is.
		await page.ChooseAsync("#blend-lever-curve", "Own curve");
		Assert.True(page.Has("#graph") && page.Has("#graph-lever-curve"));
		await page.EnterAsync("#p-exponent-lever-curve", "0.15");
		await BlendAsync(page, static blend => blend is { FactorCurve: CurveDto { Name: null, Exponent: 0.15 }, Normal: CurveDto { Exponent: null } });
		Assert.Equal(0.3, ((CurveDto)page.Host.Stored("rare").Curves!["early"]).Exponent);

		await page.ClickAsync(Advanced);
		Assert.Equal("Lever curve exponent 0.15", page.One(Advanced)["title"]);
		await page.PressAsync("Ctrl+z");
		await page.ClickAsync(page.All(".toast[data-about=undone] button").Single(static button => button.Text == "Show"));
		Assert.Equal("p-exponent-lever-curve", page.FocusedId);

		await page.ChooseAsync("#blend-lever-curve", "None");
		await BlendAsync(page, static blend => blend.FactorCurve is null);
	}

	private const string Slider = """[{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } }]""";


	private static string Early(string factors, string more = "") => Blend($$""", "factorCurve": { "kind": "curve", "exponent": 0.15 }{{more}}""").Replace(Lever, factors, StringComparison.Ordinal);

	private static string? AtLever(EditorPage page, string key = "") => page.Has(LeverDotOf(key)) ? page.One(LeverDotOf(key))["aria-label"] : null;
	private static string LeverDotOf(string key) => $"#lever-dot{key}-lever-curve";

	/// <summary>The graph of the lever's curve goes from 0 to 1, and says where the simulated lever is. Dragging in it moves that.</summary>
	[Theory]
	[InlineData("")]
	[InlineData("-step1")]
	public async Task TheLeverCurve_ShowsWhereTheSimulatedLeverIs(string key)
	{
		var blend = Early(Slider);
		await using var page = await OpenAsync(("first", key.Length == 0 ? blend : $$"""{ "kind": "chain", "steps": [{ "kind": "curve", "max": 0.5 }, {{blend}}] }"""));
		if (key.Length > 0)
		{
			await page.ClickAsync("#stage-step-1");
		}

		await page.ClickAsync(Advanced + key);
		var graph = $"#graph{key}-lever-curve";
		Assert.Equal("0 0 388 134", page.One(graph)["viewBox"]);
		Assert.StartsWith("M12 122L", page.One($"#curve-path{key}-lever-curve")["d"], StringComparison.Ordinal);
		Assert.EndsWith("L376 12", page.One($"#curve-path{key}-lever-curve")["d"], StringComparison.Ordinal);
		Assert.Equal("Lever 0%, gives 0%", AtLever(page, key));

		await page.FillAsync("#blend-lever-0", "40");
		await page.UntilAsync(() => AtLever(page, key) == "Lever 40%, gives 87%");
		Assert.Equal("157.6", page.One($"{LeverDotOf(key)} circle")["cx"]);

		// 364 pixels of the graph are the whole way, and 110 its height.
		await page.PlaceAsync(graph, 0, 134, 388);
		await page.PointerAsync(graph, "down", 0);
		await page.UntilAsync(() => AtLever(page, key) == "Lever 0%, gives 0%");
		await page.PointAtAsync(graph, 194, 0);
		await page.PointerAsync(graph, "up", 0);
		await page.UntilAsync(() => AtLever(page, key) == "Lever 50%, gives 90%");
		Assert.Equal("50", page.One("#blend-lever-0").Value);

		await page.PointerAsync($"#handle-exponent{key}-lever-curve", "down", 0);
		await page.PointerAsync(graph, "move", 11);
		await page.PointerAsync(graph, "up", 11);
		await page.UntilAsync(() => AtLever(page, key) == "Lever 50%, gives 80%");
		Assert.Equal("0.32", page.One($"#p-exponent{key}-lever-curve").Value);

		await page.ChooseAsync($"#blend-lever-curve{key}", "None");
		Assert.Null(AtLever(page, key));
	}

	[Fact]
	public async Task TheLeverCurve_FollowsTheRealLever_WhileTheProfileRuns()
	{
		var host = new EditorHost(Kinds, With(("first", Early(Slider, ", \"leverSmoothingMs\": 0")))) { IsRunning = true };
		var run = new LiveRun(host);
		await using var page = await EditorPage.OpenAsync(host.With(Connected));
		await page.ClickAsync("main [data-route=first]");
		await page.ClickAsync(Advanced);
		await page.FillAsync("#blend-lever-0", "100");
		await page.UntilAsync(() => AtLever(page) == "Lever 100%, gives 100%");

		// Nobody knows yet where the real one is.
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);
		run.Set("first", LiveRun.Axis(0.5) with { Blend = 0.0 });
		run.Move("left", Axis.Slider1, -0.2);
		await page.UntilAsync(() => AtLever(page) == "Lever 40%, gives 87%");
		// Only the lever moves, so the route has nothing new to say.
		run.Move("left", Axis.Slider1, -1.0);
		await page.UntilAsync(() => AtLever(page) == "Lever 0%, gives 0%");
	}

	/// <summary>Always, and not only while there is another "Own curve" above.</summary>
	[Fact]
	public async Task TheSelectOfASide_SaysWhichOneItIs()
	{
		await using var page = await OpenAsync(("first", Blend()), ("second", $$"""{ "kind": "whenPressed", "buttons": [{ "kind": "button", "device": "left", "button": 1 }], "pressed": {{Blend()}} }"""));
		Assert.Equal("Normal", page.Text("label[for=side-select]"));
		await page.ClickAsync("#tab-precision");
		Assert.Equal("Precision", page.Text("label[for=side-select]"));

		await page.ClickAsync("main [data-route=second]");
		Assert.Equal("While not held", page.Text("label[for=stage-select-else]"));
		await page.ClickAsync("#stage-tab-held");
		Assert.Equal(["While held", "Normal"], page.All("[id^=stage-pick] label").Select(static label => label.Text));
	}

	[Fact]
	public async Task AnEmptyFadeTime_SaysNever()
	{
		await using var page = await OpenAsync(("first", Blend(""", "stateful": true""")));
		await page.ClickAsync(Advanced);
		Assert.Equal("never", page.One("#blend-fade-time")["placeholder"]);
		Assert.NotEqual("never", page.One("#blend-smooth")["placeholder"]);
	}

	/// <summary>The arrow of a comparison leads to the route. "Advanced" is open there if it has something that is listed.</summary>
	[Theory]
	[InlineData("own", true)]
	[InlineData("time", false)]
	[InlineData("blend", true)]
	[InlineData("step", true)]
	[InlineData("shared", true)]
	[InlineData("range", false)]
	public async Task TheWayFromAComparison_OpensThem_ForNow(string changed, bool isOpen)
	{
		const string version = "20201220-100000-000";
		var (before, after) = (State(false), State(true));
		await using var page = await EditorPage.OpenAsync(new EditorHost(Kinds, after).WithVersion(version, before).With(Connected));
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has($"#pf-version-{version}"));
		await page.ClickAsync($"#pf-version-{version}");
		await page.UntilAsync(() => page.Has(".ver-change"));

		await page.ClickAsync(".ver-change a.go");
		var line = changed is "own" or "time" ? OwnAdvanced : changed == "step" ? "#blend-advanced-step0" : Advanced;
		await page.UntilAsync(() => page.Has(line) && page.One(line)["aria-expanded"] == (isOpen ? "true" : "false"));
		Assert.DoesNotContain("blend-", page.FocusedId ?? string.Empty, StringComparison.Ordinal);
		Assert.DoesNotContain("custom-", page.FocusedId ?? string.Empty, StringComparison.Ordinal);

		// It isn't remembered.
		var (other, first) = changed == "shared" ? ("main [data-modifier=early]", "main [data-modifier=both]") : ("main [data-route=other]", "main [data-route=first]");
		await page.ClickAsync(other);
		await page.ClickAsync(first);
		Assert.Equal("false", page.One(line)["aria-expanded"]);

		ProfileDocument State(bool isAfter)
		{
			var high = isAfter ? """, "factorHigh": 0.8""" : string.Empty;
			var document = With(("first", changed switch
			{
				"own" => Own("smooth", $"\"needed\": 1, \"strength\": {(isAfter ? "0.7" : "0.6")}"),
				"time" => Own("smooth", $"\"needed\": 1, \"time\": {(isAfter ? "7" : "6")}"),
				"blend" => Blend(high),
				"step" => $$"""{ "kind": "chain", "steps": [{{Blend(high)}}, { "kind": "curve", "max": 0.5 }] }""",
				"shared" => """{ "kind": "ref", "curve": "both" }""",
				_ => Blend(isAfter ? """, "offsetFadeStart": 0.8, "stateful": true""" : """, "offsetFadeStart": 0.7, "stateful": true"""),
			}), ("other", """{ "kind": "curve" }"""));
			return changed != "shared" ? document : document with { Curves = document.Curves!.SetItem("both", ((AxisRouteDto)With(("first", Blend(high))).Routes!.Value[0]).Modifier! with { Name = "Both" }) };
		}
	}

	[Fact]
	public async Task AnythingElseThanACurveForTheLever_CanOnlyBeRemoved()
	{
		await using var page = await OpenAsync(("first", Blend($$""", "factorCurve": {{Own("plain", "")}}""")));
		Assert.Equal("Lever curve Plain", page.One(Advanced)["title"]);
		await page.ClickAsync(Advanced);
		Assert.Equal("Plain", page.Text("#blend-lever-curve"));

		await page.ClickAsync("#blend-lever-curve-remove");
		Assert.Equal("None", page.All("#blend-lever-curve option")[0].Text);
		await BlendAsync(page, static blend => blend.FactorCurve is null);
	}

	/// <summary>The ids of a blend inside of another one begin with those of the outer one.</summary>
	[Fact]
	public async Task ABlendInsideOfABlend_OpensAlone()
	{
		await using var page = await OpenAsync(("first", $$"""{ "kind": "blended", "normal": {{Blend(""", "factorLow": 0.2""")}}, "precision": { "kind": "curve" }, "factors": {{Lever}} }"""));
		Assert.Equal("Share at rest 0.2", page.One("#blend-advanced-normal")["title"]);
		await page.ClickAsync(Advanced);
		await page.EnterAsync("#blend-share-rest-normal", "0.4");
		await page.ClickAsync(Advanced);

		await page.PressAsync("Ctrl+z");
		await page.ClickAsync(page.All(".toast[data-about=undone] button").Single(static button => button.Text == "Show"));
		Assert.True(page.Has("#blend-share-rest-normal"));
		Assert.False(page.Has("#blend-share-rest"));
	}

	[Theory]
	[InlineData("factorCurve/exponent", "p-exponent-lever-curve")]
	[InlineData("factorCurve", "blend-lever-curve")]
	[InlineData("factorHigh", "blend-share-pulled")]
	[InlineData("normal/factorLow", "blend-share-rest-normal")]
	[InlineData("normal/factorCurve/curve", "blend-lever-curve-normal")]
	[InlineData("precision/factorLow", "blend-share-rest-precision")]
	public void ASetting_IsFoundByItsPath(string path, string field)
	{
		var inner = Blend(""", "factorCurve": { "kind": "ref", "curve": "early" }""");
		var document = With(("first", $$"""{ "kind": "blended", "normal": {{inner}}, "precision": { "kind": "ref", "curve": "both" }, "factors": {{Lever}}, "factorCurve": { "kind": "curve", "exponent": 0.2 } }"""));
		document = document with { Curves = document.Curves!.SetItem("both", ((AxisRouteDto)With(("first", Blend())).Routes!.Value[0]).Modifier!) };

		Assert.Equal(field, StagePlace.Of(document, document.Routes!.Value[0], ["modifier", ..path.Split('/')])?.Field);
	}
}