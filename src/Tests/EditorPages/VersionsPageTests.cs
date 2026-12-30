using System.Collections.Immutable;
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

	[Fact]
	public async Task DevicesThatFollowTheLibrarySince_SayOnlyThat_AndOneCanBeTakenBack()
	{
		var before = _Before with { Devices = _Before.Devices!.SetItem("left", _Before.Devices!["left"] with { Name = "Old stick" }) };
		var now = _Before with { DeviceFile = DeviceLibrary.FileName, Devices = _Before.Devices!.ToImmutableSortedDictionary(static device => device.Key, static _ => new DeviceDto()) };
		await using var page = await EditorPage.OpenAsync(new EditorHost(now).WithLibrary(LibraryPages.Library).WithVersion(First, before).With(Connected));
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has($"#pf-version-{First}"));
		await SelectAsync(page, First);

		Assert.Equal(["Devices"], page.All(".ver-kind").Select(static kind => kind.Text));
		Assert.Equal(3, Changes(page).Length);
		Assert.All(Changes(page), static change => Assert.Contains("Settings: only in this profile from the library", change, StringComparison.Ordinal));
		Assert.Contains("Name: Old stick Left stick", Change(page, "Name: "), StringComparison.Ordinal);

		await TakeBackAsync(page, "Old stick");
		await page.UntilAsync(() => page.Host.Stored(Id).Devices!["left"] is { From: DeviceOrigin.Profile, Name: "Old stick", Buttons.Count: 4 });
		await page.UntilAsync(() => Changes(page).Length == 2);
		Assert.Equal(DeviceLibrary.FileName, page.Host.Stored(Id).DeviceFile);
		Assert.Equal("Left stick", page.Host.Library["left"].Name);

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Changes(page).Length == 3);
	}

	[Theory]
	[InlineData(true, true)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(false, false)]
	public async Task RoutesThatReadOtherwise_AreSaid_WhenADeviceIsTakenBack(bool toLibrary, bool restsElsewhere)
	{
		static ImmutableSortedDictionary<string, DeviceDto> Devices(DeviceDto right) => _Before.Devices!.ToImmutableSortedDictionary(static device => device.Key, static _ => new DeviceDto()).SetItem("right", right);
		var following = _Before with { DeviceFile = DeviceLibrary.FileName, Devices = Devices(new()) };
		var alone = following with { Devices = Devices(LibraryPages.Library["right"] with { From = DeviceOrigin.Profile }) };
		var (then, now) = toLibrary ? (following, alone) : (alone, following);
		await using var page = await EditorPage.OpenAsync(new EditorHost(now).WithLibrary(restsElsewhere ? LibraryPages.LibraryWithRest : LibraryPages.Library).WithVersion(First, then).With(Connected));
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has($"#pf-version-{First}"));
		await SelectAsync(page, First);

		await TakeBackAsync(page, toLibrary ? "Settings: from the library only in this profile" : "Settings: only in this profile from the library");
		await page.UntilAsync(() => page.Has("#ver-same"));
		Assert.Equal(restsElsewhere, page.Has(".toast[data-about=change]"));
		if (!restsElsewhere)
		{
			return;
		}

		Assert.Equal(LibraryPages.BehaveDifferently, page.Text(".toast[data-about=change] .toast-text"));
		await page.ClickAsync(".toast[data-about=change] .b");
		await page.UntilAsync(() => Changes(page).Length == 1);
		await page.UntilAsync(() => page.Host.Stored(Id).Devices!["right"].From == (toLibrary ? DeviceOrigin.Profile : null));
	}

	private static string[] Changes(EditorPage page) => [..page.All(".ver-change").Select(static change => change.Text)];
	private static string Change(EditorPage page, string part) => Assert.Single(Changes(page), change => change.Contains(part, StringComparison.Ordinal));
	private static bool Has(EditorPage page, string part) => Changes(page).Any(change => change.Contains(part, StringComparison.Ordinal));
	private static string Compared(EditorPage page) => page.One("#ver-compare").Value;
	private static bool CanTakeBack(EditorPage page, string part) => page.All(".ver-change").Single(change => change.Text.Contains(part, StringComparison.Ordinal)).Find("[id^=ver-take-]") is not null;

	private static Task TakeBackAsync(EditorPage page, string part) =>
		page.ClickAsync(page.All(".ver-change").Single(change => change.Text.Contains(part, StringComparison.Ordinal)).One("[id^=ver-take-]"));

	[Fact]
	public async Task Now_ShowsWhatHasChangedSinceTheLastVersion()
	{
		await using var page = await OpenAsync();
		await page.UntilAsync(() => page.Has("#ver-same"));
		Assert.Equal("Nothing has changed since then.", page.Text("#ver-same"));
		Assert.Equal("Shift+click selects several versions to merge into one.", page.Text("#version-merge-hint"));
		Assert.False(page.Has("aside #p-scale"));

		await page.FillAsync("#pf-name", "Fourth");
		await page.UntilAsync(() => Changes(page).Length == 1 && page.Has("#pf-version-now.on"));
		Assert.Contains("Third Fourth", Change(page, "Fourth"), StringComparison.Ordinal);
		Assert.Equal("previous", Compared(page));
		Assert.Equal(["previous", Last, Second, First], page.All("#ver-compare option").Select(static option => option["value"]));
		await page.UntilAsync(() => page.Text("#pf-version-now .pf-counts") == "1 changed");
	}

	[Fact]
	public async Task Now_CanBeComparedWithAnyVersion_AndTakenBackToIt()
	{
		await using var page = await OpenAsync();
		await page.ChooseAsync("#ver-compare", page.All("#ver-compare option")[^1].Text);
		await page.UntilAsync(() => Changes(page).Length == 5);

		Assert.Equal("Use the values of that version.", page.All(".ver-change").Single(static change => change.Text.Contains("0.71", StringComparison.Ordinal)).One("button")["title"]);
		await TakeBackAsync(page, "0.71");
		await page.UntilAsync(() => page.Host.Stored(Id).Routes!.Value.OfType<AxisRouteDto>().Single(static route => route.Id == "zoom").Scale == 2);
		await page.UntilAsync(() => Changes(page).Length == 4);
		Assert.True(page.Has("#pf-version-now.on"));
	}

	[Fact]
	public async Task AVersion_ShowsWhatItChanged_UntilAnotherOneIsChosen()
	{
		await using var page = await OpenAsync(Second);
		await page.UntilAsync(() => Changes(page).Length == 4 || Changes(page).Length == 5);
		Assert.Equal("previous", Compared(page));
		Assert.Equal("Previous version", page.Text("#ver-with"));
		Assert.StartsWith("+", Change(page, "Extra"), StringComparison.Ordinal);

		await page.ChooseAsync("#ver-compare", "Now");
		await page.UntilAsync(() => Changes(page).Length == 1);
		Change(page, "Third");

		// Nothing comes before the first one.
		await SelectAsync(page, First);
		await page.PressAsync("c");
		Assert.Equal("now", Compared(page));
	}

	[Fact]
	public async Task ANewName_ReplacesNone()
	{
		var right = _Before.Devices!["right"];
		var named = _Before with { Devices = _Before.Devices!.SetItem("right", right with { Buttons = right.Buttons!.SetItem("12", new() { Name = "Dock" }) }) };
		await using var page = await EditorPage.OpenAsync(new EditorHost(named).WithVersion(First, _Before).With(Connected));
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has($"#pf-version-{First}"));
		await SelectAsync(page, First);

		// "default" said nothing.
		Assert.Contains("Button 12: not named Dock", Change(page, "Button 12"), StringComparison.Ordinal);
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
		Assert.Equal("now", Compared(page));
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

	private static string Name(EditorPage page, string version) => page.One($"#pf-version-{version} .pf-what").Text;

	[Fact]
	public async Task AVersionWithoutAName_SaysWhatItChangedMost()
	{
		await using var page = await OpenAsync();

		// The app says it with the list, before anything is counted.
		Assert.Equal(["Applied, name", "Applied, 1 route in Main and more", "Applied"], new[] { Last, Second, First }.Select(version => Name(page, version).Trim()));
		await page.ClickAsync($"#pf-version-{First}");
		Assert.StartsWith("Applied, 1 route in Main and more, 21 Dec", page.All("#ver-compare option").Single(static option => option["value"] == Second).Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task SeveralVersions_ShowWhatTheMergedOneWillHaveChanged()
	{
		await using var page = await OpenAsync(Last);
		await page.FocusAsync("#pf-versions");

		await page.PressAsync("Shift+ArrowDown");
		await page.UntilAsync(() => page.Has("#version-range") && Changes(page).Length == 5);
		var range = Changes(page);
		await page.UntilAsync(() => page.Text("#range-text").StartsWith("2 versions, Applied, 1 route in Main and more, 21 Dec", StringComparison.Ordinal));

		await page.ClickAsync("#range-merge");
		await page.UntilAsync(() => page.Has("#undo-merge") && page.One($"#pf-version-{Last} .pf-counts").Text == "5 changed · same as now");
		Assert.Equal("Applied, 1 route in Main and more· 2 in one", Name(page, Last));
		Assert.Equal("· 2 in one", page.Text($"#pf-version-{Last} .pf-parts"));
		await page.UntilAsync(() => Changes(page).Length == 5);
		Assert.Equal(range, Changes(page).Select(static change => change.Replace("Take back", string.Empty, StringComparison.Ordinal).Trim()));

		await page.ClickAsync("#undo-merge");
		await page.UntilAsync(() => Name(page, Last).Trim() == "Applied, name" && page.One($"#pf-version-{Last} .pf-counts").Text == "1 changed · same as now");
	}

	[Fact]
	public async Task SeveralVersions_WithTheFirstOfAll_ShowWhatChangedAfterIt()
	{
		await using var page = await OpenAsync(Second);
		await page.FocusAsync("#pf-versions");

		await page.PressAsync("Shift+ArrowDown");

		await page.UntilAsync(() => page.Has("#version-range") && Changes(page).Length == 5);
		Assert.StartsWith("2 versions, Applied, 20 Dec", page.Text("#range-text"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task C_ComparesWithTheVersionBefore_AndTheChoiceStaysForTheNextOne()
	{
		await using var page = await OpenAsync(Last);
		await page.FocusAsync("#pf-versions");

		await page.PressAsync("c");
		Assert.Equal("now", Compared(page));
		Assert.False(page.Has("#ver-with"));
		await page.PressAsync("c");
		Assert.Equal("previous", Compared(page));
		Assert.Equal("Previous version", page.Text("#ver-with"));
		await page.UntilAsync(() => page.All("#ver-compare option")[0].Text.StartsWith("Previous version, Applied, 1 route in Main and more, 21 Dec", StringComparison.Ordinal));
		await page.UntilAsync(() => Changes(page).Length == 1);
		Change(page, "Third");
		Assert.Equal("Use the values from before this version.", page.One(".ver-change button")["title"]);

		await page.PressAsync("ArrowDown");
		await page.UntilAsync(() => Has(page, "Extra"));
		Assert.Equal("previous", Compared(page));
		Assert.StartsWith("+", Change(page, "Extra"), StringComparison.Ordinal);

		await page.PressAsync("ArrowDown");
		await page.UntilAsync(() => Compared(page) == "now" && Changes(page).Length == 5);
		Assert.DoesNotContain("Previous", page.Text("#ver-compare"), StringComparison.Ordinal);

		await page.PressAsync("ArrowUp");
		Assert.Equal("previous", Compared(page));
		await page.PressAsync("c");
		Assert.Equal("now", Compared(page));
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
		await page.ChooseAsync("#ver-compare", "Now");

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
