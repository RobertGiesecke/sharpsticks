using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

public sealed class PickerSearchTests
{
	private static readonly PickerPage _Steps = new()
	{
		Title = "Step",
		Items = [Item("Move the mouse to a place", "Other"), Item("Space key", "Keys"), Item("Backspace key", "Keys")],
	};

	private static PickerItem Item(string text, string group) => new() { Text = text, Group = group, Choose = static () => null };

	private static string Entered(string typed) => PickerSearch.Rows(_Steps, typed) is var rows ? rows[PickerSearch.First(rows, 0, typed)].Item.Text : string.Empty;

	[Theory]
	[InlineData("space", "Space key")]
	[InlineData("space key", "Space key")]
	[InlineData("backspace", "Backspace key")]
	[InlineData("mtap", "Move the mouse to a place")]
	[InlineData("place", "Move the mouse to a place")]
	public void Enter_TakesTheLineThatHasTheText_BeforeOneThatHasItsLettersWithGaps(string typed, string entered) => Assert.Equal(entered, Entered(typed));

	private static readonly PickerPage _Inputs = new()
	{
		Title = "Input",
		Items =
		[
			Item("Hat east", "Inputs") with { Hardware = "Button 18", Words = ["Button 18"] }, Item("Move that, 1", "Inputs"),
			Item("Hat 1, all directions", "Not used yet") with { Called = ["Hat 1"], IsAside = true }, Item("Hat 1 up", "Not used yet"), Item("Hat 1 down", "Not used yet"),
		],
	};

	/// <summary>What has the text in one piece comes before what only has its words somewhere, also if that is in a group above.</summary>
	[Theory]
	[InlineData("hat 1", "Hat 1, all directions", "Hat 1, all directions")]
	[InlineData("h1", "Hat 1, all directions", "Hat 1, all directions")]
	[InlineData("hat 1 down", "Hat 1 down", "Hat 1 down")]
	[InlineData("hat 18", "Hat east", "Hat east")]
	[InlineData("hat", "Hat east", "Hat east")]
	public void TheTextInOnePiece_ComesBeforeItsWordsSomewhere(string typed, string entered, string top)
	{
		var rows = PickerSearch.Rows(_Inputs, typed);
		Assert.Equal((entered, top), (rows[PickerSearch.First(rows, 0, typed)].Item.Text, rows[0].Item.Text));
	}

	[Fact]
	public void TheSearchForEverything_HasAnotherNameInOnePiece_BeforeATitleWithGaps()
	{
		SearchItem[] items =
		[
			new(SearchGroup.Routes, "Throttle arm, step 1"), new(SearchGroup.Routes, "Zoom") { Also = "Left stick · Hat 1 up" }, new(SearchGroup.Inputs, "Look up") { Words = ["Hat 1 up"] }, new(SearchGroup.Modes, "Hat 1"),
		];
		Assert.Equal(["Hat 1", "Look up", "Zoom", "Throttle arm, step 1"], SearchItems.Find(items, SearchGroup.All, "hat 1").Select(static hit => hit.Item.Title));
	}

	[Fact]
	public void WhoTypesAWholeName_GetsThatFirst()
	{
		SearchItem[] items =
		[
			new(SearchGroup.Actions, "Show all programs of versions") { IsHere = true }, new(SearchGroup.Actions, "Versions of packages"), new(SearchGroup.Actions, "Show versions"), new(SearchGroup.Modes, "Show old versions"),
		];
		Assert.Equal("Show versions", SearchItems.Find(items, SearchGroup.All, "versions")[0].Item.Title);
		Assert.Equal("Show versions", SearchItems.Find(items, SearchGroup.All, "Show Versions")[0].Item.Title);
	}
}
