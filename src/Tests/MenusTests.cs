using System.Text.RegularExpressions;
using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

/// <summary>What the menus of a right-click have, and that each entry stands for a control of the page.</summary>
public sealed partial class MenusTests
{
	private static MenuControl On(string name, string text = "", string? part = null, string? why = null, string? keys = null, int index = 0) =>
		new(name, text) { Part = part, Why = why, Keys = keys, Index = index };

	private static string[] Lines(string kind, params MenuControl[] controls) =>
		[..Menus.For(kind, controls).Select(static entry => (entry.StartsGroup ? "/ " : "") + entry.Title + (entry.Control.Keys is { } keys ? $" [{keys}]" : "") + (entry.Why is { } why ? $" ({why})" : ""))];

	[Fact]
	public void Main_KeepsItsName_AndCanNotBeDeleted() =>
		Assert.Equal(["Add child mode", "Rename [F2] (Main keeps its name.)"],
			Lines("mode", On("mode-add", "Add child"), On("mode-rename", why: "Main keeps its name", keys: "F2")));

	[Fact]
	public void AMode_HasItsButtonsToo()
	{
		MenuControl[] always = [On("mode-add", "Add child"), On("mode-rename", keys: "F2"), On("mode-delete", "Delete mode")];

		Assert.Equal(["Add child mode", "Rename [F2]", "Choose when it is active…", "/ Delete mode"], Lines("mode", [..always, On("mode-choose-button", "Choose…")]));
		Assert.Equal(["Add child mode", "Rename [F2]", "Change its button…", "Go to its button", "/ Delete mode"],
			Lines("mode", [..always, On("mode-change-button", "Pinky", "Pinky"), On("mode-go-button", "", "Pinky")]));
		Assert.Equal(["Add child mode", "Rename [F2]", "Change its button Pinky…", "Change its button Hat east…", "Go to its button Pinky", "Go to its button Hat east", "/ Delete mode"],
			Lines("mode",
			[
				..always, On("mode-change-button", "Pinky", "Pinky"), On("mode-change-button", "Hat east", "Hat east", index: 1),
				On("mode-go-button", "", "Pinky"), On("mode-go-button", "", "Hat east", index: 1),
			]));
	}

	private static readonly MenuControl[] _Ends = [On("route-go-input", part: "Twist"), On("route-go-output", part: "Yaw")];

	private static MenuControl[] Change(string? why = null) => [On("route-change-input", "Right stick, Z", "Twist", why), On("route-change-output", "VJoy1, Z", "Yaw", why)];

	[Fact]
	public void ARoute_OfItsMode() =>
		Assert.Equal(["Go to input", "Go to output", "/ Change input…", "Change output…", "/ Delete [Delete]"],
			Lines("route", [.._Ends, ..Change(), On("route-remove", "Delete", keys: "Delete")]));

	[Fact]
	public void AMacro_CanBeRenamed() =>
		Assert.Equal(["Go to input", "/ Rename [F2]", "Change input…", "/ Delete [Delete]"],
			Lines("route", [_Ends[0], On("route-rename", "Name this route", keys: "F2"), Change()[0], On("route-remove", "Delete", keys: "Delete")]));

	[Fact]
	public void AnInheritedRoute_CanNotChangeItsEnds() =>
		Assert.Equal(["Go to input", "Go to output", "Go to it in Main", "/ Override [Enter]", "Block here"],
			Lines("route", [.._Ends, ..Change("can’t be used now"), On("route-go-origin", "Main", "Main"), On("route-override", "Override", keys: "Enter"), On("route-block", "Block here")]));

	[Fact]
	public void AnOverride_AndABlockedRoute()
	{
		Assert.Equal(["Go to input", "Go to output", "/ Change input…", "Change output…", "/ Block here", "Back to inherited [Delete]"],
			Lines("route", [.._Ends, ..Change(), On("route-remove", "Back to inherited", keys: "Delete"), On("route-block", "Block here")]));
		Assert.Equal(["Go to input", "/ Unblock"], Lines("route", [_Ends[0], On("route-unblock", "Unblock")]));
	}

	[Fact]
	public void ARoute_WithTwoInputs_NamesThem() =>
		Assert.Equal(["Go to input Left toe", "Go to input Right toe", "Go to output", "/ Change input Left toe…", "Change input Right toe…"],
			Lines("route", On("route-go-input", part: "Left toe"), On("route-go-input", part: "Right toe", index: 1), On("route-go-output", part: "Brake"),
				On("route-change-input", part: "Left toe"), On("route-change-input", part: "Right toe", index: 1)));

	[Fact]
	public void InputsOutputsAndStates()
	{
		Assert.Equal(["Add route in Gimbals [Enter]", "Rename [F2]", "/ Add zones"],
			Lines("control", On("control-add", "Add route in Gimbals", keys: "Enter"), On(Menus.RenameControl, "Rename input…", keys: "F2"), On("control-state", "Add zones")));
		Assert.Equal(["Add route in Main", "Rename [F2] (It has a fixed name.)"],
			Lines("control", On("control-add", "Add route in Main"), On(Menus.RenameControl, "Rename output…", why: "it has a fixed name", keys: "F2")));
		Assert.Equal(["Add route in Main", "Rename [F2]", "/ Remove state (It is still used.)"],
			Lines("control", On("control-add", "Add route in Main"), On(Menus.RenameControl, "Rename input…", keys: "F2"), On("state-remove", "Remove state", why: "it is still used")));
	}

	[Fact]
	public void AnInput_CanBecomeAPart_AndAPartLeadsToItsGroup()
	{
		Assert.Equal(["Add route in Main", "Rename", "/ Part of a hat, trigger or wheel…", "Button as state"],
			Lines("control", On("control-add", "Add route in Main"), On(Menus.RenameControl), On("control-state", "Button as state"), On("control-group", "Part of a hat, trigger or wheel…")));
		Assert.Equal(["Add route in Main", "Rename", "/ Part of a stick…", "Add zones"],
			Lines("control", On("control-add", "Add route in Main"), On(Menus.RenameControl), On("control-state", "Add zones"), On("control-group", "Part of a stick…")));
		Assert.Equal(["/ Go to Hat 2", "Show as Button 12", "Button as state"],
			Lines("control", On("control-add", "Add route in Main"), On("control-state", "Button as state"), On("control-show-as", "Hat 2 right") with { IsOn = true }, On("control-show-as", "Button 12", index: 1), On("control-go-group", "Hat 2"))[1..]);
	}

	[Fact]
	public void Devices()
	{
		Assert.Equal(["Show inputs [Enter]", "Rename [F2]", "Assign to another device…", "/ Remove from profile (Something in this profile still uses it.)"],
			Lines("device", On("device-rename", keys: "F2"), On("device-assign", "Assign to another device…"), On("device-show-inputs", "Show inputs", keys: "Enter"),
				On("device-remove", "Remove from profile", why: "something in this profile still uses it")));
		Assert.Equal(["Show inputs", "/ Add hat switch", "Add scroll wheel"],
			Lines("device", On("device-show-inputs"), On("device-add-group", "Hat switch", "hat switch"), On("device-add-group", "Scroll wheel", "scroll wheel", index: 1)));
		Assert.Equal(["Show inputs", "Show outputs"], Lines("device", On("device-show-inputs"), On("device-show-outputs")));
		Assert.Equal(["Add to profile… [Enter]", "Use as existing device…"], Lines("device", On("device-add", "Add to profile…", keys: "Enter"), On("device-use", "Use as existing device…")));
	}

	[Fact]
	public void VersionsAndBranches()
	{
		Assert.Equal(["Save version…", "New branch…"], Lines("now", On("now-save", "Save version…"), On("now-branch", "New branch…")));
		MenuControl[] compare = [On("version-with-now", "Now"), On("version-with-previous", "Previous version, 12:30", keys: "C")];
		MenuControl[] start = [On("version-branch", "Branch from here…"), On("version-profile", "New profile from it…")];
		Assert.Equal(
			["Compare with the previous version [C]", "Compare with now", "/ Go back to this version (It is the same as now.)", "Branch from here…", "New profile from it…", "Rename [F2]", "/ Delete"],
			Lines("version", [..compare, ..start, On("version-back", why: "it is the same as now"), On("version-rename", keys: "F2"), On("version-delete", "Delete")]));
		Assert.Equal(["Compare with now", "/ Switch to Night", "Branch from here…", "New profile from it…", "Rename [F2]", "/ Delete branch…"],
			Lines("version", [compare[0], ..start, On("branch-open", "Switch to it", "Night"), On("version-rename", keys: "F2"), On("branch-delete", "Delete branch…")]));
		Assert.Equal(["Merge into one"], Lines("versions", On("versions-merge", "Merge into one")));
	}

	[Fact]
	public void ZonesAndPictures()
	{
		MenuControl[] always = [On("zone-go", part: "Trigger"), On("zone-add-route", "Add route in Main")];

		Assert.Equal(["Go to Trigger", "Add route in Main", "/ Edit this zone"], Lines("zone", [..always, On("zone-edit")]));
		Assert.Equal(["Go to Trigger", "Add route in Main", "/ Change control… [Enter]", "Rename", "Make it an ellipse", "Delete zone [Delete]"],
			Lines("zone", [..always, On("zone-assign", "Change control…", keys: "Enter"), On("zone-rename"), On("zone-shape", "Ellipse", "an ellipse"), On("zone-delete", keys: "Delete")]));
		Assert.Equal(["Add zone for up", "Add zone for press", "One zone for all", "/ Delete zone [Delete]"],
			Lines("zone", [On("zone-add-linked", part: "up"), On("zone-add-linked", part: "press"), On("zone-join", "One zone for all"), On("zone-delete", keys: "Delete")]));
		Assert.Equal(["Edit this zone"], Lines("zone", On("zone-edit")));
		var picture = Menus.For("picture", [On("picture-add-zone"), On("picture-edit") with { IsOn = true }]);
		Assert.Equal([("Add zone here…", MenuMark.None), ("Edit zones", MenuMark.Check)], picture.Select(static entry => (entry.Title, entry.Mark)));
		Assert.True(picture[1].Control.IsOn);
	}

	[Fact]
	public void Labels()
	{
		MenuControl[] all =
		[
			On("labels-arrange", "Arrange labels", why: "no label was moved"),
			On("labels-shown", "All labels") with { IsOn = true }, On("labels-shown", "Labels when pointed at") with { Index = 1 },
		];

		Assert.Equal(["Let it place itself", "Arrange labels (No label was moved.)", "/ All labels", "Labels when pointed at"], Lines("label", [On("label-free"), ..all]));
		Assert.Equal(["Add zone here…", "/ Arrange labels (No label was moved.)", "All labels", "Labels when pointed at"], Lines("picture", [On("picture-add-zone"), ..all]));
		Assert.Equal([(MenuMark.None, false), (MenuMark.Radio, true), (MenuMark.Radio, false)], Menus.For("label", all).Select(static entry => (entry.Mark, entry.Control.IsOn)));
	}

	[Fact]
	public void NothingOnThePage_IsNoMenu()
	{
		Assert.Empty(Menus.For("route", []));
		Assert.Empty(Menus.For("something else", [On("route-block", "Block here")]));
	}

	[Fact]
	public void TheKeys_PassWhatCanNotBeUsed_AndGoAround()
	{
		var entries = Menus.For("mode", [On("mode-add"), On("mode-rename", why: "no"), On("mode-choose-button"), On("mode-delete")]);

		Assert.Equal(0, Menus.Step(entries, -1, 1));
		Assert.Equal(3, Menus.Step(entries, -1, -1));
		Assert.Equal(2, Menus.Step(entries, 0, 1));
		Assert.Equal(0, Menus.Step(entries, 3, 1));
		Assert.Equal(0, Menus.Step(entries, 2, -1));
		Assert.Equal(-1, Menus.Step(Menus.For("mode", [On("mode-rename", why: "no")]), -1, 1));
		Assert.Equal(3, Menus.Find(entries, -1, "d"));
		Assert.Equal(3, Menus.Find(entries, 3, "D"));
		Assert.Equal(2, Menus.Find(entries, 0, "c"));
		// The dimmed one and a letter that nothing starts with.
		Assert.Equal(0, Menus.Find(entries, 0, "r"));
	}

	/// <summary>
	/// No menu has something that the page doesn't, and no control is named for a menu that doesn't know it. So whoever
	/// takes a control away or renames it finds out here.
	/// </summary>
	[Fact]
	public void EveryEntry_StandsForAControlOfThePage()
	{
		var names = Menus.Kinds.SelectMany(Menus.NamesOf).Where(static name => name is not (Menus.RenameControl or Menus.GoToUse)).Order().Distinct();
		var kinds = Menus.Kinds.Order();
		var page = string.Concat(Directory.GetFiles(Path.Combine(RepositoryFolder.Path, "src", "ProfileEditor"), "*.razor").Select(File.ReadAllText));

		Assert.Equal(names, Named().Matches(page).Select(static match => match.Groups[1].Value).Order().Distinct());
		Assert.Equal(kinds, Rows().Matches(page).SelectMany(static match => new[] { match.Groups[1].Value, match.Groups[2].Value }).Where(static kind => kind.Length > 0).Order().Distinct());
	}

	[GeneratedRegex(@"\b(?:data-menu|Menu)=""([a-z-]+)""")]
	private static partial Regex Named();

	[GeneratedRegex(@"\bdata-menu-of=""(?:@\([^?]*\? "")?([a-z-]+)""(?: : ""([a-z-]+)"")?")]
	private static partial Regex Rows();
}
