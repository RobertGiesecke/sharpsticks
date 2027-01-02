using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The versions at the bottom of the Profile tab: how high their list is, and hiding it.</summary>
public sealed class VersionsPanelPageTests
{
	private const string First = "20201220-100000-000";
	private const string Second = "20201221-110000-000";
	private const string Split = "#versions-split";
	private const string Pane = "#pf-lower";
	private const string Toggle = "#pf-versions-hide";
	private const string StoredHeight = "sharpsticks.versionsHeight";

	private static async Task<EditorPage> OpenAsync()
	{
		var host = new EditorHost(Change("Versions")).WithVersion(First, Change("Versions") with { Name = "Older" }).WithVersion(Second, Change("Versions"));
		var page = await EditorPage.OpenAsync(host);
		await ShowAsync(page);
		return page;
	}

	private static async Task ShowAsync(EditorPage page)
	{
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has($"#pf-version-{First}"));
	}

	private static bool IsHidden(EditorPage page) => page.One("#pf-versions").Has("hidden");

	[Fact]
	public async Task TheirEdge_CanBeDragged_AsFarAsWhatIsAboveKeepsItsRoom()
	{
		await using var page = await OpenAsync();
		await PlaceAsync(page);
		await page.PointerAsync(Split, "down", 500.0);
		await page.PointerAsync(Split, "up", 500.0);
		Assert.Null(page.Local(StoredHeight));

		await page.PointerAsync(Split, "down", 500.0);
		await page.PointerAsync(Split, "move", 450.0);
		Assert.Equal("--versions: 400px", page.One(Pane)["style"]);
		await page.PointerAsync(Split, "move", 10.0);
		await page.PointerAsync(Split, "up", 10.0);
		Assert.Equal("650", page.Local(StoredHeight));
		await page.PointerAsync(Split, "down", 500.0);
		await page.PointerAsync(Split, "move", 900.0);
		await page.PointerAsync(Split, "up", 900.0);
		Assert.Equal("120", page.Local(StoredHeight));

		await page.FocusAsync(Split);
		await page.PressAsync("ArrowUp");
		Assert.Equal("374", page.Local(StoredHeight));
		await page.ReloadAsync();
		await ShowAsync(page);
		Assert.Equal("--versions: 374px", page.One(Pane)["style"]);
		Assert.True(page.One(Pane).Has("data-sized"));

		await PlaceAsync(page);
		await page.FocusAsync(Split);
		await page.PressAsync("ArrowDown");
		Assert.Equal("326", page.Local(StoredHeight));
		await page.DoubleClickAsync(Split);
		Assert.Equal("auto", page.Local(StoredHeight));
		Assert.Null(page.One(Pane)["style"]);

		static async Task PlaceAsync(EditorPage page)
		{
			await page.PlaceAsync("#pf-upper", 50.0, 450.0);
			await page.PlaceAsync(Pane, 500.0, 350.0);
		}
	}

	[Fact]
	public async Task Hidden_OnlyTheirHeadingStays_AlsoAfterAReload()
	{
		await using var page = await OpenAsync();
		Assert.False(page.Has("#pf-versions-count"));
		Assert.Equal("Hide", page.All($"{Pane} > .h button").Last().Text);

		await page.ClickAsync(Toggle);

		Assert.True(IsHidden(page));
		Assert.Equal("2", page.Text("#pf-versions-count"));
		Assert.Equal(["Save version…", "Show"], page.All($"{Pane} > .h button").Select(static button => button.Text));
		Assert.False(page.Has(Split));
		await page.ReloadAsync();
		await ShowAsync(page);
		Assert.True(IsHidden(page));

		await page.DoAsync("Show versions");
		Assert.False(IsHidden(page));
		Assert.True(page.Has(Split));
		await page.DoAsync("Hide versions");
		Assert.True(IsHidden(page));
	}

	[Fact]
	public async Task SavingAVersion_LeavesThemHidden()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync(Toggle);

		await page.ClickAsync("#pf-keep");
		await page.FillAsync("#pf-version-name", "Good one");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Text("#pf-versions").Contains("Good one", StringComparison.Ordinal));
		Assert.True(IsHidden(page));
		Assert.Equal("pf-versions-hide", page.FocusedId);
	}

	[Fact]
	public async Task WhatLeadsToAVersion_ShowsThem_AndGoingBackDoesNot()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync($"#pf-version-{First}");
		await page.ClickAsync(Toggle);
		await page.ClickAsync("#tab-routes");
		await page.PressAsync("Alt+ArrowLeft");
		await page.UntilAsync(() => page.Has(Pane));
		Assert.True(IsHidden(page));

		// It is selected already, so nothing but the list changes.
		await page.FollowAsync($"profile=versions&tab=profile&version={First}");
		await page.UntilAsync(() => !IsHidden(page));
		Assert.Equal("pf-versions", page.FocusedId);
		Assert.True(page.One($"#pf-version-{First}").HasClass("on"));
	}
}
