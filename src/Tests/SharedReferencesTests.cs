using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What uses a shared modifier, and what is there instead once it is removed.</summary>
public sealed class SharedReferencesTests
{
	private const string Lever = """{ "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } }""";
	private const string Gone = """ "gone": { "kind": "curve", "name": "Stick", "exponent": 1.8 } """;
	private const string Left = """ "left": { "kind": "curve", "name": "Calm", "max": 0.4 } """;

	private static string Ref(string id) => $$"""{ "kind": "ref", "curve": "{{id}}" }""";

	private static string Steps(params string[] steps) => $$""" "kind": "chain", "steps": [ {{string.Join(", ", steps)}} ] """;

	private static ProfileDocument Parse(string modifier, string curves = "") => ProfileJson.Parse(Json(
		AxisRoute("roll", extra: $", \"modifier\": {modifier}") + ", " + AxisRoute("pitch", source: "y", target: "y"), curves: $"{Gone}, {Left}{(curves.Length > 0 ? ", " : null)}{curves}"));

	private static ModifierDto? Roll(ProfileDocument document) => RouteModifier.Get(document.Routes!.Value[0]);

	private static void AssertIsGone(ProfileDocument document)
	{
		Assert.False(document.Curves?.ContainsKey("gone") ?? false);
		Assert.DoesNotContain("\"gone\"", ProfileJson.Write(document), StringComparison.Ordinal);
		Assert.DoesNotContain(ProfileValidator.Validate(LoadedProfile.FromDocument(document)), static problem => problem.Severity == ProblemSeverity.Error);
	}

	[Theory]
	[InlineData("""{ "kind": "ref", "curve": "gone" }""")]
	[InlineData("""{ "kind": "ref", "curve": "GONE" }""")]
	[InlineData($$"""{ "kind": "blended", "normal": { "kind": "ref", "curve": "gone" }, "precision": { "kind": "ref", "curve": "gone" }, "factors": [ {{Lever}} ], "factorCurve": { "kind": "ref", "curve": "gone" } }""")]
	[InlineData("""{ "kind": "whenPressed", "buttons": [ { "kind": "button", "device": "stick", "button": 1 } ], "pressed": { "kind": "ref", "curve": "gone" }, "notPressed": { "kind": "ref", "curve": "gone" } }""")]
	[InlineData("""{ "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" }, "modifier": { "kind": "ref", "curve": "gone" } }""")]
	[InlineData("""{ "kind": "chain", "steps": [ { "kind": "ref", "curve": "gone" }, { "kind": "smoothing" } ] }""")]
	[InlineData("""{ "kind": "chain", "steps": [ { "kind": "chain", "steps": [ { "kind": "ref", "curve": "gone" }, { "kind": "curve", "max": 0.5 } ] }, { "kind": "smoothing" } ] }""")]
	public void NothingPointsAtOneThatIsGone(string modifier)
	{
		var document = Parse(modifier);
		Assert.Equal(("1 route", "1 route uses it."), (SharedReferences.Of(document, "gone").Text, SharedReferences.Of(document, "gone").Sentence));

		foreach (var after in new[] { SharedReferences.RemoveWithCopies(document, "gone"), SharedReferences.RemoveFor(document, "gone", "left"), SharedReferences.RemoveFor(document, "gone", null) })
		{
			AssertIsGone(after);
			Assert.Same(document.Routes!.Value[1], after.Routes!.Value[1]);
			Assert.Same(document.Curves!["left"], after.Curves!["left"]);
		}

		Assert.Single(SharedReferences.Of(SharedReferences.RemoveFor(document, "gone", "left"), "left").Routes);
	}

	[Fact]
	public void EachGetsItsOwnCopy_AndDoesWhatItDid()
	{
		var document = Parse(Ref("gone"), $$""" "both": { "name": "Both", {{Steps(Ref("gone"), """{ "kind": "smoothing" }""")}} } """);
		Assert.Equal("1 route, 1 modifier", SharedReferences.Of(document, "gone").Text);
		Assert.Equal("A change here changes 1 route and 1 other modifier.", ModifierWords.Changes(document, "gone"));

		var after = SharedReferences.RemoveWithCopies(document, "gone");

		Assert.Equal(new CurveDto { Name = "Stick", Exponent = 1.8 }, Roll(after));
		Assert.Equal(new CurveDto { Name = "Stick", Exponent = 1.8 }, Assert.IsType<ModifierChainDto>(after.Curves!["both"]).Steps[0]);
	}

	[Fact]
	public void WithoutAnother_ItIsAStraightLine()
	{
		Assert.Null(Roll(SharedReferences.RemoveFor(Parse(Ref("gone")), "gone", null)));

		// A straight line as a step does nothing, so the one step that is left takes the place of the list, and its name.
		var document = Parse(Ref("both"), $$""" "both": { "name": "Both", {{Steps(Ref("gone"), Ref("left"))}} } """);
		Assert.Equal(new CurveDto { Name = "Both", Max = 0.4 }, SharedReferences.RemoveFor(document, "gone", null).Curves!["both"]);
	}

	[Fact]
	public void SettingsOfExtensions_CountAndChangeToo()
	{
		var document = Parse($$"""{ "kind": "custom", "type": "a.b", "values": { "inner": [ {{Ref("gone")}} ] } }""");
		Assert.Equal(["roll"], SharedReferences.Of(document, "gone").Routes);

		Assert.Contains("\"curve\": \"left\"", ProfileJson.Write(SharedReferences.RemoveFor(document, "gone", "left")), StringComparison.Ordinal);
		Assert.Contains("1.8", ProfileJson.Write(SharedReferences.RemoveWithCopies(document, "gone")), StringComparison.Ordinal);
		Assert.DoesNotContain("\"gone\"", ProfileJson.Write(SharedReferences.RemoveFor(document, "gone", null)), StringComparison.Ordinal);
	}

	[Fact]
	public void OneThatHasItInside_CanNotTakeItsPlace()
	{
		var document = Parse(Ref("gone"), $$""" "both": { "name": "Both", {{Steps(Ref("gone"), Ref("left"))}} } """);

		Assert.True(SharedReferences.CanReplace(document, "gone", "left"));
		Assert.False(SharedReferences.CanReplace(document, "gone", "both"));
		Assert.False(SharedReferences.CanReplace(document, "gone", "gone"));
		Assert.Equal("Not used", SharedReferences.Of(document, "both").Text);
	}
}