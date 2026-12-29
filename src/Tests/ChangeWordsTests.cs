using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>How the changes between two states of a profile are worded where the file's own words say little.</summary>
public sealed class ChangeWordsTests
{
	private static ProfileDocument With(string blocks) =>
		ProfileJson.Parse(Json(string.Join(",", ButtonRoute, AxisRoute()), $$"""{ "id": "gimbals", "base": "main", "blocks": [ {{blocks}} ] }"""));

	private static string Roll(ProfileDocument document) => new RouteText(document).Name(document.Routes!.Value[1]);

	[Fact]
	public void ANewBlock_IsALineThatTheModeGot()
	{
		var (before, after) = (With(""), With("""{ "route": "roll" }"""));

		var line = Assert.Single(ChangeWords.Blocks(before, after, "gimbals"));

		Assert.Equal(new(true, $"Blocks {Roll(after)}", null, null), line);
	}

	[Fact]
	public void ABlockThatIsGone_SaysSo()
	{
		var (before, after) = (With("""{ "route": "roll" }, { "route": "fire" }"""), With("""{ "route": "fire" }"""));

		var line = Assert.Single(ChangeWords.Blocks(before, after, "gimbals"));

		Assert.Equal(new(false, $"No longer blocks {Roll(before)}", null, null), line);
	}

	[Theory]
	[InlineData("""{ "route": "roll", "output": "keep" }""", ", output keeps value")]
	[InlineData("""{ "route": "roll", "output": "value", "value": -0.5 }""", ", output to −0.5")]
	[InlineData("""{ "route": "roll", "output": "center" }""", "")]
	public void ANewBlock_SaysTheOutputsChoice_UnlessItIsTheDefault(string block, string choice)
	{
		var (before, after) = (With(""), With(block));

		var line = Assert.Single(ChangeWords.Blocks(before, after, "gimbals"));

		Assert.Equal($"Blocks {Roll(after)}{choice}", line.Text);
	}

	[Fact]
	public void AnotherChoiceForTheOutput_IsASettingWithBothValues()
	{
		var (before, after) = (With("""{ "route": "roll" }"""), With("""{ "route": "roll", "output": "max" }"""));

		var line = Assert.Single(ChangeWords.Blocks(before, after, "gimbals"));

		Assert.Equal(new(null, $"Blocks {Roll(after)}, output", "to center", "to maximum"), line);
	}

	[Fact]
	public void AWholeInput_IsNamedAsOne()
	{
		var (before, after) = (With(""), With("""{ "axis": { "kind": "axis", "device": "stick", "axis": "x" } }"""));

		var line = Assert.Single(ChangeWords.Blocks(before, after, "gimbals"));

		Assert.StartsWith("Blocks all of ", line.Text);
		Assert.True(line.IsAdded);
	}

	[Theory]
	[InlineData("source", "Deadzone", "Deadzone")]
	[InlineData("source", "Invert", "Invert")]
	[InlineData("source", "Axis", "Input, axis")]
	[InlineData("target", "Axis", "Output, axis")]
	public void ASettingOfAnEnd_SaysWhoseItIs_OnlyWhereBothCanHaveIt(string end, string name, string expected) =>
		Assert.Equal(expected, ChangeWords.OfEnd(end, name));
}
