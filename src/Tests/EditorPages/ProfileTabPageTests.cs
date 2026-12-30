using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The Profile tab while the profile runs: its name, starting and stopping, and the versions that each Apply keeps.</summary>
public sealed class ProfileTabPageTests
{
	private const string Id = "first";

	private static readonly ProfileDocument _First = Change("First");

	private static async Task<EditorPage> OpenAsync(bool isRunning = true)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(_First, Change("Other")) { IsRunning = isRunning });
		await page.ClickAsync("#tab-profile");
		return page;
	}

	/// <summary>A version for each of the names, and the last one runs.</summary>
	private static async Task<EditorPage> OpenAsync(params string[] names)
	{
		var page = await OpenAsync();
		foreach (var name in names)
		{
			await ApplyAsync(page, name);
		}

		return page;
	}

	private static string[] Rows(EditorPage page) => [..page.All(".pf-version").Select(static row => row.Parts)];
	private static int[] On(EditorPage page) => [..page.All(".pf-version").Index().Where(static row => row.Item.HasClass("on")).Select(static row => row.Index)];
	private static string Name(EditorPage page) => page.One("#pf-name").Value;

	/// <summary>The names of the profile in its versions, the oldest first.</summary>
	private static string?[] Kept(EditorPage page) =>
		[..page.Host.Store.Versions(Id).OrderBy(static version => version.Version, StringComparer.Ordinal).Select(version => ProfileJson.Parse(page.Host.Store.ReadVersion(Id, version)!).Name)];

	private static async Task ApplyAsync(EditorPage page, string name)
	{
		await page.FillAsync("#pf-name", name);
		await page.ClickAsync("#apply");
		await page.UntilAsync(() => page.Text("#apply") == "Applied" && Kept(page) is [.., var last] && last == name && Rows(page).Length == Kept(page).Length + 1);
	}

	private static async Task SelectAsync(EditorPage page, int row)
	{
		await page.ClickAsync(page.All(".pf-version")[row]);
		await page.UntilAsync(() => On(page) is [var on] && on == row);
	}

	[Fact]
	public async Task WithoutVersions_ThereIsOnlyNow()
	{
		await using var page = await OpenAsync(isRunning: false);

		Assert.Equal(["Now"], Rows(page));
		Assert.False(page.Has("#pf-back"));
		await page.UntilAsync(() => page.Has("#pf-none"));

		// Without a width for each column, the CSS lays out none of them.
		Assert.Contains("--m4:0px", page.One(".pf-scroll")["style"], StringComparison.Ordinal);

		await page.FocusAsync("#pf-versions");
		await page.PressAsync("ArrowDown");
		Assert.Equal([0], On(page));
		Assert.StartsWith("No version to compare with yet.", page.Text("#version-none"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TypingAName_IsOneChange_AndApplyKeepsAVersion()
	{
		await using var page = await OpenAsync();

		await page.FocusAsync("#pf-name");
		await page.TypeAsync("s name");
		Assert.Equal("Firsts name", Name(page));
		Assert.Equal("Apply 1", page.Text("#apply"));
		Assert.Equal("Now | 1 not applied", Rows(page)[0]);

		await page.ClickAsync("#apply");
		await page.UntilAsync(() => Kept(page) is [.., "Firsts name"]);
		Assert.Contains("First", Kept(page));
		await page.UntilAsync(() => Rows(page)[0] == "Now" && Rows(page).Length == Kept(page).Length + 1);
		Assert.StartsWith("Applied, | name | ", Rows(page)[1], StringComparison.Ordinal);
		Assert.Contains("runs now", Rows(page)[1], StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheArrows_GoAroundTheVersions()
	{
		await using var page = await OpenAsync("Second", "Third");
		var count = Rows(page).Length;
		await SelectAsync(page, 0);

		for (var row = 1; row <= count; row++)
		{
			await page.PressAsync("ArrowDown");
			Assert.Equal([row % count], On(page));
		}

		await page.PressAsync("ArrowUp");
		Assert.Equal([count - 1], On(page));
		await page.PressAsync("Tab");
		Assert.NotEqual("pf-versions", page.FocusedId);
	}

	[Fact]
	public async Task GoingBack_WaitsForApply_AndCanBeUndone()
	{
		await using var page = await OpenAsync("Second", "Third");
		await SelectAsync(page, Rows(page).Length - 1);
		await page.UntilAsync(() => page.Has("#pf-back") && !page.One("#pf-back").IsDisabled);

		await page.ClickAsync("#pf-back");
		await page.UntilAsync(() => Name(page) == "First" && page.One("#pf-back").IsDisabled);
		Assert.Equal("Now | 1 not applied", Rows(page)[0]);
		Assert.Equal("pf-versions", page.FocusedId);
		Assert.Equal("Third", page.Host.Stored(Id).Name);

		await SelectAsync(page, 0);
		Assert.False(page.Has("#pf-back"));
		await page.ClickAsync("#undo");
		Assert.Equal(("Third", "Now"), (Name(page), Rows(page)[0]));
		await page.ClickAsync("#redo");
		Assert.Equal("First", Name(page));

		await page.ClickAsync("#apply");
		await page.UntilAsync(() => page.Host.Stored(Id).Name == "First");
		Assert.Equal(Id, page.Host.Stored(Id).Id);
	}

	[Fact]
	public async Task CtrlZ_InTheNameField_IsTheUndoOfTheProfile()
	{
		await using var page = await OpenAsync();
		await page.FocusAsync("#pf-name");
		await page.TypeAsync("x");
		Assert.Equal("Firstx", Name(page));

		await page.PressAsync("Ctrl+z");

		Assert.Equal(("First", "Applied"), (Name(page), page.Text("#apply")));
	}

	[Fact]
	public async Task StoppedAndStartedHere_ItHasNoApplyMeanwhile()
	{
		await using var page = await OpenAsync();
		Assert.True(page.Has("#apply"));

		await page.ClickAsync("#pf-run");
		await page.UntilAsync(() => !page.Has("#apply"));
		Assert.Equal("Start now", page.Text("#pf-run"));

		await page.ClickAsync("#pf-run");
		await page.UntilAsync(() => page.Has("#apply"));
		Assert.Equal(("Stop", "Applied"), (page.Text("#pf-run"), page.Text("#apply")));
	}

	[Fact]
	public async Task AFileChangedByHand_IsShownAtOnce_AndKeptBeforeTheNextApply()
	{
		await using var page = await OpenAsync();

		page.Host.ChangeFile(_First with { Name = "By hand" });
		await page.UntilAsync(() => Name(page) == "By hand");

		await ApplyAsync(page, "Fifth");
		Assert.True(Kept(page) is [.., "By hand", "Fifth"]);
	}

	[Fact]
	public async Task AVersionThatCanNotBeRead_IsListed_AndSaysSo()
	{
		var host = new EditorHost(_First).WithVersion("20260102-030405-006", _First);
		var folder = Path.Combine(host.Folder, "versions", Id);
		File.WriteAllText(Path.Combine(folder, "20250102-030405-006.json"), "{");
		File.WriteAllText(Path.Combine(folder, "notes.json"), "{}");
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => Rows(page).Length == 3);

		await SelectAsync(page, 2);

		await page.UntilAsync(() => page.Has("#ver-error"));
		Assert.Equal("This version can’t be read.", page.Text("#ver-error"));
		Assert.True(page.One("#pf-back").IsDisabled);
	}

	[Fact]
	public async Task AnotherProfile_HasItsOwnVersions()
	{
		await using var page = await OpenAsync("Second");

		await page.OpenProfileAsync("Other");

		await page.UntilAsync(() => page.Has("#pf-none"));
		Assert.Equal(["Now"], Rows(page));
	}
}
