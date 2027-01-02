using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Hiding the modes at the left and making them wider, and the button that is there instead of them.</summary>
public sealed class ModesColumnPageTests
{
	private const string Button = "#modes-open";
	private const string List = "#modes-list";

	private static async Task<EditorPage> OpenHiddenAsync()
	{
		var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("#modes-hide");
		return page;
	}

	private static bool IsHidden(EditorPage page) => page.One("#modes-pane").Has("hidden");
	private static string Mode(EditorPage page) => page.Text("[data-mode].on .nm");
	private static string[] Listed(EditorPage page) => [..page.All($"{List} .row .nm").Select(static name => name.Text)];
	private static string Marked(EditorPage page) => page.One($"{List} .row.on .nm").Text;

	private static async Task SearchAsync(EditorPage page, string text)
	{
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync(text);
	}

	[Fact]
	public async Task Hidden_AButtonOnEveryTabNamesTheMode_AndItIsRemembered()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		Assert.False(page.Has(Button));
		Assert.True(page.Has("#routes-mode"));

		await page.ClickAsync("#modes-hide");

		Assert.Equal((true, "modes-open", "Main"), (IsHidden(page), page.FocusedId, page.Text(Button)));
		Assert.False(page.Has("#routes-mode"));
		Assert.False(page.Has("#modes-split"));
		foreach (var tab in (string[])["inputs", "states", "outputs", "modifiers", "devices", "profile", "routes"])
		{
			await page.ClickAsync($"#tab-{tab}");
			Assert.Equal("modes-open", page.All("main > .h button").First().Id);
		}

		await page.ReloadAsync();
		Assert.True(IsHidden(page));
		await SearchAsync(page, "show modes");
		await page.PressAsync("Enter");
		Assert.Equal((false, "mode-tree"), (IsHidden(page), page.FocusedId));
		await page.ReloadAsync();
		Assert.False(IsHidden(page));

		await SearchAsync(page, "hide modes");
		await page.PressAsync("Enter");
		Assert.Equal((true, "modes-open"), (IsHidden(page), page.FocusedId));
	}

	[Fact]
	public async Task TheList_ChangesTheMode_WithoutShowingTheColumn()
	{
		await using var page = await OpenHiddenAsync();

		await page.ClickAsync(Button);
		Assert.Equal(["Main", "Gimbals", "Gimbals fine", "Landing", "Add child", "Setup of Main", "Show modes"], Listed(page));
		Assert.Equal(("modes-list", "Main"), (page.FocusedId, Marked(page)));
		await page.PressAsync("ArrowUp");
		Assert.Equal("Show modes", Marked(page));
		await page.PressAsync("ArrowDown", "ArrowDown");
		Assert.Equal("Gimbals", Marked(page));
		await page.PressAsync("Enter");
		Assert.Equal(("Gimbals", "Gimbals", "routes-list", true), (page.Text(Button), Mode(page), page.FocusedId, IsHidden(page)));
		Assert.False(page.Has(List));

		await page.ClickAsync(Button);
		await page.TypeAsync("lan");
		Assert.Equal(["Landing", "Add child", "Setup of Gimbals", "Show modes"], Listed(page));
		await page.TypeAsync("x");
		Assert.Equal("No mode contains “lanx”.", page.Text("#modes-none"));
		await page.PressAsync("Enter");
		Assert.Equal("Gimbals", page.Text(Button));
		await page.PressAsync("Backspace", "Enter");
		Assert.Equal("Landing", page.Text(Button));

		await page.ClickAsync(Button);
		await page.PressAsync("Escape");
		Assert.Equal((false, "modes-open"), (page.Has(List), page.FocusedId));
	}

	[Fact]
	public async Task BelowTheModes_AreAddChild_TheSetup_AndShowModes()
	{
		await using var page = await OpenHiddenAsync();

		await page.ClickAsync(Button);
		await page.ClickAsync($"{List} [data-do=modes-add]");
		Assert.NotEqual("Main", page.Text(Button));
		Assert.Equal((5, true), (page.All("[data-mode]").Count, IsHidden(page)));

		await page.ClickAsync(Button);
		await page.ClickAsync($"{List} [data-do=modes-setup]");
		Assert.Equal((false, "mode-name"), (IsHidden(page), page.FocusedId));

		await page.ClickAsync("#modes-hide");
		await page.ClickAsync(Button);
		await page.PressAsync("End", "Enter");
		Assert.Equal((false, "mode-tree"), (IsHidden(page), page.FocusedId));
	}

	/// <summary>Somebody who is led to a field has to see it. Who only goes to a mode keeps the room.</summary>
	[Fact]
	public async Task WhatLeadsToTheSetup_ShowsTheColumnAgain_AndWhatLeadsToAModeDoesNot()
	{
		await using var page = await OpenHiddenAsync();
		await page.FollowAsync("profile=flight&mode=landing");
		await page.UntilAsync(() => page.Text(Button) == "Landing");
		Assert.True(IsHidden(page));

		await page.MenuAsync(Button);
		await page.ChooseInMenuAsync("Rename");
		Assert.Equal((false, "mode-name"), (IsHidden(page), page.FocusedId));
		await page.EnterAsync("#mode-name", "Lower");

		await page.ClickAsync("#modes-hide");
		await SearchAsync(page, "rename mode");
		await page.PressAsync("Enter");
		Assert.Equal((false, "mode-name"), (IsHidden(page), page.FocusedId));

		await page.ClickAsync("#modes-hide");
		await page.ClickAsync("#undo");
		await page.ClickAsync(page.All(".toast[data-about=undone] button").Single(static button => button.Text == "Show"));
		Assert.Equal((false, "mode-name", "Landing"), (IsHidden(page), page.FocusedId, page.One("#mode-name").Value));

		// Nothing is left of it to look at.
		await page.ClickAsync("#modes-hide");
		await SearchAsync(page, "delete mode");
		await page.PressAsync("Enter");
		Assert.Equal((true, "Main"), (IsHidden(page), page.Text(Button)));
	}

	[Fact]
	public async Task ItsEdge_CanBeDragged_AsFarAsTheListsAndTheDetailsKeepTheirRoom()
	{
		const string Split = "#modes-split", Pane = "#modes-pane", Row = "#page-body", Stored = "sharpsticks.modesWidth";
		await using var page = await EditorPage.OpenAsync(Flight);
		await PlaceAsync(1440.0);
		await page.PointerAsync(Split, "down", 0.0, x: 288.0);
		await page.PointerAsync(Split, "move", 0.0, x: 340.0);
		Assert.Equal("--modes: 340px", page.One(Row)["style"]);
		await page.PointerAsync(Split, "move", 0.0, x: 900.0);
		await page.PointerAsync(Split, "up", 0.0, x: 900.0);
		Assert.Equal("400", page.Local(Stored));
		await page.ReloadAsync();
		Assert.Equal("--modes: 400px", page.One(Row)["style"]);

		await PlaceAsync(1100.0);
		await page.FocusAsync(Split);
		await page.PressAsync("ArrowRight");
		Assert.Equal("304", page.Local(Stored));
		await page.PressAsync("ArrowLeft");
		Assert.Equal("264", page.Local(Stored));
		Assert.True(page.One(Pane).Has("data-narrow"));
		await page.PointerAsync(Split, "down", 0.0, x: 288.0);
		await page.PointerAsync(Split, "move", 0.0, x: 10.0);
		await page.PointerAsync(Split, "up", 0.0, x: 10.0);
		Assert.Equal("160", page.Local(Stored));
		await page.DoubleClickAsync(Split);
		Assert.Equal("auto", page.Local(Stored));
		Assert.Null(page.One(Row)["style"]);
		Assert.False(page.One(Pane).Has("data-narrow"));

		async Task PlaceAsync(double width)
		{
			await page.PlaceAsync(Row, 0.0, 900.0, width);
			await page.PlaceAsync(Pane, 0.0, 900.0, 288.0);
		}
	}
}
