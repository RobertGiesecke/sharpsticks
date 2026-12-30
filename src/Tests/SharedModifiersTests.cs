using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Giving the modifier of a route a name in the editor, so that other routes can use it.</summary>
public sealed class SharedModifiersTests
{
	private const string Lever = """{ "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } }""";

	private const string Blend = $$"""{ "kind": "blended", "normal": { "kind": "curve", "exponent": 2 }, "precision": { "kind": "curve", "max": 0.3 }, "factors": [ {{Lever}} ] }""";

	private static ProfileDocument Parse(string? modifier, string curves = "", string second = "") => ProfileJson.Parse(Json(
		AxisRoute("roll", extra: Modifier(modifier)) + ", " + AxisRoute("pitch", source: "y", target: "y", extra: Modifier(second)), curves: curves));

	private static string Modifier(string? modifier) => string.IsNullOrEmpty(modifier) ? "" : $", \"modifier\": {modifier}";

	private static string Ref(string id) => $$"""{ "kind": "ref", "curve": "{{id}}" }""";

	[Theory]
	[InlineData("""{ "kind": "ref", "curve": "c" }""", null)]
	[InlineData("""{ "kind": "blended", "normal": { "kind": "ref", "curve": "c" }, "precision": { "kind": "ref", "curve": "c" }, "factors": [] }""", null)]
	[InlineData("""{ "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "ref", "curve": "c" }, "factors": [] }""", "precision")]
	[InlineData("""{ "kind": "ref", "curve": "b" }""", "precision")]
	[InlineData("""{ "kind": "whenPressed", "buttons": [], "pressed": { "kind": "ref", "curve": "b" } }""", "pressed/precision")]
	[InlineData("""{ "kind": "whenPressed", "buttons": [], "notPressed": { "kind": "ref", "curve": "c" } }""", null)]
	public void A_link_to_a_shared_curve_says_which_part_of_the_modifier_has_it(string modifier, string? stage)
	{
		const string curves = """
		                      "c": { "kind": "curve", "name": "C", "exponent": 2 },
		                      "b": { "kind": "blended", "name": "B", "normal": { "kind": "curve" }, "precision": { "kind": "ref", "curve": "c" }, "factors": [] }
		                      """;
		var document = Parse(modifier, curves);
		Assert.Equal(stage, DetailsCurves.StageOf(document, document.Routes!.Value[0], "c"));
	}

	private static ModifierDto? ModifierOf(ProfileDocument document, string route) =>
		RouteModifier.Get(document.Routes!.Value.Single(entry => entry.Id == route));

	/// <summary>What the routes do, without the names of shared entries.</summary>
	private static string Compiled(ProfileDocument document)
	{
		var profile = LoadedProfile.FromDocument(document);
		Assert.DoesNotContain(ProfileValidator.Validate(profile), static problem => problem.Severity == ProblemSeverity.Error);
		var routes = ProfileCompiler.Compile(profile, new Dictionary<string, int> { ["stick"] = 0 }).Routes;
		return string.Join('\n', routes.Cast<AxisRoute>().Select(static route => route.Modifier is BlendedAxisCurve blend
			? $"{blend.NormalCurve} {blend.PrecisionCurve} {string.Join(' ', blend.ModifierAxes)}"
			: (route.Modifier ?? new AxisCurve()).ToString()));
	}

	[Theory]
	[InlineData(null)]
	[InlineData("""{ "kind": "curve", "exponent": 1.6, "name": "Old", "autoName": true }""")]
	[InlineData(Blend)]
	[InlineData($$"""{ "kind": "whenPressed", "buttons": [ { "kind": "button", "device": "stick", "button": 1 } ], "pressed": { "kind": "curve", "max": 0.5 } }""")]
	[InlineData(Lever)]
	public void Share_MovesTheModifier(string? modifier)
	{
		var before = Parse(modifier);

		var after = SharedModifiers.Share(before, "roll", ModifierPart.Whole, "c-1", " Stick ");

		Assert.Equal(new CurveReferenceDto { Curve = "c-1" }, ModifierOf(after, "roll"));
		var entry = Assert.Single(SharedModifiers.Of(after));
		Assert.Equal(("Stick", 1, false, null), (entry.Name, entry.Uses, entry.IsUnused, entry.Modifier.AutoName));
		Assert.Equal(Compiled(before), Compiled(after));
		Assert.Same(after, SharedModifiers.Share(after, "roll", ModifierPart.Whole, "c-2", "Again"));
	}

	[Fact]
	public void Share_OfOneSide_LeavesTheBlend()
	{
		var before = Parse(Blend);

		var side = SharedModifiers.Share(before, "roll", ModifierPart.Precision, "c-1", "Slow");
		var both = SharedModifiers.Share(side, "roll", ModifierPart.Whole, "c-2", "Aim");
		var all = SharedModifiers.Share(both, "roll", ModifierPart.Normal, "c-3", "Fast");

		var blend = Assert.IsType<BlendedCurveDto>(ModifierOf(side, "roll"));
		Assert.Equal((new CurveDto { Exponent = 2 }, new CurveReferenceDto { Curve = "c-1" }), (blend.Normal, blend.Precision));
		// The blend is a shared one by now, so its curve changes there.
		Assert.Equal(new CurveReferenceDto { Curve = "c-3" }, Assert.IsType<BlendedCurveDto>(all.Curves!["c-2"]).Normal);
		Assert.Equal(new CurveReferenceDto { Curve = "c-2" }, ModifierOf(all, "roll"));
		Assert.Equal(Compiled(before), Compiled(all));
	}

	[Fact]
	public void Names_AreUniqueAndNotEmpty()
	{
		var document = Parse(Ref("a"), """ "a": { "kind": "curve", "name": "Stick" }, "b": { "kind": "curve", "exponent": 1.5 } """);

		Assert.Equal("Enter a name.", SharedModifiers.NameProblem(document, "  "));
		Assert.Equal("Another shared modifier is named “stick”.", SharedModifiers.NameProblem(document, " stick "));
		// One without a name is listed by what it is.
		Assert.NotNull(SharedModifiers.NameProblem(document, "exponent 1.5", "a"));
		Assert.Null(SharedModifiers.NameProblem(document, "STICK", "a"));
		Assert.Equal(("Stick 2", "Pedals"), (SharedModifiers.FreeName(document, "Stick"), SharedModifiers.FreeName(document, "Pedals")));
	}

	[Fact]
	public void Rename_KeepsTheRestAndTakesTheMarkAway()
	{
		var document = Parse(Ref("a"), """ "a": { "kind": "curve", "name": "Stick", "autoName": true, "max": 0.5 } """);

		var after = SharedModifiers.Rename(document, "a", " Aim ");

		Assert.Equal(new CurveDto { Name = "Aim", Max = 0.5 }, after.Curves!["a"]);
		Assert.Same(after, SharedModifiers.Rename(after, "a", "Aim"));
		Assert.Same(after, SharedModifiers.Rename(after, "gone", "Aim"));
	}

	[Fact]
	public void MakeUnique_CopiesForOneRoute()
	{
		var document = Parse(Ref("a"), $$""" "a": { "kind": "curve", "name": "Stick", "max": 0.5 }, "b": {{Blend.Replace("{ \"kind\": \"curve\", \"max\": 0.3 }", Ref("a")).Replace("\"blended\"", "\"blended\", \"name\": \"Aim\"")}} """, Ref("b"));

		var plain = SharedModifiers.MakeUnique(document, "roll", ModifierPart.Whole, "Roll");
		Assert.Equal(new CurveDto { Name = "Stick (Roll)", Max = 0.5 }, ModifierOf(plain, "roll"));

		var whole = Assert.IsType<BlendedCurveDto>(ModifierOf(SharedModifiers.MakeUnique(document, "pitch", ModifierPart.Whole, "Pitch"), "pitch"));
		Assert.Equal(("Aim (Pitch)", new CurveReferenceDto { Curve = "a" }), (whole.Name, whole.Precision));
		Assert.Equal(document.Curves, plain.Curves);

		// A curve inside a shared blend becomes the blend's own, for all of its routes.
		var side = SharedModifiers.MakeUnique(document, "pitch", ModifierPart.Precision, "Pitch");
		Assert.Equal(new CurveReferenceDto { Curve = "b" }, ModifierOf(side, "pitch"));
		Assert.Equal(new CurveDto { Name = "Stick (Pitch)", Max = 0.5 }, Assert.IsType<BlendedCurveDto>(side.Curves!["b"]).Precision);
	}

	[Fact]
	public void OnlyWhatNothingRefersTo_IsUnusedAndCanBeRemoved()
	{
		var custom = $$"""{ "kind": "custom", "type": "a.b", "values": { "inner": [ {{Ref("SET")}} ] } }""";
		var document = Parse(custom, $$""" "set": { "kind": "curve", "name": "D" }, "in": { "kind": "curve", "name": "C" }, "free": { "kind": "whenPressed", "name": "A", "buttons": [], "pressed": {{Ref("in")}} }, "used": { "kind": "curve", "name": "B" } """, Ref("used"));

		Assert.Equal([("A", 0, true), ("B", 1, false), ("C", 0, false), ("D", 0, false)],
			SharedModifiers.Of(document).Select(static entry => (entry.Name, entry.Uses, entry.IsUnused)));
		foreach (var id in (ReadOnlySpan<string>)["set", "in", "used", "gone"])
		{
			Assert.Same(document, SharedModifiers.Remove(document, id));
		}

		// What only the removed one referred to is free then.
		var after = SharedModifiers.Remove(document, "free");
		Assert.True(SharedModifiers.Of(after).Single(static entry => entry.Name == "C").IsUnused);
		Assert.Null(SharedModifiers.Remove(Parse(null, """ "x": { "kind": "curve" } """), "x").Curves);
	}
}
