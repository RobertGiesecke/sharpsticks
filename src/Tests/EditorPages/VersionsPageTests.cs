using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The version selected in the Profile tab: what has changed since or with it, and the way back.</summary>
public sealed class VersionsPageTests
{
	private const string First = "20201220-100000-000";
	private const string Second = "20201221-110000-000";
	private const string Last = "20201222-120000-000";
	private const string Id = "versions";

	private static readonly ProfileDocument _Before = EditorProfiles.Change("Versions");

	// One change of each kind.
	private static readonly ProfileDocument _Changed = _Before with
	{
		Routes = [.._Before.Routes!.Value.Where(static route => route.Id != "fine-x").Select(static route => route is AxisRouteDto { Id: "zoom" } zoom ? zoom with { Scale = 0.71 } : route)],
		Layers = _Before.Layers!.Value.Add(new() { Id = "extra", Name = "Extra" }),
		Curves = _Before.Curves!.SetItem("soft", new CurveDto { Name = "Soft", Exponent = 2.5 }),
	};

	private static async Task<EditorPage> OpenAsync(string? selected = null)
	{
		var now = _Changed with { Name = "Third" };
		var host = new EditorHost(now).WithVersion(First, _Before with { Name = "First" }).WithVersion(Second, _Changed).WithVersion(Last, now);
		var page = await EditorPage.OpenAsync(host.With(Connected));
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has($"#pf-version-{First}"));
		if (selected is not null)
		{
			await SelectAsync(page, selected);
		}

		return page;
	}

	private static async Task SelectAsync(EditorPage page, string version)
	{
		await page.ClickAsync($"#pf-version-{version}");
		await page.UntilAsync(() => page.Has(".ver-change") || page.Has("#ver-same"));
	}

	private static string[] Changes(EditorPage page) => [..page.All(".ver-change").Select(static change => change.Text)];
	private static string Change(EditorPage page, string part) => Assert.Single(Changes(page), change => change.Contains(part, StringComparison.Ordinal));
	private static bool Has(EditorPage page, string part) => Changes(page).Any(change => change.Contains(part, StringComparison.Ordinal));
	private static string Compared(EditorPage page) => page.One("#ver-compare").Value;
	private static bool CanTakeBack(EditorPage page, string part) => page.All(".ver-change").Single(change => change.Text.Contains(part, StringComparison.Ordinal)).Find("[id^=ver-take-]") is not null;

	private static Task TakeBackAsync(EditorPage page, string part) =>
		page.ClickAsync(page.All(".ver-change").Single(change => change.Text.Contains(part, StringComparison.Ordinal)).One("[id^=ver-take-]"));

	[Fact]
	public async Task WithoutASelection_ThePaneSaysWhatToDo()
	{
		await using var page = await OpenAsync();

		Assert.EndsWith("Shift+click selects several to merge into one.", page.Text("#version-none"), StringComparison.Ordinal);
		Assert.Contains("kept with each Apply", page.One("#version-none")["title"], StringComparison.Ordinal);
		Assert.False(page.Has("aside #p-scale"));
	}

	[Fact]
	public async Task ARow_SaysHowItsVersionCameAbout()
	{
		await using var page = await OpenAsync();
		// Otherwise the newest version is that state already, and only gets the name.
		await page.FillAsync("#pf-name", "Fourth");
		await page.FocusAsync("#pf-versions");
		await page.ClickAsync("#pf-keep");
		await page.FillAsync("#pf-version-name", "Good one");
		await page.ClickAsync("#pf-version-save");
		await page.UntilAsync(() => page.All(".pf-version").Any(static row => row.Text.Contains("Good one", StringComparison.Ordinal)));

		Assert.StartsWith("Applied on 20 Dec 2020", page.One($"#pf-version-{First}")["title"], StringComparison.Ordinal);
		var saved = page.All(".pf-version").Single(static row => row.Text.Contains("Good one", StringComparison.Ordinal));
		Assert.StartsWith("Saved on ", saved["title"], StringComparison.Ordinal);
		await page.ClickAsync(saved);
		await page.UntilAsync(() => page.Has("#ver-time"));
		Assert.Contains(page.All(".ver-line"), static line => line.Text.StartsWith("Saved", StringComparison.Ordinal));
	}

	[Fact]
	public async Task AVersion_IsComparedWithNow_ByKind()
	{
		await using var page = await OpenAsync(First);

		Assert.Equal("Applied, not named", page.One("aside #ver-name")["placeholder"]);
		Assert.Empty(Compared(page));
		Assert.Equal(["Profile", "Modes", "Routes", "Curves"], page.All(".ver-kind").Select(static kind => kind.Text));
		Assert.Equal("++~~−", string.Concat(Changes(page).Select(static change => change[0]).Order()));
		Assert.Contains("First", Change(page, "Third"), StringComparison.Ordinal);
		Assert.Contains("Brake lever → Zoom, Main", Change(page, "0.71"), StringComparison.Ordinal);
		Assert.Contains("0.71", page.All(".ver-new").Select(static value => value.Text));
		Assert.Equal(2, page.All(".ver-what s").Count);
	}

	[Fact]
	public async Task TheRows_SayHowMuchAVersionChangedAndHowFarItIsFromNow()
	{
		await using var page = await OpenAsync();
		string[] Counts() => [..page.All(".pf-version").Select(static row => row.Parts.Split(" | ")[^1])];

		await page.UntilAsync(() => Counts().Length == 4 && Counts()[^1] == "5 to now");

		Assert.Equal(["Now", "1 changed · same as now", "5 changed · 1 to now", "5 to now"], [Counts()[0], ..Counts()[1..]]);
	}

	[Fact]
	public async Task C_ComparesWithTheVersionBefore_AndTheChoiceStaysForTheNextOne()
	{
		await using var page = await OpenAsync(Last);
		await page.FocusAsync("#pf-versions");

		await page.PressAsync("c");
		Assert.Equal("previous", Compared(page));
		Assert.StartsWith("Previous version, Applied, 21 Dec", page.All("#ver-compare option")[1].Text, StringComparison.Ordinal);
		await page.UntilAsync(() => Changes(page).Length == 1);
		Change(page, "Third");
		Assert.Equal("Use the values from before this version.", page.One(".ver-change button")["title"]);

		await page.PressAsync("ArrowDown");
		await page.UntilAsync(() => Has(page, "Extra"));
		Assert.Equal("previous", Compared(page));
		Assert.StartsWith("+", Change(page, "Extra"), StringComparison.Ordinal);

		await page.PressAsync("ArrowDown");
		await page.UntilAsync(() => Compared(page).Length == 0 && Changes(page).Length == 5);
		Assert.DoesNotContain("Previous", page.Text("#ver-compare"), StringComparison.Ordinal);

		await page.PressAsync("ArrowUp");
		Assert.Equal("previous", Compared(page));
		await page.PressAsync("c");
		Assert.Empty(Compared(page));
	}

	[Fact]
	public async Task AnyOtherVersion_CanBeCompared_WithNothingToTakeBack()
	{
		await using var page = await OpenAsync(First);
		await page.ChooseAsync("#ver-compare", page.All("#ver-compare option").Single(static option => option["value"] == Second).Text);

		await page.UntilAsync(() => !page.Has(".ver-change button"));
		Assert.True(Has(page, "0.71"));
	}

	[Fact]
	public async Task AChangedRoute_HasACardAndALink_AndBackShowsTheVersionAgain()
	{
		await using var page = await OpenAsync(First);
		PageElement Zoom() => page.All(".ver-change").Single(static change => change.Text.Contains("0.71", StringComparison.Ordinal));

		Assert.NotEmpty(await page.CardAsync(Zoom().One(".carded")));
		await page.ClickAsync(Zoom().One("a.go"));
		Assert.Equal("0.71", page.One("#p-scale").Value);

		await page.ClickAsync("#back");
		await page.UntilAsync(() => page.Has("#version-details"));
		Assert.Contains("version=", page.Address, StringComparison.Ordinal);
	}

	[Fact]
	public async Task OneChange_CanBeTakenBack_AndTheRestStays()
	{
		await using var page = await OpenAsync(First);

		await TakeBackAsync(page, "0.71");
		await page.UntilAsync(() => page.Host.Stored(Id).Routes!.Value.OfType<AxisRouteDto>().Single(static route => route.Id == "zoom").Scale == 2);
		Assert.Equal("Third", page.Host.Stored(Id).Name);

		var count = Changes(page).Length;
		await page.ClickAsync(page.All(".ver-change").Single(static change => change.Text[0] == '−').One("[id^=ver-take-]"));
		await page.UntilAsync(() => page.Host.Stored(Id).Routes!.Value.Any(static route => route.Id == "fine-x"));
		Assert.Equal(count - 1, Changes(page).Length);
	}

	[Fact]
	public async Task WhatWasChangedAgainSince_CanNotBeTakenBack()
	{
		await using var page = await OpenAsync(First);
		await TakeBackAsync(page, "0.71");

		await SelectAsync(page, Second);
		await page.ChooseAsync("#ver-compare", page.All("#ver-compare option")[1].Text);
		await page.UntilAsync(() => Has(page, "0.71"));
		Assert.False(CanTakeBack(page, "0.71"));
		Assert.True(CanTakeBack(page, "Extra"));

		await TakeBackAsync(page, "Soft");
		await page.UntilAsync(() => !page.Host.Stored(Id).Curves!.ContainsKey("soft"));
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => page.Host.Stored(Id).Curves!.ContainsKey("soft"));
	}

	[Fact]
	public async Task F2_NamesTheVersion()
	{
		await using var page = await OpenAsync(First);
		await page.FocusAsync("#pf-versions");

		await page.PressAsync("F2");
		await page.TypeAsync("The first");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Text($"#pf-version-{First}").Contains("The first", StringComparison.Ordinal));
		Assert.Equal("pf-versions", page.FocusedId);
	}

	[Fact]
	public async Task GoingBackToAVersion_LeavesNoDifference_AndCanBeUndone()
	{
		await using var page = await OpenAsync(First);

		await page.ClickAsync("#pf-back");
		await page.UntilAsync(() => page.Host.Stored(Id).Name == "First" && page.Has("#ver-same"));
		Assert.True(page.One("#pf-back").IsDisabled);

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => page.Host.Stored(Id).Name == "Third");
	}

	[Fact]
	public async Task TheSearch_CanCompareWithTheVersionBefore()
	{
		await using var page = await OpenAsync(Second);

		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("compare version previous");
		await page.PressAsync("Enter");

		Assert.Equal("previous", Compared(page));
	}

	[Fact]
	public async Task AReload_ComesBackToTheVersion()
	{
		await using var page = await OpenAsync(Second);
		await page.UntilAsync(() => page.Host.Store.LastPlaces()[0].Place.Contains(Second, StringComparison.Ordinal));

		await page.ReloadAsync();

		await page.UntilAsync(() => page.Has($"#pf-version-{Second}.on"));
		Assert.True(page.Has("#version-details"));
	}
}
