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
		"online": [ { "package": "Acme.Curves", "versions": [ "2.0.0", "1.5.0", "1.0.0" ], "by": "acme" } ]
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

	private static async Task<EditorPage> OpenAsync(string extension)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(string.Empty, Extensions, [_Profile, Change("Second")]));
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
}
