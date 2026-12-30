using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Which profiles have an extension: from its row, for another profile, removed, and after going back to a version. See <see cref="ExtensionPageTests"/>.</summary>
public sealed class ExtensionScopePageTests
{
	private const string Extensions =
		"""
		"sources": [{ "package": "Mine.Extensions" }],
		"packages": [
			{ "package": "Mine.Extensions", "version": "1.0.0-debug.3" }, { "package": "Shared.Extensions", "version": "1.0.0-debug.7" }, { "package": "Shared.Extensions", "version": "1.0.0-debug.6" },
			{ "package": "Other.Tools", "version": "3.0.0", "agreed": true, "offers": [
				{ "type": "other.mouseAssist", "category": "modifier", "description": "Helps the mouse.", "properties": [] }, { "type": "other.tapTwice", "category": "macroAction", "properties": [] }
			] }
		],
		"global": [{ "package": "Shared.Extensions", "version": "1.0.0-debug.7", "follow": true }]
		""";

	private const string Here = "In this profile";
	private const string All = "For all profiles";
	private const string Unused = "On this PC, not used here";

	private static async Task<EditorPage> OpenAsync(params ProfileDocument[] profiles)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(string.Empty, Extensions, [..profiles]));
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has("[data-extension='Other.Tools']"));
		return page;
	}

	private static ProfileDocument First => Change("First", """ "packages": [{ "id": "Mine.Extensions", "version": "1.0.0-debug.3", "follow": true }] """);

	/// <summary>The heading above the row of an extension.</summary>
	private static string? Group(EditorPage page, string id)
	{
		string? group = null;
		foreach (var line in page.All("#pf-extensions .ext-kind, #pf-extensions [data-extension]"))
		{
			if (line.HasClass("ext-kind"))
			{
				group = line.Text;
			}
			else if (line["data-extension"] == id)
			{
				return group;
			}
		}

		return null;
	}

	private static PackageDto? Stored(EditorPage page, string profile, string id) => page.Host.Edited(profile).Packages?.FirstOrDefault(package => package.Id == id);

	private static async Task RemoveAsync(EditorPage page, string id)
	{
		await page.ClickAsync($"[data-extension='{id}']");
		await page.UntilAsync(() => page.Has("#ext-remove"));
		await page.ClickAsync("#ext-remove");
	}

	[Fact]
	public async Task ARow_SaysWhatIsInIt_AndAddsItHereOrForAll()
	{
		await using var page = await OpenAsync(First);
		Assert.Equal((Here, All, Unused), (Group(page, "Mine.Extensions"), Group(page, "Shared.Extensions"), Group(page, "Other.Tools")));
		Assert.Equal(["Mouse assist", "Tap twice"], page.All("[data-extension='Other.Tools'] .ext-chip").Select(static chip => chip.Text));

		await page.ClickAsync("[data-extension-add='Other.Tools']");
		await page.UntilAsync(() => Group(page, "Other.Tools") == Here);
		Assert.Equal("3.0.0", Stored(page, "first", "Other.Tools")?.Version);
		await RemoveAsync(page, "Other.Tools");
		await page.UntilAsync(() => Group(page, "Other.Tools") == Unused);
		Assert.Null(Stored(page, "first", "Other.Tools"));

		await page.ClickAsync("[data-extension-global='Other.Tools']");
		await page.UntilAsync(() => Group(page, "Other.Tools") == All);
		Assert.Null(Stored(page, "first", "Other.Tools"));
	}

	[Fact]
	public async Task AnotherProfile_CanGetItToo()
	{
		await using var page = await OpenAsync(First, Change("Second"));
		await page.ClickAsync("[data-extension='Mine.Extensions']");
		await page.UntilAsync(() => page.Has("#ext-add-to"));

		await page.ClickAsync("#ext-add-to");
		await page.TypeAsync("Second");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => Stored(page, "second", "Mine.Extensions") is not null);
		Assert.NotNull(Stored(page, "first", "Mine.Extensions"));
	}

	[Fact]
	public async Task TheSearch_FindsATypeOfOneThatIsNotUsed_AndAddsIt()
	{
		await using var page = await OpenAsync(First);
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("Mouse assist");
		await page.UntilAsync(() => page.All("#search-list .row").Any(static row => row.Text.Contains("from Other.Tools, not used here", StringComparison.Ordinal)));

		await page.PressAsync("Enter");

		await page.UntilAsync(() => Group(page, "Other.Tools") == Here);
		Assert.Equal("3.0.0", Stored(page, "first", "Other.Tools")?.Version);
	}

	/// <summary>The version that all profiles had then belongs to it, until the user goes on with the newest.</summary>
	[Fact]
	public async Task AProfileFromAnOldVersion_KeepsWhatItRanWith_UntilReload()
	{
		await using var page = await OpenAsync(Change("Back", """ "packages": [{ "id": "Shared.Extensions", "version": "1.0.0-debug.6", "global": true }] """));
		Assert.Contains("1.0.0-debug.6, from the version you went back to", page.Text("[data-extension='Shared.Extensions']"), StringComparison.Ordinal);

		await page.ClickAsync("[data-extension='Shared.Extensions']");
		await page.UntilAsync(() => page.Has("#ext-reload"));
		await page.ClickAsync("#ext-reload");

		await page.UntilAsync(() => page.Text("[data-extension='Shared.Extensions']").Contains("follows newest (1.0.0-debug.7)", StringComparison.Ordinal));
	}

	[Fact]
	public async Task AProfileWithAVersionThatIsGone_SaysThatTheCurrentOneIsUsed()
	{
		await using var page = await OpenAsync(Change("Gone", """ "packages": [{ "id": "Shared.Extensions", "version": "1.0.0-debug.2", "global": true }] """));
		await page.UntilAsync(() => page.All(".toast-text").Any(static toast => toast.Text == "This version ran with Shared.Extensions 1.0.0-debug.2, which isn’t on this PC anymore. The current one is used."));
	}

	/// <summary>Code from before there were extensions needs an id first. Without an answer it stays in the list.</summary>
	[Fact]
	public async Task OldCode_AsksForItsId_AndIsForAllProfilesThen()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(string.Empty, """ "sources": [{ "package": "Old.Code", "folder": "globals", "old": true }], "packages": [] """, [Change("Before")]));
		await page.UntilAsync(() => page.Has("#picker-text") && page.One("#picker-text").Value == "Old.Code");
		await page.PressAsync("Escape");
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has(".ext-old button"));

		await page.ClickAsync(".ext-old button");
		await page.FillAsync("#picker-text", "Mine.Extensions");
		await page.UntilAsync(() => page.Has("#pick-list .pick-row"));
		await page.PressAsync("Enter");

		await page.UntilAsync(() => !page.Has(".ext-old") && Group(page, "Mine.Extensions") == All);
	}
}
