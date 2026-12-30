using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The page in the place of a profile whose file can't be opened, and the ways there and back.</summary>
public sealed class UnreadablePageTests
{
	private const string Newer = """{ "formatVersion": 99, "id": "p-zoom", "name": "Zoom" }""";
	private const string Damaged = "{\n \"formatVersion\": 1, \"id\": \"p-zoom\", \"name\": \"Zoom\",\n \"layers\": [\n}";
	private static string Good => ProfileJson.Write(EditorProfiles.Flight with { Id = "p-zoom", Name = "Zoom" });

	private static string FileIn(EditorHost host) => Path.Combine(host.Folder, "Zoom.json");

	private static EditorHost With(string text)
	{
		var host = new EditorHost(EditorProfiles.Flight);
		File.WriteAllText(FileIn(host), text);
		return host;
	}

	/// <summary>Another program changes the folder, and the app notices it.</summary>
	private static void Change(EditorPage page, Action change)
	{
		page.Host.Services.Sessions.NoticeFiles(page.Host.Store);
		change();
		page.Host.Services.Sessions.NoticeFiles(page.Host.Store);
	}

	private static PageElement Row(EditorPage page, string name) => page.All("[id^=picker-row-]").First(row => row.One(".nm").Text == name);

	private static async Task PickAsync(EditorPage page, string name)
	{
		if (!page.Has("#profile-picker"))
		{
			await page.ClickAsync("#profile");
		}

		await page.ClickAsync(Row(page, name));
	}

	private static Task UnreadAsync(EditorPage page) => page.UntilAsync(() => page.Has("#unread") && !page.Has("#frame"));
	private static Task ProfileAsync(EditorPage page, string name) => page.UntilAsync(() => page.Has("#frame") && !page.Has("#unread") && page.Text("#profile") == name);

	[Theory]
	[InlineData(Newer, "needs a newer SharpSticks", "“Zoom” needs a newer SharpSticks.", null, "It uses something that this version doesn’t know. The file is unchanged. Update SharpSticks to open it.")]
	[InlineData(Damaged, "can’t be read", "“Zoom.json” can’t be read.", "There is a mistake in line 4 or just before it.", "The file is unchanged. Once it is repaired, it opens here by itself.")]
	public async Task TheList_LeadsToThePage_AndBackLeadsAway(string text, string mark, string title, string? reason, string about)
	{
		await using var page = await EditorPage.OpenAsync(With(text));
		await page.ClickAsync("#profile");
		var row = Row(page, "Zoom");
		Assert.Equal((mark, FileIn(page.Host)), (row.One(".right").Text, row["title"]));
		Assert.Equal(mark, row.One(".right .bad").Text);

		await page.ClickAsync(row);
		await UnreadAsync(page);

		Assert.Equal(("Zoom", title, about, FileIn(page.Host)), (page.Text("#profile"), page.Text("#unread-title"), page.Text("#unread-about"), page.Text("#unread-path")));
		Assert.Equal(reason, page.Has("#unread-reason") ? page.Text("#unread-reason") : null);
		if (reason is not null)
		{
			Assert.Equal("'}' is an invalid start of a value.", page.One("#unread-reason")["title"]);
		}

		Assert.False(page.Has("#tab-routes") || page.Has("#run") || page.Has("#modes") || page.Has("#profile-picker"));
		Assert.Equal("unread", page.FocusedId);
		Assert.EndsWith("#profile=p-zoom", page.Address);

		await page.ClickAsync("#back");
		await ProfileAsync(page, EditorProfiles.Flight.Name!);
		await page.ClickAsync("#forward");
		await UnreadAsync(page);
		Assert.Equal(text, await File.ReadAllTextAsync(FileIn(page.Host), TestContext.Current.CancellationToken));
	}

	/// <summary>All that is said of a profile is at the right end. Those that can be opened come first.</summary>
	[Fact]
	public async Task TheList_SaysAllAtTheRight_AndHasTheOthersFirst()
	{
		var host = new EditorHost(EditorProfiles.Flight, EditorProfiles.Flight with { Id = "p-zoom", Name = "Zoom" }) { IsRunning = true };
		File.WriteAllText(Path.Combine(host.Folder, "Alpha.json"), Newer.Replace("Zoom", "Alpha"));
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#profile");

		var rows = page.All("[id^=picker-row-]").Take(3).Select(static row => (row.One(".nm").Text, row.One(".right").Text));
		Assert.Equal([(EditorProfiles.Flight.Name!, "running, open"), ("Zoom", ""), ("Alpha", "needs a newer SharpSticks")], rows);
	}

	/// <summary>What was edited before is still there, with its undo.</summary>
	[Fact]
	public async Task TheOpenProfile_KeepsItsEdits()
	{
		await using var page = await EditorPage.OpenAsync(With(Damaged));
		await page.ClickAsync("#tab-routes");
		var routes = page.All("#routes-list .row").Count;
		await page.ClickAsync("#routes-list .row");
		await page.PressAsync("Delete");
		await page.UntilAsync(() => page.All("#routes-list .row").Count == routes - 1);

		await PickAsync(page, "Zoom");
		await UnreadAsync(page);
		await page.ClickAsync("#unread-other");
		await PickAsync(page, EditorProfiles.Flight.Name!);
		await ProfileAsync(page, EditorProfiles.Flight.Name!);

		Assert.Equal(routes - 1, page.All("#routes-list .row").Count);
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.All("#routes-list .row").Count == routes);
	}

	/// <summary>Neither the file nor its path comes from the page.</summary>
	[Fact]
	public async Task ShowInFolder_AsksTheApp()
	{
		await using var page = await EditorPage.OpenAsync(With(Damaged));
		await PickAsync(page, "Zoom");
		await UnreadAsync(page);

		await page.ClickAsync("#unread-show");
		await page.UntilAsync(() => page.Host.ShownFiles.Count > 0);
		Assert.Equal([FileIn(page.Host)], page.Host.ShownFiles);

		// The app doesn't know yet that it is gone.
		File.Delete(FileIn(page.Host));
		await page.ClickAsync("#unread-show");
		await page.UntilAsync(() => page.Has(".toast-text") && page.Text(".toast-text") == "This file is gone.");
	}

	/// <summary>If it is the only one, nobody is told that there is no profile yet. It is also where the user was last.</summary>
	[Theory]
	[InlineData(null)]
	[InlineData("profile=p-zoom&mode=landing")]
	public async Task WithoutAnyOther_ThePageOpensThere_AndBecomesTheProfile(string? link)
	{
		var host = With(Damaged);
		File.Delete(host.Store.Find(EditorProfiles.Flight.Id)!.Path);
		await using var page = await EditorPage.OpenAsync(host, link);
		Assert.True(page.Has("#unread"));
		Assert.False(page.Has("#empty"));
		await page.ReloadAsync();
		Assert.True(page.Has("#unread"));

		// First it is wrong in another way.
		Change(page, () => File.WriteAllText(FileIn(host), Newer));
		await page.UntilAsync(() => page.Text("#unread-title") == "“Zoom” needs a newer SharpSticks.");

		Change(page, () => File.WriteAllText(FileIn(host), Good));
		await ProfileAsync(page, "Zoom");
		Assert.Equal(link is null ? "Main" : "Landing", page.Text("#routes-mode"));
		// It is still the same visit.
		Assert.True(page.One("#back").IsDisabled);
	}

	/// <summary>Too broken to say which profile it is, it goes by its file. Once it is repaired, it is the profile again.</summary>
	[Fact]
	public async Task WithoutAnId_ItGoesByItsFile()
	{
		await using var page = await EditorPage.OpenAsync(With("{"));
		await PickAsync(page, "Zoom");
		await UnreadAsync(page);
		Assert.EndsWith("#profile=Zoom.json", page.Address);

		Change(page, () => File.WriteAllText(FileIn(page.Host), Good));
		await ProfileAsync(page, "Zoom");
		await page.UntilAsync(() => page.Address.Contains("#profile=p-zoom", StringComparison.Ordinal));
	}

	[Fact]
	public async Task WhenTheFileIsDeleted_ThePageSaysSo()
	{
		await using var page = await EditorPage.OpenAsync(With(Damaged));
		await PickAsync(page, "Zoom");
		await UnreadAsync(page);

		Change(page, () => File.Delete(FileIn(page.Host)));

		await page.UntilAsync(() => page.Has("#empty") && page.Has("#profile-picker"));
		Assert.Contains("“Zoom” was removed.", page.Text(".toast-text"));
		await PickAsync(page, EditorProfiles.Flight.Name!);
		await ProfileAsync(page, EditorProfiles.Flight.Name!);
	}

	/// <summary>The profile, with a route selected that isn't in its first mode.</summary>
	private static async Task<EditorPage> OpenLandingAsync()
	{
		var page = await EditorPage.OpenAsync(With(Good), "profile=p-zoom&mode=landing");
		await ProfileAsync(page, "Zoom");
		await page.ClickAsync(Yaw);
		await page.UntilAsync(() => page.Has("#routes-list .row.on") && page.Address.Contains("landing-yaw", StringComparison.Ordinal));
		return page;
	}

	private const string Yaw = "main [data-route=landing-yaw]";
	private static string Selected(EditorPage page) => $"{page.Text("#routes-mode")}/{page.One("#routes-list .row.on").Id}";

	/// <summary>A program that saves the file in two steps leaves it broken for a moment. The page stays as it is.</summary>
	[Fact]
	public async Task AnOpenProfile_StaysAsItIs_WhileItsFileIsOnlyHalfWritten()
	{
		await using var page = await OpenLandingAsync();
		var selected = Selected(page);

		for (var round = 0; round < 3; round++)
		{
			Change(page, () => File.WriteAllText(FileIn(page.Host), "{ half"));
			await page.PassAsync(2500);
			Assert.True(page.Has("#frame"));
			Assert.Equal(selected, Selected(page));
			Change(page, () => File.WriteAllText(FileIn(page.Host), Good));
			await page.PassAsync(200);
		}

		await page.PassAsync(5000);
		Assert.Equal((true, selected, false), (page.Has("#frame"), Selected(page), page.Has(".toast-text")));
		Assert.Empty(page.Host.Store.Versions("p-zoom"));
	}

	/// <summary>If it stays broken, its own page says so and no notice does. When it is repaired, all is where it was.</summary>
	[Fact]
	public async Task AnOpenProfile_ThatIsBroken_LeadsToThePage_AndBack()
	{
		await using var page = await OpenLandingAsync();
		var (selected, address) = (Selected(page), page.Address);

		Change(page, () => File.WriteAllText(FileIn(page.Host), Damaged));
		await UnreadAsync(page);

		Assert.False(page.Has(".toast-text"));
		Assert.Equal(("Zoom", "“Zoom.json” can’t be read.", address), (page.Text("#profile"), page.Text("#unread-title"), page.Address));
		Change(page, () => File.WriteAllText(FileIn(page.Host), Good));
		await ProfileAsync(page, "Zoom");
		await page.UntilAsync(() => page.Has("#routes-list .row.on"));

		Assert.Equal((selected, address), (Selected(page), page.Address));
		Assert.False(page.Has(".toast-text"));
	}

	/// <summary>Nobody has stored a version, and the last edit wasn't stored either. Both are there afterwards, with undo.</summary>
	[Fact]
	public async Task WhatWasOpen_IsNotLost()
	{
		await using var page = await OpenLandingAsync();
		Assert.Empty(page.Host.Store.Versions("p-zoom"));

		await File.WriteAllTextAsync(FileIn(page.Host), Damaged, TestContext.Current.CancellationToken);
		await page.PressAsync("Delete");
		await page.UntilAsync(() => !page.Has(Yaw));
		page.Host.Services.Sessions.NoticeFiles(page.Host.Store);
		page.Host.Clock.Later = TimeSpan.FromSeconds(3);
		await UnreadAsync(page);
		Assert.Equal(Damaged, await File.ReadAllTextAsync(FileIn(page.Host), TestContext.Current.CancellationToken));
		Assert.NotNull(page.Host.Store.ReadDraft("p-zoom", BranchList.MainId));

		// The app has kept it by the time that the page asks.
		await page.ClickAsync("#unread-use");
		await ProfileAsync(page, "Zoom");

		Assert.Equal(("Landing", false), (page.Text("#routes-mode"), page.Has(Yaw)));
		Assert.False(page.Has("#draft-keep"));
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Has(Yaw));
	}

	/// <summary>Deleted while the page still waited for the end of a save.</summary>
	[Fact]
	public async Task AnOpenProfile_ThatIsReallyGone_WasRemoved()
	{
		await using var page = await OpenLandingAsync();
		Change(page, () => File.WriteAllText(FileIn(page.Host), Damaged));
		await page.PassAsync(500);
		Change(page, () => File.Delete(FileIn(page.Host)));

		await page.UntilAsync(() => page.Has("#empty") && page.Has("#profile-picker"));
		Assert.Contains("“Zoom” was removed.", page.Text(".toast-text"));
	}

	/// <summary>The profile opens again, and the damaged file is kept where the button says.</summary>
	[Fact]
	public async Task TheStoredVersion_TakesThePlaceOfTheDamagedFile()
	{
		var host = With(Good);
		host.Store.Write("p-zoom", Good);
		var version = host.Store.Versions("p-zoom").MaxBy(static version => version.SavedAt)!;
		File.WriteAllText(FileIn(host), Damaged);
		await using var page = await EditorPage.OpenAsync(host);
		await PickAsync(page, "Zoom");
		await UnreadAsync(page);
		var folder = Path.Combine("versions", "p-zoom");
		Assert.Equal([$"Use the version from {TimeText.WithinText(version.SavedAt.LocalDateTime, DateTime.Now)}", "Show in folder", "Open another profile"], page.All("#unread button").Select(static button => button.Text));
		Assert.Equal($"The damaged file is kept in the folder {folder}.", page.One("#unread-use")["title"]);

		await page.ClickAsync("#unread-use");

		await ProfileAsync(page, "Zoom");
		Assert.Equal(Good, await File.ReadAllTextAsync(FileIn(host), TestContext.Current.CancellationToken));
		Assert.Equal(Damaged, await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(Path.Combine(host.Folder, folder), "unreadable-*")), TestContext.Current.CancellationToken));
		await page.UntilAsync(() => page.Has(".toast-text"));
		Assert.Equal($"“Zoom” is back as of {TimeText.WithinText(version.SavedAt.LocalDateTime, DateTime.Now)}. The damaged file is kept.", page.Text(".toast-text"));
		await page.ClickAsync(page.All(".toast button").Single(static button => button.Text == "Show in folder"));
		await page.UntilAsync(() => page.Host.ShownFiles.Count > 0);
		Assert.Equal(Directory.GetFiles(Path.Combine(host.Folder, folder), "unreadable-*"), host.ShownFiles);

		// It is the same visit.
		await page.ClickAsync("#back");
		await ProfileAsync(page, EditorProfiles.Flight.Name!);
	}

	/// <summary>It finds the profiles there too, because nothing else can be searched without one.</summary>
	[Theory]
	[InlineData("Ctrl+k")]
	[InlineData("Shift", "Shift")]
	public async Task TheSearch_OpensOnThePageToo(params string[] keys)
	{
		await using var page = await EditorPage.OpenAsync(With(Damaged), "profile=p-zoom");
		await UnreadAsync(page);
		await page.PressAsync(keys);
		await page.UntilAsync(() => page.FocusedId == "search-text");
		await page.PressAsync("Escape");
		await page.UntilAsync(() => !page.Has("#search"));
		Assert.Equal("unread", page.FocusedId);

		await page.PressAsync(keys);
		await page.UntilAsync(() => page.FocusedId == "search-text");
		await page.TypeAsync("Fli");
		Assert.Equal(EditorProfiles.Flight.Name, page.One("#search-row-0 .nm").Text);
		Assert.Contains("New profile", page.Text("#search-list"));
		await page.PressAsync("Enter");
		await ProfileAsync(page, EditorProfiles.Flight.Name!);
	}

	[Fact]
	public async Task TheSearch_FindsIt()
	{
		await using var page = await EditorPage.OpenAsync(With(Newer));
		await page.ClickAsync("#search-open");
		await page.TypeAsync("Zoom");
		await page.UntilAsync(() => page.All("[role=dialog] .row").Any(IsIt));
		await page.ClickAsync(page.All("[role=dialog] .row").First(IsIt));
		await UnreadAsync(page);

		static bool IsIt(PageElement row) => row.Text.Contains("needs a newer SharpSticks", StringComparison.Ordinal);
	}
}
