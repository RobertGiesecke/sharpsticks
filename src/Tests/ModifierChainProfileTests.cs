using System.Text.Json.Nodes;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Several modifiers one after the other, in a profile and in what the editor says of it.</summary>
public sealed class ModifierChainProfileTests
{
	private const string Lever = """{ "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } }""";
	private const string Soft = """{ "kind": "curve", "exponent": 2 }""";
	private const string Half = """{ "kind": "curve", "max": 0.5 }""";
	private const string Blend = $$"""{ "kind": "blended", "normal": {{Soft}}, "precision": {{Half}}, "factors": [ {{Lever}} ] }""";

	private static string Chain(params string[] steps) => $$"""{ "kind": "chain", "steps": [ {{string.Join(", ", steps)}} ] }""";

	private static string Ref(string id) => $$"""{ "kind": "ref", "curve": "{{id}}" }""";

	private static string Route(string? modifier) => AxisRoute(extra: modifier is null ? "" : $", \"modifier\": {modifier}");

	private static ProfileDocument Parse(string? modifier, string curves = "") => ProfileJson.Parse(Json(Route(modifier), curves: curves));

	private static int Version(ProfileDocument document) => JsonNode.Parse(ProfileJson.Write(document))!["formatVersion"]!.GetValue<int>();

	[Fact]
	public void ItIsReadAndWritten()
	{
		var document = Parse(Chain(Half, Ref("c"), Chain(Soft, Blend)), $"\"c\": {Chain(Soft, Half)}");
		var text = ProfileJson.Write(document);
		Assert.Equal(text, ProfileJson.Write(ProfileJson.Parse(text)));
		var steps = Assert.IsType<ModifierChainDto>(((AxisRouteDto)ProfileJson.Parse(text).Routes!.Value[0]).Modifier).Steps;
		Assert.Equal(new CurveDto { Max = 0.5 }, steps[0]);
		Assert.Equal(new CurveReferenceDto { Curve = "c" }, steps[1]);
		Assert.Equal(2, Assert.IsType<ModifierChainDto>(steps[2]).Steps.Length);
	}

	/// <summary>An app from before says that it needs an update for such a profile, and goes on reading all others.</summary>
	[Fact]
	public void OnlyAProfileWithOne_HasTheNewerVersion()
	{
		var chain = Chain(Half, Soft);
		var custom = $$"""{ "type": "my.type", "values": { "inner": [ { "deep": {{chain}} } ] } }""";
		string[] routes =
		[
			Route(chain),
			Route(Blend.Replace(Soft, chain)),
			Route($$"""{ "kind": "blended", "normal": {{Soft}}, "precision": {{Half}}, "factors": [ {{chain}} ] }"""),
			Route($$"""{ "kind": "whenPressed", "buttons": [], "pressed": {{chain}} }"""),
			Route(Lever.Replace("} }", $"}}, \"modifier\": {chain} }}")),
			Route($"{{ \"kind\": \"custom\", {custom[1..]}"),
			$$"""{ "kind": "axisToMouse", "id": "m", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "direction": "x", "modifier": {{chain}} }""",
			$$"""{ "kind": "mergedAxis", "id": "m", "layer": "main", "first": { "source": { "kind": "axis", "device": "stick", "axis": "x" } }, "second": { "source": { "kind": "axis", "device": "stick", "axis": "y" }, "modifier": {{chain}} }, "mode": "average", "target": { "output": "vjoy", "axis": "x" } }""",
			$$"""{ "kind": "fineAxis", "id": "f", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "y" }, "fineScale": 0.2, "switchAxes": [ {{chain}} ] }""",
			$$"""{ "kind": "macro", "id": "b", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 1 }, "onPress": [ { "kind": "custom", {{custom[1..]}} ] }""",
		];
		Assert.All(routes, route =>
		{
			Assert.Equal(ProfileDocument.ChainFormatVersion, Version(ProfileJson.Parse(Json(route))));
			// Without the chain it is a profile as before.
			Assert.Equal(ProfileDocument.CurrentFormatVersion, Version(ProfileJson.Parse(Json(route.Replace(chain, Half)))));
		});
		Assert.Equal(3, Version(Parse(null, $"\"c\": {chain}")));
		Assert.Equal(3, Version(ProfileJson.Parse(Json(layers: $$"""{ "id": "a", "onDeactivated": [ { "kind": "custom", {{custom[1..]}} ] }"""))));
		Assert.Equal(3, Version(ProfileJson.Parse(Json().Replace("\"curves\":", $$"""
			"computed": { "s": { "type": "my.type", "settings": { "inner": {{chain}} } } }, "curves":
			"""))));
	}

	[Fact]
	public void TheVersion_GoesBackWithTheLastOne()
	{
		var before = Parse(Half);
		var with = RouteModifier.Replace(before, "roll", static route => RouteModifier.Set(route, ModifierChainDto.Of([new CurveDto(), RouteModifier.Get(route)!])));
		Assert.Equal(3, Version(with));
		var after = RouteModifier.Replace(ProfileJson.Parse(ProfileJson.Write(with)), "roll", static route => RouteModifier.Set(route, ModifierChainDto.Of([((ModifierChainDto)RouteModifier.Get(route)!).Steps[1]])));
		Assert.Equal(ProfileJson.Write(before), ProfileJson.Write(after));
		Assert.Null(ModifierChainDto.Of([]));
	}

	[Fact]
	public void AFileOfALaterVersion_AsksForAnUpdate()
	{
		var problem = Assert.Single(Assert.Throws<ProfileException>(static () => ProfileJson.Parse("""{ "formatVersion": 99, "id": "x" }""")).Problems);
		Assert.Equal("This profile was written by a newer SharpSticks (format 99). Update SharpSticks to open it.", problem.Message);
	}

	private static string[] Problems(string modifier, string curves = "") =>
		[..ProfileValidator.Validate(Load(Json(Route(modifier), curves: curves))).Select(static problem => $"{problem.Severity} {problem.Code} {problem.Path}")];

	[Fact]
	public void EachStepIsChecked()
	{
		Assert.Empty(Problems(Chain(Soft, Blend, Half)));
		Assert.Equal(["Error value.range routes[0].modifier.steps[1].exponent"], Problems(Chain(Half, """{ "kind": "curve", "exponent": 0 }""")));
		Assert.Equal(["Error curve.unknown routes[0].modifier.steps[0].curve"], Problems(Chain(Ref("gone"), Half)));
		Assert.Equal(["Warning chain.no-step routes[0].modifier.steps"], Problems(Chain()));
	}

	[Fact]
	public void StepsBeforeAnotherAxis_HaveNoEffect()
	{
		Assert.Empty(Problems(Chain(Lever, Soft)));
		Assert.Equal(["Warning chain.no-effect routes[0].modifier.steps[1]"], Problems(Chain(Soft, Lever, Half)));
		// Also if the other axis is in a shared one, however deep.
		Assert.Equal(["Warning chain.no-effect routes[0].modifier.steps[1]"], Problems(Chain(Soft, Ref("a")), $"\"a\": {Ref("b")}, \"b\": {Chain(Lever, Half)}"));
		// Inside of a blend the other side still depends on the input.
		Assert.Empty(Problems(Chain(Soft, Blend.Replace(Half, Lever))));
	}

	[Fact]
	public void ASharedOneThatLeadsBackToItself_IsAnError() =>
		Assert.Equal(["Error curve.cycle curves.a", "Error curve.cycle curves.b"], Problems(Ref("a"), $"\"a\": {Chain(Half, Ref("b"))}, \"b\": {Chain(Ref("a"), Soft)}"));

	[Fact]
	public void ThePageWorksOutTheSameAsTheProfile()
	{
		var document = Parse(Chain(Ref("c"), Half), $"\"c\": {Chain(Soft, """{ "kind": "curve", "max": 1.5 }""")}");
		var value = StageMath.Apply(document, RouteModifier.Get(document.Routes!.Value[0]), 0.8, StageInputs.AtRest);
		Assert.Equal(0.8 * 0.8 * 1.5 * 0.5, value, 1e-9);
	}

	[Fact]
	public void WhatItUses_IsFound()
	{
		var document = Parse(Chain(Half, Chain(Soft, Ref("outer"))), $"\"outer\": {Chain(Soft, Blend.Replace(Half, Ref("inner")))}, \"inner\": {Half}, \"spare\": {Half}");
		var route = document.Routes!.Value[0];
		Assert.Equal([("inner", 1, false), ("outer", 1, false), ("spare", 0, true)], SharedModifiers.Of(document).Select(static entry => (entry.Id, entry.Uses, entry.IsUnused)).OrderBy(static entry => entry.Id));
		Assert.Equal("step1/step1/step1/precision", DetailsCurves.StageOf(document, route, "inner"));
		Assert.Single(ModifierStages.Blends(document, RouteModifier.Get(route)));
		Assert.Same(document, SharedModifiers.Remove(document, "inner"));
	}

	[Fact]
	public void TheAxesInItsSteps_CanBeReadInAnotherWay()
	{
		var document = Parse(Chain(Half, Lever.Replace("\"z\"", "\"z\", \"invert\": true")));
		var use = Assert.Single(RouteReading.InnerUses(document, document.Routes!.Value[0]));
		Assert.Equal("modifier.steps[1].source", use.Input.Path);
		var after = RouteReading.ChooseInner(document, "roll", use.Input.Path, AxisBase.Raw);
		Assert.Equal(AxisBase.Raw, Assert.Single(RouteReading.InnerUses(after, after.Routes!.Value[0])).Input.Source.Base);
	}

	[Fact]
	public void AWholeList_CanBeShared()
	{
		var before = Parse(Chain(Half, Blend));
		var after = SharedModifiers.Share(before, "roll", ModifierPart.Whole, "c-1", "Aim");
		Assert.Equal(new CurveReferenceDto { Curve = "c-1" }, RouteModifier.Get(after.Routes!.Value[0]));
		Assert.Equal("Aim", Assert.IsType<ModifierChainDto>(after.Curves!["c-1"]).Name);
		Assert.Equal(2, Assert.IsType<ModifierChainDto>(RouteModifier.Get(SharedModifiers.MakeUnique(after, "roll", ModifierPart.Whole, "Roll").Routes!.Value[0])).Steps.Length);
		Assert.Equal(("Aim", "2 steps"), (RouteModifier.Shape(after, RouteModifier.Get(after.Routes.Value[0])), SearchItems.Describe(after.Curves["c-1"])));
	}

	[Theory]
	[InlineData("exponent 2", Soft)]
	[InlineData("Stick, then exponent 2", """{ "kind": "ref", "curve": "c" }""", Soft)]
	[InlineData("exponent 2, then 2 more", Soft, Half, """{ "kind": "ref", "curve": "c" }""")]
	public void ItIsCalledByItsSteps(string expected, params string[] steps)
	{
		var document = Parse(Chain(steps), """ "c": { "kind": "curve", "name": "Stick", "max": 0.5 } """);
		Assert.Equal(expected, RouteModifier.Shape(document, RouteModifier.Get(document.Routes!.Value[0])));
	}

	[Theory]
	[InlineData("Linear", """{ "kind": "curve", "max": 1, "exponent": 1 }""")]
	[InlineData("max 0.8, exponent 2", """{ "kind": "curve", "exponent": 2, "max": 0.8 }""")]
	[InlineData("max 0.8, exponent 2 and more", """{ "kind": "curve", "exponent": 2, "max": 0.8, "saturation": 0.9 }""")]
	[InlineData("Fine", """{ "kind": "curve", "name": "Fine", "exponent": 2 }""")]
	// By what it is, not by its id.
	[InlineData("exponent 3", """{ "kind": "ref", "curve": "plain" }""")]
	[InlineData("Missing curve", """{ "kind": "ref", "curve": "none" }""")]
	// Those that lead back to themselves are a problem of the profile, but the page has to show it.
	[InlineData("exponent 3, then 2 steps", """{ "kind": "ref", "curve": "circle" }""")]
	[InlineData("Shared curve", """{ "kind": "ref", "curve": "single" }""")]
	[InlineData("Shared curve", """{ "kind": "ref", "curve": "self" }""")]
	// Which steps are inside another modifier, and which come after it.
	[InlineData("max 0.5 + 2 steps", """{ "kind": "blended", "normal": { "kind": "curve", "max": 0.5 }, "precision": { "kind": "chain", "steps": [{ "kind": "curve" }, { "kind": "curve", "max": 0.5 }] }, "factors": [] }""")]
	[InlineData("2 steps, then Linear", """{ "kind": "chain", "steps": [{ "kind": "chain", "steps": [{ "kind": "curve", "max": 0.5 }, { "kind": "curve" }] }, { "kind": "curve" }] }""")]
	public void ARow_SaysWhatDiffersFromAStraightLine(string expected, string modifier)
	{
		var document = Parse(modifier, """
			"plain": { "kind": "curve", "exponent": 3 }, "self": { "kind": "ref", "curve": "self" }, "single": { "kind": "chain", "steps": [{ "kind": "ref", "curve": "single" }] },
			"circle": { "kind": "chain", "steps": [{ "kind": "ref", "curve": "plain" }, { "kind": "ref", "curve": "circle" }] }
			""");
		Assert.Equal(expected, RouteRowsBuilder.Shape(document, RouteModifier.Get(document.Routes!.Value[0])));
	}

	private static string Line(ChangedSetting setting) =>
		setting.Before is null && setting.After.Length == 0 ? setting.Name : $"{setting.Name}: {(setting.Before is null ? null : $"{setting.Before} → ")}{setting.After}{(setting.Here is null ? null : $", here {setting.Here}")}";

	private static string[] Changed(string before, string after, string? origin = null)
	{
		const string curves = """ "c": { "kind": "curve", "name": "Stick", "max": 0.5 } """;
		var now = Parse(after, curves);
		return [..Assert.Single(VersionChanges.Compare(new("test", 1, now), Parse(before, curves), now, origin is null ? null : Parse(origin, curves))).Settings.Select(Line)];
	}

	private static string Max(double max) => $$"""{ "kind": "curve", "max": {{max.ToString(System.Globalization.CultureInfo.InvariantCulture)}} }""";

	[Fact]
	public void AComparison_NamesTheStep()
	{
		var stick = Ref("c");
		Assert.Equal(["Step 2, exponent: 2 → 3"], Changed(Chain(stick, Soft), Chain(stick, Soft.Replace("2", "3"))));
		// As for a blend that is no step.
		Assert.Equal(["Step 2, precision, max: 0.5 → 0.3", "Step 2, share at rest: 0 → 0.1"], Changed(Chain(stick, Blend), Chain(stick, Blend.Replace("0.5", "0.3").Replace("] }", "], \"factorLow\": 0.1 }"))));
		Assert.Equal(["Step 1, lever: Right stick · Z → Right stick · Y"], Changed(Chain(Blend, stick), Chain(Blend.Replace("\"z\"", "\"y\""), stick)));
		// Another modifier has no words of its own there.
		Assert.Equal(["Step 2: exponent 2 → Stick"], Changed(Chain(Half, Soft), Chain(Half, stick)));
		Assert.Equal(["Step 1, step 2, max: 0.1 → 0.2"], Changed(Chain(Chain(Half, Max(0.1)), Soft), Chain(Chain(Half, Max(0.2)), Soft)));
		Assert.Equal(["Modifier: exponent 2 → exponent 2, then Stick"], Changed(Soft, Chain(Soft, stick)));
	}

	[Fact]
	public void AComparison_FindsTheStepsThatStayed()
	{
		var stick = Ref("c");
		// One in front moves the others, which are the same all the same.
		Assert.Equal(["Step 1 added: Stick"], Changed(Chain(Soft, Half), Chain(stick, Soft, Half)));
		Assert.Equal(["Step 2 removed: Stick"], Changed(Chain(Soft, stick, Half), Chain(Soft, Half)));
		Assert.Equal(["Order of the steps changed"], Changed(Chain(Soft, stick, Half), Chain(Half, Soft, stick)));
		Assert.Equal(["Step 2 added: max 0.5"], Changed(Chain(Half, Soft), Chain(Half, Half, Soft)));
		// The number is the new one, and for one that is gone the old one.
		Assert.Equal(["Step 1 added: Stick", "Step 3, exponent: 2 → 3"], Changed(Chain(Half, Soft), Chain(stick, Half, Soft.Replace("2", "3"))));
		Assert.Equal(["Step 1, max: 0.1 → 0.2", "Step 3 removed: max 0.3"], Changed(Chain(Max(0.1), stick, Max(0.3)), Chain(Max(0.2), stick)));
		Assert.Equal(["Step 3, max: 0.1 → 0.2", "Order of the steps changed"], Changed(Chain(stick, Half, Max(0.1)), Chain(Half, stick, Max(0.2))));
	}

	[Fact]
	public void StepsThatBothSidesChanged_AreSaidAsThreeLists()
	{
		// "Before" is what is here, "after" what the other branch has.
		Assert.Equal(["Steps: max 0.5, then exponent 2 → max 0.5, then Stick, here max 0.3, then exponent 2"], Changed(Chain(Max(0.3), Soft), Chain(Half, Ref("c")), Chain(Half, Soft)));
		Assert.Equal(["Step 2: exponent 2 → Stick"], Changed(Chain(Half, Soft), Chain(Half, Ref("c")), Chain(Half, Soft)));
	}
	[Theory]
	[InlineData("routes[0].modifier.steps[1].exponent", "curve, step 2, exponent")]
	[InlineData("routes[0].modifier.steps[0].normal.max", "curve, step 1, normal curve, max")]
	[InlineData("routes[0].modifier.steps", "curve, steps")]
	public void AProblem_NamesTheStep(string path, string words) =>
		Assert.EndsWith(", " + words, ProblemPlace.Words(new("test", 1, Parse(Chain(Blend, Soft))), path));
}