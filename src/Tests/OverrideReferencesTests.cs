using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What the editor does to overrides and blocks when a mode or a route they depend on changes.</summary>
public sealed class OverrideReferencesTests
{
	private static ProfileDocument Parse(string routes, string layers) => ProfileJson.Parse(Json(routes, layers));

	private static string Replacing(string id, string layer, string replaces) =>
		AxisRoute(id, layer, extra: $$""", "replaces": [ {{replaces}} ]""");

	/// <summary>Null for no list, which is something else than an empty one.</summary>
	private static string? Replaced(ProfileDocument document, string id) =>
		document.Routes!.Value.Single(route => route.Id == id).Replaces is { } ids ? string.Join(' ', ids) : null;

	private static void AssertValid(ProfileDocument document) =>
		Assert.DoesNotContain(ProfileValidator.Validate(LoadedProfile.FromDocument(document)), static problem => problem.Severity == ProblemSeverity.Error);

	[Fact]
	public void AnotherParent_DropsWhatIsNoLongerInherited()
	{
		var before = Parse(
			string.Join(",", AxisRoute("main1"), AxisRoute("a1", "a", "y", "y"),
				Replacing("only", "b", "\"a1\""), AxisRoute("both", "b", "y", "z", """, "replaces": [ "a1", "main1" ]"""),
				AxisRoute("beside", "b", "z", "rx", """, "replaces": []"""), AxisRoute("deep", "c", "y", "y", """, "replaces": [ "a1" ]""")),
			"""
			{ "id": "a" }, { "id": "b", "base": "a", "blocks": [ { "route": "a1" } ] }, { "id": "c", "base": "b", "blocks": [ { "route": "main1" } ] }
			""");

		var after = ModeEdits.SetParent(before, "b", "main");

		Assert.Null(Replaced(after, "only"));
		Assert.Equal("main1", Replaced(after, "both"));
		Assert.Equal("", Replaced(after, "beside"));
		Assert.Null(Replaced(after, "deep"));
		Assert.Null(after.Layers!.Value[2].Blocks);
		Assert.Single(after.Layers.Value[3].Blocks!.Value);
		Assert.Equal(
			"Adjusted 3 routes that overrode something no longer inherited. Removed 1 block of something no longer inherited.",
			OverrideReferences.Describe(before, after));
		AssertValid(after);
		Assert.Single(ProfileJson.Write(after).Split("\"replaces\": []").Skip(1));
	}

	[Fact]
	public void AnotherParent_WithoutOverrides_SaysNothing()
	{
		var before = Parse(string.Join(",", AxisRoute(), Replacing("new", "b", "\"roll\"")), """{ "id": "a" }, { "id": "b", "base": "a" }""");

		var after = ModeEdits.SetParent(before, "b", "main");

		Assert.Equal("roll", Replaced(after, "new"));
		Assert.Null(OverrideReferences.Describe(before, after));
	}

	[Fact]
	public void DeletedMode_LeavesNoEmptyList()
	{
		var before = Parse(
			string.Join(",", AxisRoute(), Replacing("a1", "a", "\"roll\""), AxisRoute("a2", "a", "y", "y"),
				Replacing("b1", "b", "\"a1\""), AxisRoute("b2", "b", "y", "y", """, "replaces": [ "a2" ]""")),
			"""{ "id": "a" }, { "id": "b", "base": "a", "blocks": [ { "route": "a2" } ] }""");

		var after = ModeEdits.Delete(before, "a");

		// The first one takes over what the deleted mode had replaced. The other one has nothing left.
		Assert.Equal("roll", Replaced(after, "b1"));
		Assert.Null(Replaced(after, "b2"));
		Assert.Null(after.Layers!.Value.Single(static layer => layer.Id == "b").Blocks);
		Assert.Equal(["roll", "b1", "b2"], after.Routes!.Value.Select(static route => route.Id));
		Assert.StartsWith("Adjusted 2 routes", OverrideReferences.Describe(before, after));
		AssertValid(after);
	}

	[Fact]
	public void DeletedRoute_LeavesNoEmptyList()
	{
		var before = Parse(string.Join(",", AxisRoute(), Replacing("new", "a", "\"roll\"")), """{ "id": "a" }""");

		var after = OverrideReferences.WithoutRoute(before, "roll");

		Assert.Null(Replaced(after, "new"));
		Assert.Equal("Adjusted 1 route that overrode something no longer inherited.", OverrideReferences.Describe(before, after));
	}
}
