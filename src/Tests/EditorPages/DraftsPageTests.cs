using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Edits that aren't applied, or that have errors, are kept: across a reload, another profile, and a file that was changed meanwhile.</summary>
public sealed class DraftsPageTests
{
	private const string Id = "flight";

	private static async Task<EditorPage> OpenAsync(bool isRunning = true)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Flight, Change("Other")) { IsRunning = isRunning });
		await page.ClickAsync("#tab-profile");
		return page;
	}

	private static string? Draft(EditorPage page) => page.Host.Store.ReadDraft(Id, BranchList.MainId);
	private static bool HasDraft(EditorPage page, string name) => Draft(page)?.Contains($"\"name\": \"{name}\"", StringComparison.Ordinal) == true;
	private static string Name(EditorPage page) => page.Text("#profile");
	private static string? Apply(EditorPage page) => page.Has("#apply") ? page.Text("#apply") : null;

	private static async Task RenameAsync(EditorPage page, string name)
	{
		await page.EnterAsync("#pf-name", name);
		await page.UntilAsync(() => HasDraft(page, name));
	}

	[Fact]
	public async Task AnEditThatWaits_IsThereAfterAReload_WithItsUndo()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#tab-routes");
		await page.PassAsync(1500);
		Assert.Null(Draft(page));
		await page.ClickAsync("#tab-profile");
		await page.FillAsync("#pf-name", "Edited");
		Assert.Null(Draft(page));
		await page.UntilAsync(() => HasDraft(page, "Edited"));
		Assert.Equal("Flight", page.Host.Stored(Id).Name);

		await page.ReloadAsync();
		Assert.Equal(("Edited", "Apply 1", true), (Name(page), Apply(page), page.One("#tab-profile").HasClass("on")));
		Assert.Contains("1 not applied", page.Text("main"), StringComparison.Ordinal);
		await page.ClickAsync("#undo");
		Assert.Equal(("Flight", "Applied", true), (Name(page), Apply(page), page.One("#undo").IsDisabled));
		await page.ClickAsync("#redo");
		Assert.Equal("Edited", Name(page));

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Draft(page) is null);
		await page.ReloadAsync();
		Assert.Equal(("Flight", "Applied", true), (Name(page), Apply(page), page.One("#undo").IsDisabled));
	}

	[Fact]
	public async Task Apply_LeavesNoDraft_AlsoRightAfterTyping()
	{
		await using var page = await OpenAsync();
		await page.FillAsync("#pf-name", "Quick");
		await page.ClickAsync("#apply");
		await page.UntilAsync(() => page.Host.Stored(Id).Name == "Quick" && Apply(page) == "Applied");
		await page.PassAsync(2000);
		Assert.Null(Draft(page));

		await RenameAsync(page, "Next");
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Draft(page) is null && Apply(page) == "Applied");
	}

	[Theory]
	[InlineData("F5")]
	[InlineData("Ctrl+r")]
	public async Task AReloadRightAfterTyping_LosesNothing(string key)
	{
		await using var page = await OpenAsync();
		await page.FillAsync("#pf-name", "Typed");

		await page.PressAsync(key);
		await page.ReloadAsync();

		Assert.Equal("Typed", Name(page));
	}

	[Fact]
	public async Task AnotherProfile_AndBack_KeepsTheEdit()
	{
		await using var page = await OpenAsync();
		await page.FillAsync("#pf-name", "Switched");

		await page.OpenProfileAsync("Other");
		await page.UntilAsync(() => HasDraft(page, "Switched"));
		// The list has the name that is applied.
		await page.ClickAsync("#profile");
		await page.FillAsync("#picker-input", "Flight");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => (Name(page), Apply(page)) == ("Switched", "Apply 1"));
	}

	/// <summary>The file was changed while the page was closed, so the edits are of an older state.</summary>
	[Fact]
	public async Task EditsOfAnOlderState_AreAskedAbout_AndCanBeKept()
	{
		await using var page = await OpenAsync();
		await RenameAsync(page, "Mine");
		var draft = Draft(page);
		page.Host.ChangeFile(Flight with { Name = "By hand" });
		await page.ReloadAsync();
		await page.UntilAsync(() => page.Has("#draft-question"));
		Assert.Equal(("By hand", "draft-keep"), (Name(page), page.FocusedId));

		await page.PressAsync("Ctrl+k");
		Assert.False(page.Has("#search"));
		foreach (var (key, focused) in new[] { ("Tab", "draft-discard"), ("Tab", "draft-keep"), ("Shift+Tab", "draft-discard"), ("ArrowUp", "draft-keep") })
		{
			await page.PressAsync(key);
			Assert.Equal(focused, page.FocusedId);
		}

		await page.PassAsync(1500);
		Assert.Equal(draft, Draft(page));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => !page.Has("#draft-question") && Name(page) == "Mine" && Apply(page) == "Apply 1");
		await page.ClickAsync("#undo");
		Assert.Equal("By hand", Name(page));
		await page.ClickAsync("#redo");
		await page.UntilAsync(() => HasDraft(page, "Mine") && Draft(page) != draft);
		await page.ReloadAsync();
		Assert.False(page.Has("#draft-question"));
		Assert.Equal("Mine", Name(page));
	}

	[Fact]
	public async Task EditsOfAnOlderState_ThatAreDiscarded_AreKeptAsAVersion()
	{
		await using var page = await OpenAsync();
		await RenameAsync(page, "Mine");
		page.Host.ChangeFile(Flight with { Name = "By hand" });
		await page.ReloadAsync();
		await page.UntilAsync(() => page.Has("#draft-question"));
		var kept = page.Text("#draft-discard").Split('“')[1].Split('”')[0];
		Assert.StartsWith("Edits from ", kept, StringComparison.Ordinal);

		await page.ClickAsync("#draft-discard");
		await page.UntilAsync(() => !page.Has("#draft-question") && Name(page) == "By hand" && Apply(page) == "Applied" && Draft(page) is null);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.All(".pf-version").Any(row => row.Text.Contains(kept, StringComparison.Ordinal)));
		Assert.Contains(page.Host.Store.Versions(Id), version => ProfileJson.Parse(page.Host.Store.ReadVersion(Id, version)!).Name == "Mine");
	}

	/// <summary>While nothing runs an edit is the profile at once. One with an error can't be, so the last valid state stays.</summary>
	[Fact]
	public async Task AnEditWithAnError_IsNotTheProfile_AndTheHeaderAndTheListSayIt()
	{
		await using var page = await OpenAsync(isRunning: false);
		Assert.Null(Apply(page));
		await page.EnterAsync("#pf-name", "Edited");
		await page.UntilAsync(() => page.Host.Stored(Id).Name == "Edited");
		Assert.Null(Draft(page));
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => page.Host.Stored(Id).Name == "Flight");
		await page.ReloadAsync();
		Assert.True(page.One("#undo").IsDisabled);

		// A profile of a file with an error can't start.
		page.Host.ChangeFile(Flight with { Routes = [..Flight.Routes!.Value, new UnsupportedRouteDto { Id = "broken", Layer = LayerDto.MainId, Description = "gone" }] });
		await page.UntilAsync(() => page.Has("#to-fix"));
		Assert.False(page.Has("#unsaved"));
		page.Host.ChangeFile(Flight);
		await page.UntilAsync(() => !page.Has("#to-fix"));

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => page.Has("#to-fix") && Draft(page) is not null);
		Assert.Equal("1 to fix", page.Text("#to-fix"));
		Assert.Equal("Not saved to the profile: 1 to fix. Start runs the last valid state. Click for the list.", page.One("#to-fix")["title"]);
		await page.ClickAsync("#to-fix");
		Assert.Equal("Not saved to the profile: 1 to fix. Start runs the last valid state.", page.Text("#problems-note"));
		await page.ClickAsync("#tab-profile");
		Assert.StartsWith("Now | 1 to fix", page.One(".pf-version").Parts, StringComparison.Ordinal);
		Assert.DoesNotContain(page.Host.Stored(Id).Routes!.Value, static route => route.Id == "broken");

		await page.ClickAsync("#redo");
		await page.UntilAsync(() => !page.Has("#to-fix") && Draft(page) is null);
	}
}