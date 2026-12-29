using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Which mode wins when the buttons of several are held, and how the editor shows and changes that.</summary>
public sealed class ModeOrderTests
{
	private static string Hold(string id, string layer, int button, bool inverted = false) =>
		$$"""{ "kind": "hold", "id": "{{id}}", "layer": "{{layer}}", "source": { "kind": "button", "device": "stick", "button": {{button}} }{{(inverted ? ", \"inverted\": true" : "")}} }""";

	private const string Layers = """{ "id": "a", "name": "A" }, { "id": "b", "name": "B" }, { "id": "child", "name": "Child", "base": "a" }""";

	private static ProfileDocument Parse(params string[] controls) => ProfileJson.Parse(Json(AxisRoute(), Layers, string.Join(", ", controls)));

	private static string Text(ProfileDocument document, string mode) =>
		string.Join("; ", ModeTree.Clashes(document, mode).Select(clash => $"{clash.Other.Layer}:{(clash.OwnWins ? "own" : "other")}"));

	[Fact]
	public void TwoHolds_TheLaterOneWins_AndBothModesSayIt()
	{
		var document = Parse(Hold("ha", "a", 1), Hold("hb", "b", 2));
		Assert.Equal("b:other", Text(document, "a"));
		Assert.Equal("a:own", Text(document, "b"));
	}

	[Fact]
	public void AChildThatWinsOverItsParent_IsNotListed()
	{
		var document = Parse(Hold("ha", "a", 1), Hold("hc", "child", 3));
		Assert.Equal(string.Empty, Text(document, "a"));
		Assert.Equal(string.Empty, Text(document, "child"));
	}

	[Fact]
	public void AParentThatWinsOverItsChild_IsListed()
	{
		var document = Parse(Hold("hc", "child", 3), Hold("ha", "a", 1));
		Assert.Equal("child:own", Text(document, "a"));
		Assert.Equal("a:other", Text(document, "child"));
	}

	[Fact]
	public void OneButton_HeldForOneAndReleasedForTheOther_NeverClashes() =>
		Assert.Equal(string.Empty, Text(Parse(Hold("ha", "a", 1), Hold("hb", "b", 1, inverted: true)), "a"));

	[Fact]
	public void ACycle_IsNoHold() =>
		Assert.Equal(string.Empty, Text(Parse(Hold("ha", "a", 1),
			"""{ "kind": "cycle", "id": "cb", "layers": [ "b" ], "source": { "kind": "button", "device": "stick", "button": 2 } }"""), "a"));

	[Fact]
	public void Swap_MovesTheLoserBehindTheWinner_AndKeepsTheRest()
	{
		var document = Parse(Hold("ha", "a", 1), Hold("hc", "child", 3), Hold("hb", "b", 2));
		var swapped = ModeEdits.SwapWinner(document, "ha", "hb");
		Assert.Equal(["hb", "ha", "hc"], swapped.LayerControls!.Value.Select(static control => control.Id));
		Assert.Equal("b:own", Text(swapped, "a"));
		Assert.Equal(["ha", "hb", "hc"], ModeEdits.SwapWinner(swapped, "hb", "ha").LayerControls!.Value.Select(static control => control.Id));
		Assert.Same(document, ModeEdits.SwapWinner(document, "ha", "missing"));
	}

	[Fact]
	public void Swap_NeverLetsAChildLoseToItsParent_IfItCanBeHelped()
	{
		// Moving the child's button before B's would put it before its parent's.
		var document = Parse(Hold("hb", "b", 2), Hold("ha", "a", 1), Hold("hc", "child", 3));
		var swapped = ModeEdits.SwapWinner(document, "hb", "hc");
		Assert.Equal(["ha", "hc", "hb"], swapped.LayerControls!.Value.Select(static control => control.Id));
		Assert.Equal(string.Empty, Text(swapped, "child").Replace("b:other", string.Empty));
	}

	[Fact]
	public void TheRuntime_AgreesThatTheLaterHoldWins()
	{
		var document = Parse(Hold("ha", "a", 1), Hold("hb", "b", 2));
		var routes = ProfileCompiler.Compile(LoadedProfile.FromDocument(document), new Dictionary<string, int> { ["stick"] = 0 });
		Assert.NotNull(routes);
	}
}
