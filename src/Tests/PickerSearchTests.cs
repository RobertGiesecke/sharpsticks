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
}
