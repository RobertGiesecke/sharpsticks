using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Several versions of the list, selected with Shift, become one. One that is deleted can come back.</summary>
public sealed class VersionRangesPageTests
{
	private const string Id = "ranges";

	/// <summary>Four versions named One to Four, the last one as the profile is now.</summary>
	private static async Task<EditorPage> OpenAsync()
	{
		string[] names = ["One", "Two", "Three", "Four"];
		var host = new EditorHost(At(4));
		for (var number = 1; number <= names.Length; number++)
		{
			host.WithVersion($"2020122{number}-100000-000", At(number));
			host.Store.NameVersion(Id, host.Store.Versions(Id).Single(version => version.Version == $"2020122{number}-100000-000"), names[number - 1]);
		}

		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => names.All(name => Row(page, name) is not null));
		return page;

		static ProfileDocument At(int number) => Change("Ranges") with { Routes = [..Flight.Routes!.Value.Select(route => route is AxisRouteDto { Id: "roll" } roll ? roll with { Scale = number / 10.0 } : route)] };
	}

	private static PageElement? Row(EditorPage page, string name) => page.All(".pf-version").FirstOrDefault(row => row.Text.StartsWith(name, StringComparison.Ordinal));
	private static Task SelectAsync(EditorPage page, string name) => page.ClickAsync(Row(page, name)!);
	private static Task ToAsync(EditorPage page, string name) => page.ShiftClickAsync(Row(page, name)!);
	private static string? Range(EditorPage page) => page.Has("#version-range") ? page.Text("#range-text") : null;
	private static int Selected(EditorPage page) => page.All(".pf-version.on").Count;

	[Fact]
	public async Task ShiftAndAClick_SelectARange_ButNeverFromNow()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#pf-version-now");
		await ToAsync(page, "Three");
		Assert.Equal((null, 1), (Range(page), Selected(page)));

		await ToAsync(page, "One");
		await page.UntilAsync(() => Range(page) == "3 versions, One to Three");
		Assert.Equal(3, Selected(page));
	}

	[Fact]
	public async Task ShiftAndTheArrows_ChangeTheRange_AndAnArrowAloneEndsIt()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "Two");
		await page.FocusAsync("#pf-versions");

		await page.PressAsync("Shift+ArrowUp");
		await page.UntilAsync(() => Range(page) == "2 versions, Two to Three");
		await page.PressAsync("Shift+ArrowDown");
		Assert.Equal((null, 1), (Range(page), Selected(page)));
		await page.PressAsync("Shift+ArrowDown");
		await page.UntilAsync(() => Range(page) == "2 versions, One to Two");
		await page.PressAsync("ArrowUp");
		Assert.Equal((null, 1), (Range(page), Selected(page)));
	}

	[Fact]
	public async Task TheMergedOne_HasTheLatestName_AndUndoBringsAllBack()
	{
		await using var page = await OpenAsync();
		var count = page.All(".pf-version").Count;
		await SelectAsync(page, "Three");
		await ToAsync(page, "One");

		await page.ClickAsync("#range-merge");
		await page.UntilAsync(() => page.All(".pf-version").Count == count - 2 && page.Has("#undo-merge"));
		Assert.Contains("3 in one", Row(page, "Three")!.Text, StringComparison.Ordinal);
		Assert.Null(Row(page, "Two"));
		Assert.Contains("3 versions merged", page.Text("#merged-text"), StringComparison.Ordinal);
		Assert.Equal("pf-versions", page.FocusedId);

		await page.ClickAsync("#undo-merge");
		await page.UntilAsync(() => page.All(".pf-version").Count == count && !page.Has("#undo-merge"));
		Assert.NotNull(Row(page, "Two"));
	}

	[Fact]
	public async Task WhereABranchStartsFromAnOlderOne_TheyCanNotBecomeOne()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "Two");
		await page.UntilAsync(() => page.Has("#ver-branch"));
		await page.ClickAsync("#ver-branch");
		await page.FillAsync("#branch-input", "Side");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Text("#branch") == "Side");
		await page.ClickAsync("#branch");
		await page.ClickAsync(page.All("#branch-dialog .row").First(static row => row.Text.StartsWith("Default", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Text("#branch") == "Default");
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has(".pf-branch"));

		await SelectAsync(page, "Three");
		await ToAsync(page, "Two");
		await page.UntilAsync(() => page.Has("#range-merge"));
		Assert.True(page.One("#range-merge").IsDisabled);
		Assert.Contains("Side starts from one of the older ones", page.One("#range-merge")["title"] ?? page.One("#range-merge")["data-why"], StringComparison.Ordinal);

		// The line of a branch is no neighbor.
		await page.ShiftClickAsync(page.One(".pf-branch"));
		Assert.Null(Range(page));
		Assert.True(page.Has("#branch-details"));
	}

	[Fact]
	public async Task ADeletedVersion_IsGoneAtOnce_AndTheNoticeBringsItBack()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "One");
		await page.UntilAsync(() => page.Has("#ver-delete"));
		await page.ClickAsync("#ver-delete");
		await page.UntilAsync(() => Row(page, "One") is null && page.Has(".toast"));
		Assert.Contains("“One” was deleted.", page.Text(".toast"), StringComparison.Ordinal);

		await page.ClickAsync(page.All(".toast button").Single(static button => button.Text == "Undo"));
		await page.UntilAsync(() => Row(page, "One")?.HasClass("on") == true && !page.Has(".toast"));

		await page.ClickAsync("#ver-delete");
		await page.UntilAsync(() => Row(page, "One") is null && page.Has(".toast"));
		await page.UntilAsync(() => !page.Has(".toast"));
		await page.ReloadAsync();
		await page.UntilAsync(() => Row(page, "Two") is not null);
		Assert.Null(Row(page, "One"));
	}
}