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

	private const string OnlyOne =
		"""
		"online": [ { "package": "Acme.Left", "versions": [ "1.0.0" ], "by": "acme", "about": "All of maker one.", "tags": [ "sharpsticks-vendor-0001" ] } ]
		""";

	// A maker that many share, so its name says nothing.
	private const string ForTheBox =
		"""
		"online": [
			{ "package": "Box.Lamps", "versions": [ "1.0.0" ], "by": "box", "tags": [ "sharpsticks-device-1209-0007", "sharpsticks-device-1209-0008" ] },
			{ "package": "Else.Lamps", "versions": [ "2.0.0" ], "by": "else", "tags": [ "sharpsticks-device-1209-0009", "sharpsticks-game-sometrucks" ] }
		]
		""";

	private const string Row = "[data-suggested]";
	private const string All = ".suggest-all";
	private const string Notice = ".toast.ask";

	private static DeviceList WithBox { get; } = Connected with
	{
		Devices = [..Connected.Devices!.Value, new() { ProductName = "Button box", ProductGuid = new("00071209-0000-0000-0000-504944564944"), InstanceGuid = new("00000007-0000-0000-0000-000000000001"), Axes = [], ButtonCount = 24, Number = 3 }],
	};

	private static async Task<EditorPage> OpenAsync(string parts = "", string extensions = Extensions, DeviceList? devices = null)
	{
		var host = new EditorHost(string.Empty, extensions, [Change("Suggested", parts)]).With(devices ?? Connected);
		host.Services = host.Services with { Settings = new SettingsForEditor(host.Store.Settings, Path.Combine(host.Folder, "own packages"), new(new FakePrograms(), static () => [])) };
		return await EditorPage.OpenAsync(host);
	}

	private static string[] Shown(EditorPage page) => [..page.All(Row).Select(static row => row["data-suggested"]!)];
	private static string[] Listed(EditorPage page) => [..page.All("#pick-list .pick-row").Select(static row => row.One(".nm").Text)];
	private static string[] Headings(EditorPage page) => [..page.All("#pick-list .pick-head").Select(static head => head.Text)];
	private static string Chosen(EditorPage page) => page.One("#picker .pick-row[aria-selected=true] .nm").Text;
	private static string Line(EditorPage page, string id) => page.All("#pick-list .pick-row").Single(row => row.One(".nm").Text == id).Text;
	private static PackageDto? Used(EditorPage page, string id) => page.Host.Edited("suggested").Packages?.FirstOrDefault(package => package.Id == id);

	private static Task ChooseAsync(EditorPage page, string text) => page.ClickAsync(page.All("#pick-list .pick-row").Single(row => row.One(".nm").Text == text));

	private static async Task ShowAsync(EditorPage page, string device)
	{
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync($"[data-device='{device}']");
	}

	[Fact]
	public async Task One_HasItsRow()
	{
		await using var page = await OpenAsync();
		await ShowAsync(page, "Pedals");
		await page.UntilAsync(() => Shown(page) is ["Their.File"]);
		Assert.Equal("Their.File · From a friend · made by Them, a file on this PC", page.Text(".suggest-text"));
		Assert.False(page.Has(All));

		await page.ClickAsync("#tab-devices");
		await page.ClickAsync("#devices-list [data-device='device/pedals']");
		Assert.Equal(["Their.File"], Shown(page));
		// The app itself only asked for the whole list.
		Assert.All(((SimulatedBuilds)page.Host.Services.Builds!).Searched, static text => Assert.Equal(string.Empty, text));
	}

	[Fact]
	public async Task Several_HaveOneLine_WhichShowsThem()
	{
		await using var page = await OpenAsync();
		await ShowAsync(page, "Right stick");
		await page.UntilAsync(() => page.Has(All) && page.Text($"{All} .suggest-text") == "4 extensions fit Right stick.");
		Assert.Empty(Shown(page));

		await page.ClickAsync($"{All} [data-do=show]");
		await page.UntilAsync(() => Listed(page) is ["One.Right", "Two.Right", "Three.Right", "Four.Right", ..]);
		Assert.Equal("For Right stick", Headings(page)[0]);
	}

	[Fact]
	public async Task OneOfSomebodyElse_IsAddedAfterAQuestion()
	{
		await using var page = await OpenAsync(extensions: OnlyOne);
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => Shown(page) is ["Acme.Left"]);

		// What was clicked is the answer that Enter gives.
		await page.ClickAsync("[data-do=global]");
		await page.UntilAsync(() => page.Has("#picker"));
		Assert.Equal("Add for all profiles", Chosen(page));
		await page.PressAsync("Escape");

		await page.ClickAsync("[data-do=profile]");
		await page.UntilAsync(() => page.Has("#picker"));
		Assert.All(["Add Acme.Left?", "made by acme, from nuget.org", "Only add it if you trust them", "everything you can do"], part => Assert.Contains(part, page.Text("#picker"), StringComparison.Ordinal));
		Assert.Equal(["Add to this profile", "Add for all profiles", "Don’t suggest", "Cancel"], Listed(page));
		Assert.Equal("Add to this profile", Chosen(page));
		Assert.Null(Used(page, "Acme.Left"));

		await page.PressAsync("Enter");
		await page.UntilAsync(() => Used(page, "Acme.Left")?.Version == "1.0.0" && Shown(page).Length == 0);
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => Used(page, "Acme.Left") is null && Shown(page) is ["Acme.Left"]);
	}

	[Fact]
	public async Task DontSuggest_IsAlsoInTheQuestion_AndCanBeUndone()
	{
		await using var page = await OpenAsync();
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => page.Has(All));
		await page.ClickAsync($"{All} [data-do=show]");
		await page.UntilAsync(() => Listed(page) is ["SharpSticks.Left", "Acme.Left", ..]);
		await ChooseAsync(page, "Acme.Left");
		await ChooseAsync(page, "Don’t suggest");

		await page.UntilAsync(() => Shown(page) is ["SharpSticks.Left"]);
		Assert.Equal("SharpSticks.Left · Lights of the left stick · made by SharpSticks, nuget.org", page.Text(".suggest-text"));
		Assert.Contains(page.All(".toast .toast-text"), static text => text.Text == "Acme.Left isn’t suggested any more. You find it in the settings under “Not suggested”.");

		// The list in the settings goes with it.
		await SettingsAsync(page);
		await page.UntilAsync(() => page.Has("[data-hidden='Acme.Left']"));
		await page.ClickAsync(".toast [data-action='Suggest Acme.Left again']");
		await page.UntilAsync(() => !page.Has("[data-hidden]"));
		Assert.Empty(page.Host.Store.Settings.Current.NotSuggested);
		await page.PressAsync("Escape");
		await page.UntilAsync(() => page.Has(All));
		Assert.DoesNotContain(page.All(".toast .toast-text"), static text => text.Text.Contains("any more", StringComparison.Ordinal));
	}

	[Fact]
	public async Task DontSuggest_IsForGood_AndTheSettingsTakeItBack()
	{
		await using var page = await OpenAsync(extensions: OnlyOne);
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => Shown(page) is ["Acme.Left"]);
		await page.ClickAsync("[data-do=never]");
		await page.UntilAsync(() => Shown(page).Length == 0 && page.Host.Store.Settings.Current.NotSuggested is ["Acme.Left"]);

		await page.ReloadAsync();
		// Who looks for it still finds it, and isn't asked again whether to suggest it.
		await page.ClickAsync("#tab-profile");
		await page.ClickAsync("#ext-add");
		await page.UntilAsync(() => Listed(page).Contains("Acme.Left"));
		await ChooseAsync(page, "Acme.Left");
		Assert.Equal(["Add to this profile", "Add for all profiles", "Cancel"], Listed(page));
		await page.PressAsync("Escape");
		Assert.False(page.Has(Row));

		await SettingsAsync(page);
		await page.ClickAsync("[data-hidden='Acme.Left'] button");
		await page.UntilAsync(() => !page.Has("[data-hidden]"));
		Assert.Empty(page.Host.Store.Settings.Current.NotSuggested);
	}

	[Fact]
	public async Task TurnedOff_NothingIsSuggested()
	{
		await using var page = await OpenAsync();
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => page.Has(All));
		await SettingsAsync(page);
		Assert.True(page.One("#settings-suggests").IsChecked);
		await page.ClickAsync("#settings-suggests");
		await page.UntilAsync(() => !page.Host.Store.Settings.Current.SuggestsExtensions);
		await page.PressAsync("Escape");
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => !page.Has(All));
	}

	private static async Task SettingsAsync(EditorPage page)
	{
		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("#picker-list .row").Single(static row => row.One(".nm").Text == "Settings"));
		await page.UntilAsync(() => page.Has("#settings-suggests"));
	}

	/// <summary>One for all devices, and never again for the same extension.</summary>
	[Fact]
	public async Task ANotice_SaysItOnce_AndLeadsToAllOfThem()
	{
		await using var page = await OpenAsync();
		// What is on this PC is known first. The same notice then says the others too.
		await page.UntilAsync(() => page.All(Notice) is [var notice] && notice.Text.Contains("There are extensions for 3 of your devices.", StringComparison.Ordinal));

		await page.ClickAsync($"{Notice} [data-action='Show the extensions for your devices']");
		await page.UntilAsync(() => Listed(page).Length > 7);
		Assert.Equal(["Acme.Left", "Four.Right", "One.Right", "SharpSticks.Left", "Their.File", "Three.Right", "Two.Right"], Listed(page)[..7].Order(StringComparer.Ordinal));
		Assert.Equal("For your devices and programs", Headings(page)[0]);
		Assert.False(page.Has(Notice));
		await page.PressAsync("Escape");

		await page.ReloadAsync();
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => page.Has(All));
		await page.PassAsync(1000);
		Assert.False(page.Has(Notice));
	}

	[Fact]
	public async Task ANoticeForOneDevice_NamesIt()
	{
		await using var page = await OpenAsync(extensions: OnlyOne);
		await page.UntilAsync(() => page.Has(Notice));
		Assert.Contains("There is an extension for Left stick: Acme.Left", page.Text(Notice), StringComparison.Ordinal);
		await page.ClickAsync($"{Notice} [data-action='Show the extension for Left stick']");
		await page.UntilAsync(() => Listed(page) is ["Acme.Left", ..]);
		Assert.Equal("For Left stick", Headings(page)[0]);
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
		Assert.Equal("For your devices and programs", Headings(page)[0]);
		// The version is always at the end.
		Assert.Contains("for Game · Some Game", Line(page, "Acme.Game"), StringComparison.Ordinal);
		Assert.EndsWith("1.0.0", Line(page, "Acme.Game"), StringComparison.Ordinal);
		Assert.Contains("for Pedals · this PC · From a friend.", Line(page, "Their.File"), StringComparison.Ordinal);
		Assert.EndsWith("1.2.0", Line(page, "Their.File"), StringComparison.Ordinal);

		await page.PressAsync("Tab");
		await page.UntilAsync(() => Listed(page) is ["Acme.Game", "New extension…", "From a file…"]);
		Assert.Equal("For games 1", page.Text("#picker-filter-1"));
		await page.PressAsync("Tab");
		await page.UntilAsync(() => !Listed(page).Contains("Acme.Game") && Listed(page).Contains("Acme.Left") && !Listed(page).Contains("Acme.Plain"));
		await page.PressAsync("Shift+Tab");
		await page.PressAsync("Shift+Tab");
		await page.FillAsync("#picker-text", "game.exe");
		await page.UntilAsync(() => Listed(page)[0] == "Acme.Game");
		await page.PassAsync(1000);
		Assert.Equal("Acme.Game | Kind | Extension | Made by | acme | From | nuget.org | Version | 1.0.0 | For | Game", page.Card);
	}

	/// <summary>The profile doesn't have the box, but it is there.</summary>
	[Fact]
	public async Task ADeviceThatTheProfileDoesntHave_CountsToo_AndIsCalledByItsName()
	{
		await using var page = await OpenAsync(extensions: ForTheBox, devices: WithBox);
		await page.UntilAsync(() => page.Has(Notice) && page.Text(Notice).Contains("There is an extension for Button box: Box.Lamps", StringComparison.Ordinal));
		await page.ClickAsync("#tab-profile");
		await page.ClickAsync("#ext-add");
		await page.UntilAsync(() => Listed(page) is ["Box.Lamps", "Else.Lamps", ..]);
		Assert.Equal("For your devices and programs", Headings(page)[0]);
		Assert.Contains("for Button box", Line(page, "Box.Lamps"), StringComparison.Ordinal);
		Assert.Contains("for sometrucks, 1 device", Line(page, "Else.Lamps"), StringComparison.Ordinal);
	}

	/// <summary>A file can have any id and name any maker. Nobody has checked that.</summary>
	[Theory]
	[InlineData(""" "online": [ { "package": "SharpSticks.Left", "versions": [ "1.0.0" ], "owners": [ "RobertGiesecke" ], "tags": [ "sharpsticks-vendor-0001" ] } ] """, "made by RobertGiesecke, nuget.org", false)]
	[InlineData(""" "online": [ { "package": "SharpSticks.Left", "versions": [ "1.0.0" ], "owners": [ "RobertGiesecke", "acme" ], "tags": [ "sharpsticks-vendor-0001" ] } ] """, "made by RobertGiesecke, acme, nuget.org", true)]
	[InlineData(""" "packages": [ { "package": "SharpSticks.Left", "version": "1.0.0", "by": "RobertGiesecke", "tags": [ "sharpsticks-vendor-0001" ] } ] """, "made by RobertGiesecke, a file on this PC", true)]
	public async Task OnlyOneOfOurAccounts_NeedsNoWarning(string extensions, string source, bool warns)
	{
		await using var page = await OpenAsync(extensions: extensions);
		await ShowAsync(page, "Left stick");
		await page.UntilAsync(() => Shown(page) is ["SharpSticks.Left"]);
		Assert.Contains(source, page.Text(Row), StringComparison.Ordinal);

		await page.ClickAsync("[data-do=profile]");
		await page.UntilAsync(() => page.Has("#picker-note"));
		Assert.Contains("everything you can do", page.Text("#picker-note"), StringComparison.Ordinal);
		Assert.Equal(warns, page.Text("#picker-note").Contains("SharpSticks hasn’t checked it", StringComparison.Ordinal));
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
