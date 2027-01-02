using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Files of another program, which a made-up extension reads.</summary>
public sealed class ImportersPageTests : IDisposable
{
	private const string Offer =
		"""{ "type": "other.program", "category": "importer", "package": "Contoso.Import", "label": "Other program", "files": [{ "name": "Setup", "extensions": [".setup"], "folders": ["~/other"] }], "properties": [] }""";

	private const string Setup =
		"""
		"profile": {
			"formatVersion": 15, "id": "x", "name": "From elsewhere", "devices": { "stick": { "name": "Flight stick" } }, "outputs": { "vjoy": { "deviceId": 1 } }, "layers": [{ "id": "main" }],
			"routes": [{ "kind": "button", "id": "r", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 1 }, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }],
			"origin": { "notes": [{ "code": "merge", "name": "Merge", "text": "Two axes can’t do that." }] }
		}
		""";

	private const string Asks = """, "devices": [{ "alias": "stick", "key": "flight", "suggested": "00000002-0000-0000-0000-000000000001" }]""";

	private static string Here(bool isAllowed = true) => $$""" "packages": [{ "package": "Contoso.Import", "version": "1.0.0", "agreed": {{(isAllowed ? "true" : "false")}}, "offers": [{{Offer}}] }] """;

	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks page importers").FullName;

	public void Dispose() => Directory.Delete(_Home, recursive: true);

	private EditorHost Host(string extensions, string import = Setup + Asks)
	{
		var host = new EditorHost("", extensions, [Flight], more: $$""", "imports": { "other.program": { {{import}} } }""");
		host.Services = host.Services with { Imports = new(new AppSettingsInMemory()), ImportFolders = new() { Home = _Home }, Devices = new Plugs(Plugs.Left, Plugs.Right) };
		return host;
	}

	private static string[] Rows(EditorPage page) => [..page.All("#picker-list .row").Select(static row => row.One(".nm").Text)];
	private static Task ChooseRowAsync(EditorPage page, string text) => page.ClickAsync(page.All("#picker-list .row").Single(row => row.One(".nm").Text.StartsWith(text, StringComparison.Ordinal)));
	private static string Title(EditorPage page) => page.One("#profile-picker [role=dialog]")["aria-label"]!;

	private static async Task ShowImportAsync(EditorPage page)
	{
		await page.ClickAsync("#profile");
		await ChooseRowAsync(page, "Import…");
	}

	private static async Task ShowProgramsAsync(EditorPage page)
	{
		await ShowImportAsync(page);
		await page.UntilAsync(() => Rows(page).Any(static row => row == "From another program…"));
		await ChooseRowAsync(page, "From another program…");
	}

	private static async Task GiveAsync(EditorPage page)
	{
		await ShowImportAsync(page);
		await page.GiveFileAsync("mine.setup", "anything"u8.ToArray());
	}

	[Fact]
	public async Task AFile_BecomesANewProfile_AfterTheQuestionForTheDevice_WhichIsRemembered()
	{
		await using var page = await EditorPage.OpenAsync(Host(Here()));
		await GiveAsync(page);
		await page.UntilAsync(() => page.Has("#profile-picker") && Title(page) == "Which device is “Flight stick”?");
		// The best guess is the first.
		Assert.Equal(["Right", "Left", "None of these", "Cancel"], Rows(page));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Title(page) == "Where should “mine.setup” go?");
		Assert.Equal(["A new profile", "A branch of Flight", "Cancel"], Rows(page));
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Text("#profile") == "From elsewhere");
		var stored = page.Host.Store.List().Single(static profile => profile.Name == "From elsewhere");
		Assert.Equal(Plugs.Right.InstanceGuid, page.Host.Stored(stored.Id).Devices!["stick"].Identities!["windows"].InstanceGuid);
		Assert.Equal("1 not imported", page.Text("#not-imported"));
		Assert.Contains("mine.setup of Other program", page.Text("#import-summary"), StringComparison.Ordinal);

		// The same file again: nothing is asked about the device, and it can update the profile.
		await GiveAsync(page);
		await page.UntilAsync(() => page.Has("#picker-list") && Rows(page) is ["Update From elsewhere", ..]);
	}

	[Fact]
	public async Task AFile_CanGoIntoABranchOfTheOpenProfile()
	{
		await using var page = await EditorPage.OpenAsync(Host(Here(), Setup));
		await GiveAsync(page);
		await page.UntilAsync(() => page.Has("#profile-picker") && Title(page) == "Where should “mine.setup” go?");

		await ChooseRowAsync(page, "A branch of Flight");

		await page.UntilAsync(() => Rows(page).Contains("A new device"));
		await ChooseRowAsync(page, "A new device");
		// That branch is open, with what the import says. Showing it changes nothing for what runs.
		await page.UntilAsync(() => !page.Has("#profile-picker") && page.Text("#branch").Contains("From mine.setup", StringComparison.Ordinal) && page.Has("#import-summary"));
		Assert.Equal("1 not imported", page.Text("#not-imported"));
		Assert.Single(page.Host.Store.List());
		Assert.False(page.Host.Store.Branches("flight").HasOnlyMain);
		// What was there stays as it is.
		Assert.Equal(Flight.Routes!.Value.Length, page.Host.Stored("flight").Routes!.Value.Length);
	}

	[Fact]
	public async Task OneThatIsNotAllowed_RunsOnlyAfterTheUserAgreed()
	{
		await using var page = await EditorPage.OpenAsync(Host(Here(isAllowed: false), Setup));
		await GiveAsync(page);
		await page.UntilAsync(() => Rows(page).Contains("Allow it and import"));
		Assert.Contains("this runs Contoso.Import 1.0.0", Title(page), StringComparison.Ordinal);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Title(page) == "Where should “mine.setup” go?");
	}

	[Theory]
	[InlineData(""" "problem": "This is no setup." """, "This is no setup.")]
	[InlineData(""" "throws": "It is broken." """, "The extension for Other program failed: It is broken.")]
	[InlineData(""" "profile": { "formatVersion": 15 } """, "The extension for Other program has made a profile that can’t be read")]
	public async Task WhatGoesWrong_IsSaidThere(string import, string message)
	{
		await using var page = await EditorPage.OpenAsync(Host(Here(), import));
		await GiveAsync(page);
		await page.UntilAsync(() => page.Text("#profile-picker").Contains(message, StringComparison.Ordinal));
		Assert.Single(page.Host.Store.List());
	}

	[Fact]
	public async Task OneThatTakesLong_CanBeStopped()
	{
		await using var page = await EditorPage.OpenAsync(Host(Here(), Setup + """, "takes": 600000"""));
		await GiveAsync(page);
		await page.UntilAsync(() => page.Has("#picker-note") && page.Text("#picker-note") == "Reading mine.setup…");
		await ChooseRowAsync(page, "Cancel");
		await page.UntilAsync(() => !Rows(page).Contains("Cancel") || !page.Has("#profile-picker"));
		Assert.Single(page.Host.Store.List());
	}

	[Fact]
	public async Task TheFilesInTheUsualFolder_AreListed()
	{
		Directory.CreateDirectory(Path.Combine(_Home, "other"));
		var file = Path.Combine(_Home, "other", "combat.setup");
		await File.WriteAllTextAsync(file, "text of it", TestContext.Current.CancellationToken);
		await using var page = await EditorPage.OpenAsync(Host(Here(), Setup));
		await ShowProgramsAsync(page);
		Assert.Equal(["combat.setup", "Choose a file of Other program…", "Back"], Rows(page));

		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Has("#profile-picker") && Title(page) == "Where should “combat.setup” go?");
	}

	[Fact]
	public async Task OneFromNuGet_IsGotAfterTheUserAgreed()
	{
		await using var page = await EditorPage.OpenAsync(Host($$""" "online": [{ "package": "Contoso.Import", "versions": ["1.2.0"], "by": "Contoso", "importer": true, "offers": [{{Offer}}] }] """));
		await ShowProgramsAsync(page);
		await page.UntilAsync(() => Rows(page) is ["Get Contoso.Import…", "Back"]);
		await page.PressAsync("Enter");
		Assert.Contains("Get Contoso.Import 1.2.0 by Contoso from nuget.org?", Title(page), StringComparison.Ordinal);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Rows(page) is ["Choose a file of Other program…", "Back"]);
	}

	private const string OnlineOffer = """ "online": [{ "package": "Fabrikam.Import", "versions": ["2.0.0"], "by": "Fabrikam", "importer": true, "offers": [{ "type": "other.program", "category": "importer", "package": "Fabrikam.Import", "label": "Third program", "files": [{ "name": "Setup", "extensions": [".third"] }], "properties": [] }] }] """;

	/// <summary>What is in a folder of this PC says itself which files it reads, so nobody has to choose it.</summary>
	[Fact]
	public async Task AFileThatNobodyHereReads_AsksWhichExtensionCan_AndIsReadByIt()
	{
		await using var page = await EditorPage.OpenAsync(Host($"{Here(isAllowed: false)}, {OnlineOffer}", Setup));
		await GiveAsync(page);
		await page.UntilAsync(() => Title(page).Contains("this runs Contoso.Import 1.0.0", StringComparison.Ordinal));
		await ChooseRowAsync(page, "Cancel");

		await ShowImportAsync(page);
		await page.GiveFileAsync("mine.third", "<setup/>"u8.ToArray());
		await page.UntilAsync(() => page.Has("#profile-picker") && Title(page) == "Which extension can read “mine.third”?" && Rows(page) is ["Get Fabrikam.Import…", "Back"]);
		await page.PressAsync("Enter");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Title(page) == "Where should “mine.third” go?");
	}

	[Fact]
	public async Task OneThatCannotReadTheFileEither_IsSaid()
	{
		await using var page = await EditorPage.OpenAsync(Host(OnlineOffer, Setup));
		await ShowImportAsync(page);
		await page.UntilAsync(() => Rows(page).Contains("From another program…"));
		await page.TypeAsync("C:\\somewhere\\mine.fourth");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Rows(page) is ["Get Fabrikam.Import…", "Back"]);
		await page.PressAsync("Enter");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has("#picker-error"));
		Assert.Equal("Fabrikam.Import doesn’t read files like “mine.fourth”.", page.Text("#picker-error"));
		Assert.Equal("No extension on this PC can, and nuget.org has none that reads files of other programs.", page.Text("#picker-programs"));
	}

	/// <summary>No profile needs an importer, so nobody has to add it to one.</summary>
	[Fact]
	public async Task ItsExtension_LeadsToTheImport()
	{
		await using var page = await EditorPage.OpenAsync(Host(Here()));
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has("[data-extension='Contoso.Import']"));
		Assert.False(page.Has("[data-extension-add='Contoso.Import']"));
		await page.ClickAsync("[data-extension='Contoso.Import']");
		await page.UntilAsync(() => page.Has("#ext-import"));
		Assert.False(page.Has("#ext-add-here"));

		await page.ClickAsync("#ext-import");

		await page.UntilAsync(() => page.Has("#picker-list") && Rows(page).Contains("Choose a file of Other program…"));
	}

	[Fact]
	public async Task WithoutAny_ItSaysSo()
	{
		await using var page = await EditorPage.OpenAsync(Host(""));
		await ShowProgramsAsync(page);
		await page.UntilAsync(() => page.Text("#profile-picker").Contains("nuget.org has none", StringComparison.Ordinal));
		Assert.Equal(["Back"], Rows(page));
	}
}
