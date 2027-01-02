using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Extensions that fit the devices and games of a profile. They are made up, and so is nuget.org.</summary>
public sealed class SuggestedExtensionPageTests
{
	// The left stick is from maker 0001, the right one from 0002 and the pedals from 0003. All of them are product 0000.
	private const string Extensions =
		"""
		"packages": [ { "package": "Their.File", "version": "1.2.0", "by": "Them", "about": "From a friend.", "tags": [ "sharpsticks-vendor-0003" ] } ],
		"online": [
			{ "package": "Acme.Left", "versions": [ "1.0.0" ], "by": "acme", "about": "All of maker one.", "tags": [ "sharpsticks-vendor-0001" ], "downloads": 50 },
			{ "package": "SharpSticks.Left", "versions": [ "2.0.0" ], "by": "sharpsticks", "about": "Lights of the left stick.", "tags": [ "sharpsticks-device-0001-0000" ], "verified": true, "downloads": 5 },
			{ "package": "Acme.Newer", "versions": [ "1.0.0" ], "by": "acme", "tags": [ "sharpsticks-vendor-0001" ], "needs": "99.0.0" },
			{ "package": "Acme.Game", "versions": [ "1.0.0" ], "by": "acme", "title": "Some Game", "tags": [ "sharpsticks-game-game" ], "downloads": 9 },
			{ "package": "Acme.Plain", "versions": [ "1.0.0" ], "by": "acme", "about": "For anything.", "downloads": 500 },
			{ "package": "One.Right", "versions": [ "1.0.0" ], "tags": [ "sharpsticks-vendor-0002" ], "downloads": 4 }, { "package": "Two.Right", "versions": [ "1.0.0" ], "tags": [ "sharpsticks-vendor-0002" ], "downloads": 3 },
			{ "package": "Three.Right", "versions": [ "1.0.0" ], "tags": [ "sharpsticks-vendor-0002" ], "downloads": 2 }, { "package": "Four.Right", "versions": [ "1.0.0-beta.1" ], "tags": [ "sharpsticks-vendor-0002" ], "downloads": 99 }
		]
		""";

	private const string Row = ".suggest";
	private const string Notice = ".toast.ask";

	private static async Task<EditorPage> OpenAsync(string parts = "", string extensions = Extensions)
	{
		var host = new EditorHost(string.Empty, extensions, [Change("Suggested", parts)]).With(Connected);
		host.Services = host.Services with { Settings = new SettingsForEditor(host.Store.Settings, Path.Combine(host.Folder, "own packages"), new(new FakePrograms(), static () => [])) };
		return await EditorPage.OpenAsync(host);
	}

	private static string[] Shown(EditorPage page) => [..page.All(Row).Select(static row => row["data-suggested"]!)];
	private static string[] Listed(EditorPage page) => [..page.All("#pick-list .pick-row").Select(static row => row.One(".nm").Text)];
	private static PackageDto? Used(EditorPage page, string id) => page.Host.Edited("suggested").Packages?.FirstOrDefault(package => package.Id == id);

	private static async Task ShowAsync(EditorPage page, string device)
	{
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync($"[data-device='{device}']");
	}

	private static async Task NoticesAsync(EditorPage page, int count)
	{
		await page.UntilAsync(() => page.All(Notice).Count(static toast => toast.Text.Contains("There is an extension for", StringComparison.Ordinal)) == count);
	}

	[Fact]
	public async Task ADevice_HasARowForEach_TheBestFirst()
	{
		await using var page = await OpenAsync();
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => Shown(page) is ["SharpSticks.Left", "Acme.Left"]);
		Assert.Equal(["SharpSticks.Left · Lights of the left stick · by SharpSticks, nuget.org", "Acme.Left · All of maker one · made by acme, nuget.org"], page.All(".suggest-text").Select(static text => text.Text));

		await ShowAsync(page, "Pedals");
		Assert.Equal(["Their.File"], Shown(page));
		Assert.Contains("made by Them, a file on this PC", page.Text(Row), StringComparison.Ordinal);

		await page.ClickAsync("#tab-devices");
		await page.ClickAsync("#devices-list [data-device='device/left']");
		Assert.Equal(["SharpSticks.Left", "Acme.Left"], Shown(page));
		// The app itself only asked for the whole list.
		Assert.All(((SimulatedBuilds)page.Host.Services.Builds!).Searched, static text => Assert.Equal(string.Empty, text));
	}

	[Fact]
	public async Task OnlyThree_AreShown_AndTheRestIsInAddExtension()
	{
		await using var page = await OpenAsync();
		await ShowAsync(page, "Right stick");
		await page.UntilAsync(() => Shown(page) is ["One.Right", "Two.Right", "Three.Right"]);

		await page.ClickAsync(".suggest-more");
		await page.UntilAsync(() => Listed(page) is ["One.Right", "Two.Right", "Three.Right", "Four.Right", ..]);
		Assert.Contains("For Right stick", page.Text("#pick-list"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task OneOfSomebodyElse_IsAddedAfterAQuestion()
	{
		await using var page = await OpenAsync();
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => page.Has("[data-suggested='Acme.Left']"));

		await page.ClickAsync("[data-suggested='Acme.Left'] [data-do=profile]");
		await page.UntilAsync(() => page.Has("#picker"));
		Assert.All(["Add Acme.Left to Suggested?", "acme on nuget.org", "Only add it if you trust them", "everything you can do"], part => Assert.Contains(part, page.Text("#picker"), StringComparison.Ordinal));
		Assert.Null(Used(page, "Acme.Left"));

		await page.PressAsync("Enter");
		await page.UntilAsync(() => Used(page, "Acme.Left")?.Version == "1.0.0" && Shown(page) is ["SharpSticks.Left"]);
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => Used(page, "Acme.Left") is null && Shown(page) is ["SharpSticks.Left", "Acme.Left"]);
	}

	[Fact]
	public async Task DontSuggest_IsForGood_AndTheSettingsTakeItBack()
	{
		await using var page = await OpenAsync();
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => Shown(page).Length == 2);
		await page.ClickAsync("[data-suggested='SharpSticks.Left'] [data-do=never]");
		await page.UntilAsync(() => Shown(page) is ["Acme.Left"]);
		Assert.Equal(["SharpSticks.Left"], page.Host.Store.Settings.Current.NotSuggested);

		await page.ReloadAsync();
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => Shown(page) is ["Acme.Left"]);
		// Who looks for it still finds it.
		await page.ClickAsync("#tab-profile");
		await page.ClickAsync("#ext-add");
		await page.UntilAsync(() => Listed(page).Contains("SharpSticks.Left"));
		await page.PressAsync("Escape");

		await SettingsAsync(page);
		await page.ClickAsync("[data-hidden='SharpSticks.Left'] button");
		await page.UntilAsync(() => !page.Has("[data-hidden]"));
		Assert.Empty(page.Host.Store.Settings.Current.NotSuggested);
	}

	[Fact]
	public async Task TurnedOff_NothingIsSuggested()
	{
		await using var page = await OpenAsync();
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => Shown(page).Length == 2);
		await SettingsAsync(page);
		Assert.True(page.One("#settings-suggests").IsChecked);
		await page.ClickAsync("#settings-suggests");
		await page.UntilAsync(() => !page.Host.Store.Settings.Current.SuggestsExtensions);
		await page.PressAsync("Escape");
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => Shown(page).Length == 0);
	}

	private static async Task SettingsAsync(EditorPage page)
	{
		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("#picker-list .row").Single(static row => row.One(".nm").Text == "Settings"));
		await page.UntilAsync(() => page.Has("#settings-suggests"));
	}

	/// <summary>One for each device that has any, and never again for the same extension.</summary>
	[Fact]
	public async Task ANotice_SaysItOnce_AndLeadsToTheDevice()
	{
		await using var page = await OpenAsync();
		await NoticesAsync(page, 3);
		var first = page.All(Notice).Single(static toast => toast.Text.Contains("SharpSticks.Left", StringComparison.Ordinal));
		Assert.Contains("There is an extension for Left stick: SharpSticks.Left", first.Text, StringComparison.Ordinal);

		await page.ClickAsync($"{Notice} [data-action='Show the extension for Left stick']");
		await page.UntilAsync(() => Shown(page) is ["SharpSticks.Left", "Acme.Left"]);
		Assert.True(page.Has("#devices-list"));

		await page.ReloadAsync();
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => Shown(page).Length == 2);
		await page.PassAsync(1000);
		Assert.False(page.Has(Notice));
	}

	[Fact]
	public async Task AProgramOfTheProfile_HasItsRow()
	{
		await using var page = await OpenAsync(""" "activation": { "programs": [ "Other.exe", "Game.exe" ] } """);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => Shown(page) is ["Acme.Game"]);
		Assert.Contains("There is an extension for Game.exe:", page.Text(".suggests"), StringComparison.Ordinal);
		Assert.Contains("Acme.Game · Some Game · made by acme, nuget.org", page.Text(Row), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AddExtension_ListsWhatFitsFirst_AndHasFilters()
	{
		await using var page = await OpenAsync(""" "activation": { "programs": [ "Game.exe" ] } """);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => Shown(page).Length == 1);
		await page.ClickAsync("#ext-add");
		await page.UntilAsync(() => Listed(page).Contains("Acme.Plain"));
		Assert.Equal(["Their.File", "Four.Right", "Acme.Left", "Acme.Game", "SharpSticks.Left"], Listed(page)[..5]);
		Assert.Contains("For this profile", page.Text("#pick-list"), StringComparison.Ordinal);
		Assert.Contains("for Game.exe · Some Game", page.Text("#pick-list"), StringComparison.Ordinal);

		await page.PressAsync("Tab");
		await page.UntilAsync(() => Listed(page) is ["Acme.Game", "New extension…", "From a file…"]);
		Assert.Equal("For games 1", page.Text("#picker-filter-1"));
		await page.PressAsync("Tab");
		await page.UntilAsync(() => !Listed(page).Contains("Acme.Game") && Listed(page).Contains("Acme.Left") && !Listed(page).Contains("Acme.Plain"));
		await page.PressAsync("Shift+Tab");
		await page.PressAsync("Shift+Tab");
		await page.FillAsync("#picker-text", "game.exe");
		await page.UntilAsync(() => Listed(page)[0] == "Acme.Game");
	}

	/// <summary>Code of the user is known to them.</summary>
	[Fact]
	public async Task OwnCode_IsAddedWithoutAQuestion()
	{
		await using var page = await OpenAsync(extensions: """
			"sources": [ { "package": "Mine.SharpSticks.Box" } ],
			"packages": [ { "package": "Mine.SharpSticks.Box", "version": "1.0.0-debug.1", "tags": [ "sharpsticks-vendor-0001" ] } ]
			""");
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => Shown(page) is ["Mine.SharpSticks.Box"]);
		Assert.Contains("your own code", page.Text(Row), StringComparison.Ordinal);
		await page.ClickAsync("[data-do=profile]");
		await page.UntilAsync(() => Used(page, "Mine.SharpSticks.Box") is { Follow: true } && Shown(page).Length == 0);
	}
}
