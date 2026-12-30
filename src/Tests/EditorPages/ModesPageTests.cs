using Microsoft.AspNetCore.Components.Web;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The tree of modes and the setup of the selected one. Dragging needs places on the screen, which there are none of here.</summary>
public sealed class ModesPageTests
{
	/// <summary>Name, depth and how it is switched, from top to bottom.</summary>
	private static readonly string[] _Tree = ["Main 0 ", "Gimbals 1 hold", "Gimbals fine 2 hold", "Landing 1 cycle"];

	private static string[] Tree(EditorPage page) =>
		[..page.All("[data-mode]").Select(static row => $"{row.One(".nm").Text} {(int.Parse(row["style"]!["padding-left: ".Length..^2]) - 10) / 14} {row.One(".m").Text}")];

	private static string[] Names(EditorPage page) => [..page.All("[data-mode] .nm").Select(static name => name.Text)];
	private static string Selected(EditorPage page) => page.Text("[data-mode].on .nm");
	private static string[] Parents(EditorPage page) => [..page.All("#mode-parent option").Select(static option => option.Text)];

	/// <summary>What each step does and with what.</summary>
	private static string[] Steps(EditorPage page, string list) =>
		[..page.All($"#mode-{list} .mode-step").Select(static step => $"{(step.Find("select") is { } what ? what.Value : step.One(".nm").Text)} {step.One(".mode-text").Text}")];

	private static async Task<EditorPage> OpenAsync(string mode, ProfileDocument? profile = null)
	{
		var page = await EditorPage.OpenAsync(profile ?? EditorProfiles.Flight);
		await page.ClickAsync($"[data-mode={mode}]");
		return page;
	}

	private static void AssertNoProblems(EditorPage page) => Assert.False(page.Has("#to-fix"));

	[Fact]
	public async Task AClick_SelectsTheMode_AndTheTreeTakesTheKeys()
	{
		await using var page = await OpenAsync("landing");

		Assert.Equal(_Tree, Tree(page));
		Assert.Equal("Landing", Selected(page));
		Assert.Equal("mode-tree", page.FocusedId);
	}

	[Fact]
	public async Task TheKeys_MoveThroughTheTree_AndGoAroundAtTheEnd()
	{
		await using var page = await OpenAsync("landing");

		await page.PressAsync("Home");
		Assert.Equal("Main", Selected(page));
		await page.PressAsync("End");
		Assert.Equal("Landing", Selected(page));
		await page.PressAsync("ArrowDown");
		Assert.Equal("Main", Selected(page));
	}

	[Theory]
	[InlineData("ArrowDown", true)]
	[InlineData("ArrowUp", true)]
	[InlineData("Tab", false)]
	public async Task TheBrowser_DoesNotScrollWithTheArrows_ButTabLeavesTheTree(string key, bool isTaken)
	{
		await using var page = await OpenAsync("landing");

		await page.PressAsync(key);

		Assert.Equal(isTaken, page.HasTakenKey);
	}

	[Fact]
	public async Task Typing_FiltersTheModes_AndEnterPicksTheOneFound()
	{
		await using var page = await OpenAsync("landing");

		await page.TypeAsync("gf");
		Assert.Equal(["Gimbals fine"], Names(page));
		Assert.Equal(["G", "f"], page.All("#mode-tree mark").Select(static mark => mark.Text));
		await page.PressAsync("Enter");
		Assert.Equal("Gimbals fine", Selected(page));
		Assert.Equal(_Tree, Tree(page));
	}

	[Fact]
	public async Task Escape_ClearsTheFilter()
	{
		await using var page = await OpenAsync("landing");

		await page.TypeAsync("zz");
		Assert.Empty(Names(page));
		await page.PressAsync("Backspace", "Escape");

		Assert.Equal(_Tree, Tree(page));
	}

	[Fact]
	public async Task F2_SelectsTheName_AndRenamingIsOneStepToUndo()
	{
		await using var page = await OpenAsync("gimbals-fine");

		await page.PressAsync("F2");
		Assert.Equal("mode-name", page.FocusedId);
		Assert.True(page.IsSelected("#mode-name"));
		await page.TypeAsync("Fine aim ");
		Assert.Contains("Fine aim", Names(page));
		Assert.Equal("Fine aim setup", page.Text("#mode-title"));
		await page.PressAsync("Tab");
		Assert.Equal("Fine aim", page.One("#mode-name").Value);
		AssertNoProblems(page);

		await page.ClickAsync("#undo");
		Assert.Equal(_Tree, Tree(page));
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task CtrlZInTheName_TakesBackWhatWasTyped_ButNotTheEditBefore()
	{
		await using var page = await OpenAsync("landing");
		await page.EnterAsync("#mode-name", "Lower");
		var before = Tree(page);
		await page.ClickAsync("[data-mode=gimbals-fine]");
		await page.FocusAsync("#mode-name");
		await page.TypeAsync("xyz");
		Assert.NotEqual(before, Tree(page));

		await page.PressAsync("Ctrl+z");
		Assert.Equal(before, Tree(page));
		await page.PressAsync("Ctrl+z");
		Assert.Equal(_Tree, Tree(page));
		await page.PressAsync("Ctrl+y");
		Assert.Equal(before, Tree(page));
	}

	[Theory]
	[InlineData("gimbals-fine", new[] { "Main", "Gimbals", "Landing" })]
	[InlineData("gimbals", new[] { "Main", "Landing" })]
	public async Task TheParents_AreAllModesButThoseUnderIt(string mode, string[] parents)
	{
		await using var page = await OpenAsync(mode);

		Assert.Equal(parents, Parents(page));
	}

	[Fact]
	public async Task AnotherParent_MovesTheMode_AndUndoMovesItBack()
	{
		await using var page = await OpenAsync("gimbals-fine");

		await page.ChooseAsync("#mode-parent", "Landing");
		Assert.Equal(["Main 0 ", "Gimbals 1 hold", "Landing 1 cycle", "Gimbals fine 2 hold"], Tree(page));
		AssertNoProblems(page);
		await page.ClickAsync("#undo");
		Assert.Equal(_Tree, Tree(page));
		Assert.Equal("gimbals", page.One("#mode-parent").Value);
	}

	[Fact]
	public async Task NewModes_GetNamesOfTheirOwn_AndAreSelected()
	{
		await using var page = await OpenAsync("gimbals");

		await page.ClickAsync("#mode-add");
		Assert.Equal("New mode", Selected(page));
		AssertNoProblems(page);
		await page.ClickAsync("#mode-add");
		Assert.Equal("New mode 2", Selected(page));
		await page.ClickAsync("#undo");
		await page.ClickAsync("#undo");
		Assert.Equal(_Tree, Tree(page));
		Assert.Equal("Main", Selected(page));
	}

	[Fact]
	public async Task Deleting_MovesTheChildrenUp_AndUndoBringsItBack()
	{
		await using var page = await OpenAsync("gimbals");

		await page.ClickAsync("#mode-delete");
		Assert.Equal(["Main 0 ", "Gimbals fine 1 hold", "Landing 1 cycle"], Tree(page));
		Assert.Equal("Main", Selected(page));
		AssertNoProblems(page);
		await page.ClickAsync("#undo");
		Assert.Equal(_Tree, Tree(page));
	}

	[Fact]
	public async Task TheButton_SwitchesWhileItIsHeldOrWithEachPress()
	{
		await using var page = await OpenAsync("landing");

		await page.ChooseAsync(".mode-active select", "while");
		Assert.Equal("Landing 1 hold", Tree(page)[^1]);
		AssertNoProblems(page);
		await page.ChooseAsync(".mode-active select", "cycle");
		Assert.Equal("Landing 1 cycle", Tree(page)[^1]);
		AssertNoProblems(page);
	}

	[Fact]
	public async Task HidingRoutesWithTheSameOutput_CanBeTurnedOffAndUndone()
	{
		await using var page = await OpenAsync("landing");

		await page.ClickAsync("#mode-hide");
		Assert.False(page.One("#mode-hide").IsChecked);
		await page.ClickAsync("#undo");
		Assert.True(page.One("#mode-hide").IsChecked);
		AssertNoProblems(page);
	}

	[Fact]
	public async Task TheSteps_ChangeMoveAndCopyWithTheKeys_AndEachIsUndone()
	{
		await using var page = await OpenAsync("landing");
		var alt = new KeyboardEventArgs { Key = "ArrowDown", AltKey = true };
		Assert.Equal(["Tap Landing gear"], Steps(page, "enter"));
		Assert.Equal(["Tap Landing gear"], Steps(page, "leave"));

		await page.ChooseAsync("#mode-enter-0 select", "Press");
		Assert.Equal(["Press Landing gear"], Steps(page, "enter"));

		await page.FocusAsync("#mode-enter-0-grip");
		await page.PressAsync(alt);
		Assert.Empty(Steps(page, "enter"));
		Assert.Equal(["Press Landing gear", "Tap Landing gear"], Steps(page, "leave"));
		Assert.Equal("mode-leave-0-grip", page.FocusedId);

		await page.PressAsync(alt);
		Assert.Equal(["Tap Landing gear", "Press Landing gear"], Steps(page, "leave"));
		await page.PressAsync(new KeyboardEventArgs { Key = "d", CtrlKey = true });
		Assert.Equal(["Tap Landing gear", "Press Landing gear", "Press Landing gear"], Steps(page, "leave"));

		await page.ClickAsync("#mode-leave-2 [aria-label='Remove step']");
		Assert.Equal(["Tap Landing gear", "Press Landing gear"], Steps(page, "leave"));

		for (var step = 0; step < 5; step++)
		{
			await page.ClickAsync("#undo");
		}

		Assert.Equal(["Tap Landing gear"], Steps(page, "enter"));
		Assert.Equal(["Tap Landing gear"], Steps(page, "leave"));
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task AParentThatIsGone_IsShownAndCanBeReplaced()
	{
		await using var page = await OpenAsync("landing", EditorProfiles.WithParents(("landing", "nowhere")));

		Assert.True(page.Has("#to-fix"));
		Assert.Equal(["Missing mode", "Main", "Gimbals", "Gimbals fine"], Parents(page));
		await page.ChooseAsync("#mode-parent", "Main");
		Assert.Equal(["Main", "Gimbals", "Gimbals fine"], Parents(page));
		AssertNoProblems(page);
	}

	[Fact]
	public async Task ModesThatInheritFromEachOther_AreShown_AndDeletingOneSolvesIt()
	{
		await using var page = await OpenAsync("gimbals", EditorProfiles.WithParents(("gimbals", "gimbals-fine")));

		Assert.True(page.Has("#to-fix"));
		Assert.Equal(["Gimbals", "Gimbals fine", "Landing", "Main"], Names(page).Order());
		await page.ClickAsync("#mode-delete");
		Assert.Equal(["Main", "Gimbals fine", "Landing"], Names(page));
		AssertNoProblems(page);
	}
}
