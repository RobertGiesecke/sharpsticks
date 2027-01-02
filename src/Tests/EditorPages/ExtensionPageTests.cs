using System.Collections.Immutable;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The details of an extension: which version of it is used, and which profiles can use it.</summary>
public sealed class ExtensionPageTests
{
	private const string Extensions =
		"""
		"sources": [ { "package": "Mine.Extensions" }, { "package": "Often.Built" } ],
		"packages": [
			{ "package": "Mine.Extensions", "version": "1.0.0-debug.3", "at": "2020-12-01T10:00:00Z" }, { "package": "Mine.Extensions", "version": "1.0.0-debug.4", "at": "2020-12-02T10:00:00Z" },
			{ "package": "Often.Built", "version": "1.0.0-debug.1" }, { "package": "Often.Built", "version": "1.0.0-debug.2" }, { "package": "Often.Built", "version": "1.0.0-debug.3" },
			{ "package": "Often.Built", "version": "1.0.0-debug.4" }, { "package": "Often.Built", "version": "1.0.0-debug.5" }, { "package": "Often.Built", "version": "1.0.0-debug.6" },
			{ "package": "Often.Built", "version": "1.0.0-debug.7" }, { "package": "Often.Built", "version": "1.0.0-debug.8" },
			{ "package": "Script.One", "version": "1.0.1", "at": "2020-12-01T10:00:00Z", "script": "one.cs" }, { "package": "Script.One", "version": "1.0.2", "at": "2020-12-02T10:00:00Z", "script": "one.cs" },
			{ "package": "Other.Tools", "version": "3.0.0" }
		],
		"global": [ { "package": "Script.One", "version": "1.0.2" } ],
		"online": [ { "package": "Acme.Curves", "versions": [ "2.0.0", "1.5.0", "1.0.0" ], "by": "acme" }, { "package": "Contoso.Levers", "versions": [ "3.1.0" ], "by": "contoso" } ]
		""";

	private static readonly ProfileDocument _Profile = Change("Extensions",
		"""
		"packages": [
			{ "id": "Mine.Extensions", "version": "1.0.0-debug.3", "follow": true }, { "id": "Often.Built", "version": "1.0.0-debug.8", "follow": true },
			{ "id": "Acme.Curves", "version": "1.0.0" }
		]
		""");

	private const string Version = "#ext-version";
	private const string For = "#ext-for";

	private static async Task<EditorPage> OpenAsync(string extension, bool isRunning = false)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(string.Empty, Extensions, [_Profile, Change("Second")]) { IsRunning = isRunning });
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has($"[data-extension='{extension}']"));
		await page.ClickAsync($"[data-extension='{extension}']");
		await page.UntilAsync(() => page.Has("#extension-details"));
		return page;
	}

	private static string[] Choices(EditorPage page, string list) => [..page.One(list).All("option").Select(static option => option.Text)];
	private static string Chosen(EditorPage page, string list) => page.One(list).All("option").Single(option => option["value"] == page.One(list).Value).Text;
	private static PackageDto? Stored(EditorPage page, string id) => page.Host.Stored(_Profile.Id).Packages!.Value.FirstOrDefault(package => package.Id == id);

	/// <summary>The lines of the search for a text.</summary>
	private static async Task<string[]> SearchAsync(EditorPage page, string text)
	{
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync(text);
		return [..page.All("#search-list .row").Select(static row => row.Text)];
	}

	private static async Task<string[]> GroupsAsync(string extensions, ProfileDocument profile)
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(string.Empty, extensions, [profile]));
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has("#pf-extensions [data-extension]") || page.Has("#ext-none") && page.Text("#ext-none") != "Looking for extensions…");
		return [..page.All("#pf-extensions .ext-kind, #ext-none").Select(static line => line.Text)];
	}

	[Fact]
	public async Task OnlyGroupsWithExtensions_AreListed()
	{
		Assert.Equal(["In this profile", "For all profiles", "On this PC, not used here"], await GroupsAsync(Extensions, _Profile));
		Assert.Equal(["For all profiles", "On this PC, not used here"], await GroupsAsync(Extensions, Change("Second")));
		Assert.Equal(["None. An extension adds modifiers, macro actions and inputs of your own or from somebody else."], await GroupsAsync(string.Empty, Change("Second")));
	}

	[Fact]
	public async Task ANewExtension_GetsTheNameThatWasTyped()
	{
		await using var page = await OpenAsync("Mine.Extensions");
		string[] Rows() => [..page.All("#pick-list .pick-row").Select(static row => row.Text)];

		await page.ClickAsync(page.All("button").Single(static button => button.Text == "Add extension…"));
		Assert.Contains(Rows(), static row => row.StartsWith("New extension…", StringComparison.Ordinal));
		await page.TypeAsync("My.New");
		await page.UntilAsync(() => Rows().Any(static row => row.StartsWith("New extension “My.New”…", StringComparison.Ordinal)));

		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.Text.StartsWith("New extension", StringComparison.Ordinal)));
		Assert.Equal("My.New", page.One("#picker-text").Value);
	}

	/// <summary>In the settings. The buttons are dim for all profiles, so the reason stands above them.</summary>
	[Fact]
	public async Task WhyNoProgramCanBeMade_IsSaidOnce_IfItIsTheSameForAll()
	{
		var host = new EditorHost(string.Empty, Extensions, [_Profile, Change("Second")]);
		host.Services = host.Services with { VersionPrograms = ((SimulatedBuilds)host.Services.Builds!).ProgramsOf(host.Store) };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.ClickAsync("#pf-versions-kept");
		await page.UntilAsync(() => page.Has(".settings-make"));
		Assert.All(page.All(".settings-make"), static button => Assert.True(button.IsDisabled));
		Assert.Equal("No program can be made yet, because nothing was applied so far.", page.Text("#settings-programs-why"));

		// One of them can get a program now.
		host.Store.Write(_Profile.Id, ProfileJson.Write(_Profile));
		await page.ReloadAsync();
		await page.ClickAsync("#tab-profile");
		await page.ClickAsync("#pf-versions-kept");
		await page.UntilAsync(() => page.Has(".settings-make"));
		Assert.Equal([false, true], page.All(".settings-make").Select(static button => button.IsDisabled).Order());
		Assert.False(page.Has("#settings-programs-why"));
	}

	[Fact]
	public async Task ThatEachAppliedVersionHasItsProgram_IsSaidOnce()
	{
		var other = Change("Second");
		var host = new EditorHost(string.Empty, Extensions, [_Profile, other]);
		var made = new[] { _Profile, other }.Select(profile =>
		{
			host.Store.Write(profile.Id, ProfileJson.Write(profile));
			var list = host.Store.Branches(profile.Id);
			return $$"""{ "profile": "{{profile.Id}}", "program": "of-{{profile.Id}}", "versions": ["{{list.Find(list.Open)!.Applied}}"] }""";
		});
		var file = Path.Combine(host.Folder, "programs.txt");
		await File.WriteAllTextAsync(file, $$"""{ "state": "ok", "errors": [], "packagesToAgree": [], "kinds": [], "versionPrograms": [{{string.Join(", ", made)}}] }""", TestContext.Current.CancellationToken);
		using var builds = new SimulatedBuilds(file, new CustomCode(Path.Combine(host.Folder, "custom"), "1.0.0", static () => [], static (_, _) => { }));
		host.Services = host.Services with { VersionPrograms = builds.ProgramsOf(host.Store) };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.ClickAsync("#pf-versions-kept");
		await page.UntilAsync(() => page.Has(".settings-make"));

		Assert.Equal([true, true], page.All(".settings-make").Select(static button => button.IsDisabled));
		Assert.Equal("The applied version of each profile has its program already.", page.Text("#settings-programs-why"));
	}

	[Fact]
	public async Task TheVersion_IsAList_ThatSaysWhatIsUsed()
	{
		await using var page = await OpenAsync("Mine.Extensions");
		var choices = Choices(page, Version);
		Assert.Equal("Newest, now 1.0.0-debug.4", Chosen(page, Version));
		Assert.Equal(["Newest, now 1.0.0-debug.4", "1.0.0-debug.4", "1.0.0-debug.3"], choices.Select(static choice => choice.StartsWith("Newest", StringComparison.Ordinal) ? choice : choice[..choice.IndexOf(',')]));
		Assert.Contains("In use1.0.0-debug.3", page.Text(".ext-facts"), StringComparison.Ordinal);

		await page.ChooseAsync(Version, choices[2]);
		await page.UntilAsync(() => Chosen(page, Version) == choices[2]);
		Assert.Equal((false, "1.0.0-debug.3"), Stored(page, "Mine.Extensions") is { } pinned ? (pinned.Follow, pinned.Version) : default);
		await page.UntilAsync(() => page.FocusedId == "ext-version");
		Assert.Equal("Newest, now 1.0.0-debug.4", Choices(page, Version)[0]);

		await page.ChooseAsync(Version, "Newest, now 1.0.0-debug.4");
		await page.UntilAsync(() => page.One(Version).Value == "newest");
		Assert.True(Stored(page, "Mine.Extensions")!.Follow);
	}

	[Fact]
	public async Task For_SaysWhichProfilesCanUseIt()
	{
		await using var page = await OpenAsync("Mine.Extensions");
		Assert.Equal(["This profile", "All profiles"], Choices(page, For));
		Assert.Equal("This profile", Chosen(page, For));

		await page.ChooseAsync(For, "All profiles");
		await page.UntilAsync(() => Chosen(page, For) == "All profiles");
		Assert.Null(Stored(page, "Mine.Extensions"));
		await page.UntilAsync(() => page.FocusedId == "ext-for");

		await page.ChooseAsync(For, "This profile");
		await page.UntilAsync(() => Chosen(page, For) == "This profile");
		Assert.NotNull(Stored(page, "Mine.Extensions"));
	}

	[Fact]
	public async Task TheQuestion_ComesAfterTheChoice_AndEscapePutsTheListBack()
	{
		await using var page = await OpenAsync("Script.One");
		Assert.Equal("All profiles", Chosen(page, For));
		Assert.Equal(["1.0.2, newest", "1.0.1"], Choices(page, Version).Select(static choice => choice[..choice.IndexOf(", 1", StringComparison.Ordinal)].Replace(", 2 Dec 2020", string.Empty).Replace(", 1 Dec 2020", string.Empty)));
		var before = page.One(Version).Path;

		await page.ChooseAsync(Version, Choices(page, Version)[1]);
		Assert.Equal("Where to use 1.0.1?", page.One("[role=dialog]")["aria-label"]);
		// A list that was never drawn again would still show the choice in a browser.
		Assert.NotEqual(before, page.One(Version).Path);
		await page.PressAsync("Escape");
		Assert.Equal(("1.0.2", "ext-version"), (page.One(Version).Value, page.FocusedId));
		Assert.Null(Stored(page, "Script.One"));

		await page.ChooseAsync(Version, Choices(page, Version)[1]);
		Assert.Equal("Cancel", page.All("#pick-list .pick-row")[^1].Text);
		await page.PressAsync("ArrowUp", "Enter");
		Assert.Equal(("1.0.2", "ext-version"), (page.One(Version).Value, page.FocusedId));
		Assert.Null(Stored(page, "Script.One"));

		await page.ChooseAsync(Version, Choices(page, Version)[1]);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.One(Version).Value == "1.0.1");
		Assert.Equal(("This profile", "1.0.1"), (Chosen(page, For), Stored(page, "Script.One")?.Version));
	}

	[Fact]
	public async Task OneFromNuGetOrg_GetsItsVersions_OnceTheUserHasLooked()
	{
		await using var page = await OpenAsync("Acme.Curves");
		Assert.Equal(["1.0.0"], Choices(page, Version));

		await page.ClickAsync("#ext-look");
		await page.UntilAsync(() => page.Has("#ext-update"));
		Assert.Equal(["2.0.0, newest", "1.5.0", "1.0.0"], Choices(page, Version));
		Assert.Equal("1.0.0", Chosen(page, Version));

		await page.ChooseAsync(Version, "1.5.0");
		await page.UntilAsync(() => Chosen(page, Version) == "1.5.0");
		Assert.Equal("1.5.0", Stored(page, "Acme.Curves")!.Version);
	}

	[Fact]
	public async Task ANewerVersion_IsSaidByItsButton_AndInTheList_ButNothingElseIsLeftOut()
	{
		await using var page = await OpenAsync("Mine.Extensions");
		Assert.True(page.Has("#ext-reload"));
		Assert.Equal("1.0.0-debug.4 is built", page.Text("[data-extension='Mine.Extensions'] .ext-state"));
		Assert.DoesNotContain("is built", page.Text(".ext-facts"), StringComparison.Ordinal);

		await page.ClickAsync("[data-extension='Acme.Curves']");
		await page.UntilAsync(() => page.Has("#ext-look"));
		await page.ClickAsync("#ext-look");
		await page.UntilAsync(() => page.Has("#ext-update"));
		Assert.Equal("Update to 2.0.0", page.Text("#ext-update"));
		Assert.Contains("Statenot allowed yet", page.Text(".ext-facts"), StringComparison.Ordinal);
	}

	/// <summary>The file of an open profile gets another package from outside, as with an older version or from another PC.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task APackageFromOutside_IsAskedFor_AndCanBeAllowedInItsDetails(bool isEdited)
	{
		await using var page = await OpenAsync("Mine.Extensions", isRunning: isEdited);
		// The other one is asked for already.
		await page.UntilAsync(() => page.Has("#custom-state"));
		await page.ClickAsync("#custom-state");
		Assert.DoesNotContain("Contoso.Levers", page.Text("#packages"), StringComparison.Ordinal);
		if (isEdited)
		{
			await page.ClickAsync("[data-mode=landing]");
			await page.EnterAsync("#mode-name", "Down");
			await page.UntilAsync(() => page.Text("#apply") == "Apply 1");
		}

		var profile = page.Host.Stored(_Profile.Id);
		page.Host.ChangeFile(profile with
		{
			Packages = [..profile.Packages.OrEmpty(), new() { Id = "Contoso.Levers", Version = "3.1.0" }],
			Computed = Enumerable.Range(1, 3).ToImmutableSortedDictionary(static number => $"new{number}", static _ => new ComputedSourceDto { Type = "contoso.lever", Package = "Contoso.Levers", Settings = [] }, ProfileIds.Comparer),
		});
		if (isEdited)
		{
			await page.UntilAsync(() => page.Has("#draft-question"));
			await page.ClickAsync("#draft-discard");
		}

		await page.UntilAsync(() => page.Text("#packages").Contains("Contoso.Levers", StringComparison.Ordinal));
		Assert.Equal("Packages to allow", page.Text("#custom-state"));
		Assert.Equal("3 things need these extensions.", page.Text("#problems-waiting"));
		Assert.DoesNotContain(page.All(".problem-why"), static why => why.Text.Contains("Contoso.Levers", StringComparison.Ordinal));
		await page.ClickAsync("#problems-waiting");
		Assert.Equal(3, page.All(".problem-why").Count(static why => why.Text.Contains("Contoso.Levers", StringComparison.Ordinal)));

		await page.ClickAsync("#custom-state");
		await page.ClickAsync("[data-extension='Contoso.Levers']");
		await page.UntilAsync(() => page.Has("#ext-agree"));
		Assert.Contains("everything you can do on this PC", page.Text("#ext-permission"), StringComparison.Ordinal);
		await page.ClickAsync("#ext-agree");
		await page.UntilAsync(() => !page.Has("#ext-permission"));
		await page.ClickAsync("#custom-state");
		Assert.DoesNotContain("Contoso.Levers", page.Text("#packages"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheButtons_AreInOneRow()
	{
		await using var page = await OpenAsync("Mine.Extensions");
		Assert.Equal(["Add to another profile…", "Pack a release", "Remove"], page.All("#extension-details .ext-buttons").Single(static row => row.Find("#ext-remove") is not null).All("button").Select(static button => button.Text));

		await page.ClickAsync("[data-extension='Other.Tools']");
		await page.UntilAsync(() => page.Has("#ext-add-here"));
		Assert.False(page.Has("#extension-details select"));
		Assert.Equal(["Add to this profile", "Make global"], page.All("#extension-details .ext-buttons button").Select(static button => button.Text));
	}

	[Fact]
	public async Task TheSearch_HasWhatTheListsOffer()
	{
		await using var page = await OpenAsync("Mine.Extensions");
		foreach (var action in (string[])["Pin this extension to its version", "Pin this extension to 1.0.0-debug.4", "Use this extension in all profiles", "Add this extension to another profile…", "Pack a release of this extension", "Remove this extension"])
		{
			Assert.Contains(await SearchAsync(page, action), line => line.Contains(action, StringComparison.Ordinal));
			await page.PressAsync("Escape");
		}

		await SearchAsync(page, "Pin this extension to its version");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.One(Version).Value == "1.0.0-debug.3");

		await SearchAsync(page, "Follow the newest version of this extension");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.One(Version).Value == "newest");
	}

	[Fact]
	public async Task TheSearch_LeadsToALongList_AndStillHasItsMainChoices()
	{
		await using var page = await OpenAsync("Often.Built");
		Assert.Equal(9, Choices(page, Version).Length);
		Assert.Contains(await SearchAsync(page, "Pin this extension"), static line => line.Contains("Pin this extension to its version", StringComparison.Ordinal));
		Assert.DoesNotContain(page.All("#search-list .row"), static row => row.Text.Contains("debug.5", StringComparison.Ordinal));
		await page.PressAsync("Escape");

		await SearchAsync(page, "Choose the version of this extension");
		await page.PressAsync("Enter");
		Assert.Equal("ext-version", page.FocusedId);
	}

	// ---- One that is missing --------------------------------------------------------------------

	private const string FromFile = "[data-extension-file='My.Extension']";

	private static readonly ProfileDocument _Imported = Change("Imported", """ "packages": [ { "id": "My.Extension", "version": "1.0.2" }, { "id": "Other.Tools", "version": "3.0.0" } ] """);

	private static async Task<EditorPage> OpenMissingAsync()
	{
		var host = new EditorHost(string.Empty, """ "packages": [ { "package": "Other.Tools", "version": "3.0.0" } ] """, [_Imported]);
		host.SetBuild("failed", """{ "code": "package.missing", "message": "My.Extension 1.0.2 is neither on this PC nor on nuget.org." }""");
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has(FromFile));
		return page;
	}

	private static string Named(EditorPage page) => page.Host.Stored(_Imported.Id).Packages!.Value.Single(static package => package.Id == "My.Extension").Version;

	private static async Task ChooseFileAsync(EditorPage page, string name)
	{
		await page.FillAsync("#picker-text", $"\"{PcPath.Of($@"C:\Downloads\{name}")}\"");
		await page.UntilAsync(() => page.Has("#pick-list .pick-row"));
		Assert.Equal($"Add {name}", page.One("#pick-list .pick-row").Text);
		await page.PressAsync("Enter");
	}

	[Fact]
	public async Task OneThatIsMissing_SaysSo_AndCanComeFromAFile()
	{
		await using var page = await OpenMissingAsync();
		Assert.Equal("My.Extension 1.0.2 is neither on this PC nor on nuget.org.", page.Text("[data-extension='My.Extension'] .ext-types"));
		Assert.Single(page.All("[data-extension-file]"));
		// It comes from nowhere.
		Assert.Equal(string.Empty, page.Text("[data-extension='My.Extension'] .ext-origin"));
		Assert.Equal("file", page.Text("[data-extension='Other.Tools'] .ext-origin"));

		await page.ClickAsync(FromFile);
		Assert.Contains("can do everything you can do on this PC", page.Text("#picker-note"), StringComparison.Ordinal);
		await ChooseFileAsync(page, "My.Extension.1.0.2.nupkg");

		await page.UntilAsync(() => !page.Has(FromFile));
		Assert.False(page.Has("#picker"));
		Assert.Equal("1.0.2", Named(page));
		await page.UntilAsync(() => page.Has("#extension-details"));
		Assert.False(page.Has("#ext-file"));
	}

	[Fact]
	public async Task TheFileOfAnotherVersion_IsAskedAbout()
	{
		await using var page = await OpenMissingAsync();
		await page.ClickAsync(FromFile);
		await ChooseFileAsync(page, "My.Extension.1.0.3.nupkg");
		Assert.Equal("This is My.Extension 1.0.3, the profile names 1.0.2.", page.One("[role=dialog]")["aria-label"]);
		Assert.Equal(["Use 1.0.3", "Cancel"], page.All("#pick-list .pick-row").Select(static row => row.Text));

		// There is nothing to type, so the choice itself has the focus.
		Assert.Equal("This is My.Extension 1.0.3, the profile names 1.0.2.", page.Text("#picker-asks"));
		Assert.False(page.Has("#picker input"));
		Assert.Equal("pick-row-0", page.FocusedId);
		await page.PressAsync("ArrowDown");
		Assert.Equal(("pick-row-1", "Cancel"), (page.FocusedId, page.Text("#pick-list .pick-row.on")));
		await page.PressAsync("ArrowDown");
		Assert.Equal("pick-row-0", page.FocusedId);

		await page.PressAsync("ArrowUp", "Enter");
		Assert.False(page.Has("#picker"));
		Assert.Equal("file-of-My.Extension", page.FocusedId);
		Assert.True(page.Has(FromFile));
		Assert.Equal("1.0.2", Named(page));

		await page.ClickAsync(FromFile);
		await ChooseFileAsync(page, "My.Extension.1.0.3.nupkg");
		await page.PressAsync("Escape");
		Assert.False(page.Has("#picker"));
		Assert.Equal("1.0.2", Named(page));

		// The details have the same way out.
		await page.ClickAsync("[data-extension='My.Extension']");
		await page.UntilAsync(() => page.Has("#ext-file"));
		await page.ClickAsync("#ext-file");
		await ChooseFileAsync(page, "My.Extension.1.0.3.nupkg");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => !page.Has(FromFile));
		await page.UntilAsync(() => Named(page) == "1.0.3");
	}

	[Fact]
	public async Task TheFileOfAnotherPackage_IsNoAnswer()
	{
		await using var page = await OpenMissingAsync();
		await page.ClickAsync(FromFile);
		await page.FillAsync("#picker-text", PcPath.Of(@"C:\Downloads\Other.Tools.3.0.0.nupkg"));
		await page.UntilAsync(() => page.Has("#picker-none") && page.Text("#picker-none") == "This is Other.Tools 3.0.0, not My.Extension.");
		Assert.True(page.Has("#picker-none.bad"));
		await page.PressAsync("Enter");
		Assert.True(page.Has("#picker"));
		Assert.Empty(page.All("#pick-list .pick-row"));

		await page.PressAsync("Escape");
		Assert.True(page.Has(FromFile));
		Assert.Equal("1.0.2", Named(page));
	}

	[Fact]
	public async Task WhatIsMissing_ComesFromNowhere_AndADebugVersionCanHaveNoUpdate()
	{
		var host = new EditorHost(string.Empty, string.Empty,
			[Change("Imported", """ "packages": [ { "id": "My.Extension", "version": "1.0.2" }, { "id": "Their.Tools", "version": "1.0.0-debug.3" } ] """)]);
		host.SetBuild("failed", """{ "code": "package.missing", "message": "My.Extension 1.0.2 is neither on this PC nor on nuget.org." }, { "code": "package.missing", "message": "Their.Tools 1.0.0-debug.3 is not on this PC." }""");
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has(FromFile));

		await page.ClickAsync("[data-extension='My.Extension']");
		await page.UntilAsync(() => page.Has("#ext-look"));
		Assert.False(page.Has("#ext-from"));

		await page.ClickAsync("[data-extension='Their.Tools']");
		await page.UntilAsync(() => !page.Has("#ext-look"));
		Assert.True(page.Has("#ext-file"));
		Assert.False(page.Has("#ext-from"));
	}

	/// <summary>"Copy as path" in the Explorer puts it in quotes.</summary>
	[Fact]
	public async Task APathInQuotes_IsAccepted_ForANewOneToo()
	{
		await using var page = await OpenMissingAsync();
		await page.ClickAsync("#ext-add");
		await page.FillAsync("#picker-text", $"\"{PcPath.Of(@"C:\Downloads\New.Tools.1.0.0.nupkg")}\"");
		Assert.Contains("Add New.Tools.1.0.0.nupkg", page.All("#pick-list .pick-row").Select(static row => row.Text));
	}

	private static byte[] Package(string id, string version)
	{
		using var bytes = new MemoryStream();
		using (var zip = new System.IO.Compression.ZipArchive(bytes, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
		{
			using var writer = new StreamWriter(zip.CreateEntry("a.nuspec").Open());
			writer.Write($"<package><metadata><id>{id}</id><version>{version}</version></metadata></package>");
		}

		return bytes.ToArray();
	}

	private static string[] Lines(EditorPage page) => [..page.All("#pick-list .pick-row").Select(static row => row.Text)];

	[Fact]
	public async Task AFileFromTheBrowser_StandsInForAMissingOne()
	{
		await using var page = await OpenMissingAsync();
		await page.ClickAsync(FromFile);
		Assert.Equal(["Choose a file…a .nupkg file"], Lines(page));
		Assert.StartsWith("Type or paste the whole path", page.Text("#picker-none"), StringComparison.Ordinal);

		// The line is only there while nothing is typed.
		await page.FillAsync("#picker-text", PcPath.Of(@"C:\Downloads\My.Extension.1.0.2.nupkg"));
		await page.UntilAsync(() => page.Has("#pick-list .pick-row"));
		Assert.Equal(["Add My.Extension.1.0.2.nupkg"], Lines(page));
		await page.FillAsync("#picker-text", string.Empty);
		await page.PressAsync("Enter");
		Assert.True(page.Has("#picker-file"));

		await page.GiveFileAsync("smooth.cs", [1]);
		await page.UntilAsync(() => page.Has("#picker-none.bad"));
		Assert.StartsWith("The browser doesn’t tell where a script is", page.Text("#picker-none"), StringComparison.Ordinal);
		await page.GiveFileAsync("smooth.nupkg", [1, 2, 3]);
		await page.UntilAsync(() => page.Text("#picker-none") == "“smooth.nupkg” is not a package, or it is damaged.");
		await page.GiveFileAsync("a.nupkg", Package("Other.Tools", "3.0.0"));
		await page.UntilAsync(() => page.Text("#picker-none") == "This is Other.Tools 3.0.0, not My.Extension.");
		Assert.Single(Lines(page));

		// The name of the file says nothing.
		await page.GiveFileAsync("Other.Tools.3.0.0.nupkg", Package("My.Extension", "1.0.3"));
		await page.UntilAsync(() => page.Has("#picker-asks"));
		Assert.Equal("This is My.Extension 1.0.3, the profile names 1.0.2.", page.Text("#picker-asks"));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => !page.Has(FromFile));
		await page.UntilAsync(() => Named(page) == "1.0.3");
	}

	[Fact]
	public async Task AFileFromTheBrowser_CanBeANewExtension()
	{
		await using var page = await OpenMissingAsync();
		await page.ClickAsync("#ext-add");
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.Text.StartsWith("From a file…", StringComparison.Ordinal)));
		Assert.Equal(["Choose a file…a .nupkg file"], Lines(page));

		await page.GiveFileAsync("download (1).nupkg", Package("New.Tools", "1.0.0"));
		await page.UntilAsync(() => page.Has("#picker-asks"));
		Assert.Equal("Which profiles can use New.Tools?", page.Text("#picker-asks"));
		Assert.Equal(["Only Imported", "All profiles", "Cancel"], Lines(page));
		Assert.Equal("This is New.Tools 1.0.0. Its code can do everything you can do on this PC, and already runs while it is built. SharpSticks hasn’t checked it.", page.Text("#picker-note"));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Host.Stored(_Imported.Id).Packages!.Value.Any(static package => package is { Id: "New.Tools", Version: "1.0.0" }));
	}

	/// <summary>The same field takes a file that is dropped on the page and one that is chosen for an import.</summary>
	[Fact]
	public async Task ADroppedPackage_IsForTheOneThatIsMissing_AfterAQuestion()
	{
		await using var page = await OpenMissingAsync();
		await DropAsync(Package("My.Extension", "1.0.2"));
		await page.UntilAsync(() => page.Has("#picker-asks"));
		Assert.Equal("This is My.Extension 1.0.2, which is missing here.", page.Text("#picker-asks"));
		Assert.Contains("can do everything you can do on this PC", page.Text("#picker-note"), StringComparison.Ordinal);
		await page.PressAsync("Escape");
		Assert.True(page.Has(FromFile));

		await DropAsync([1, 2, 3]);
		await page.UntilAsync(() => page.All(".toast").Any(static toast => toast.Text.Contains("“download.nupkg” is not a package, or it is damaged.", StringComparison.Ordinal)));
		Assert.False(page.Has("#picker"));

		await DropAsync(Package("My.Extension", "1.0.2"));
		await page.UntilAsync(() => page.Has("#picker-asks"));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => !page.Has(FromFile));
		Assert.Equal("1.0.2", Named(page));

		async Task DropAsync(byte[] content)
		{
			await page.PressAsync("Ctrl+k");
			await page.TypeAsync("Import a script or");
			await page.PressAsync("Enter");
			await page.GiveFileAsync("download.nupkg", content);
		}
	}

	[Fact]
	public async Task TheSearch_HasTheFileOfAMissingOne_Once()
	{
		await using var page = await OpenMissingAsync();
		await page.ClickAsync("[data-extension='My.Extension']");
		await page.UntilAsync(() => page.Has("#ext-file"));
		Assert.Single(await SearchAsync(page, "Add My.Extension from a file"), static line => line == "Add My.Extension from a file… Actions");
		await page.PressAsync("Enter");
		Assert.Equal("Path of the .nupkg file of My.Extension", page.One("[role=dialog]")["aria-label"]);
	}
}
