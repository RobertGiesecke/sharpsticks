using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>
/// Two windows with the same profile: they stay in step, and edits that contradict each other end in a branch. For the field that
/// both change see <see cref="ContestedPageTests"/>.
/// </summary>
public sealed class TwoWindowsPageTests
{
	private const string Id = "flight";
	private const string Default = "Default";

	private static Task<TwoWindows> OpenAsync(bool isRunning = false) => TwoWindows.OpenAsync(new(Flight, Change("Other")) { IsRunning = isRunning });

	private static string Notes(EditorPage page) => string.Join(" | ", page.All(".toast[data-about=change] .toast-text").Select(static note => note.Text));
	private static string Name(EditorPage page) => page.Text("#profile");
	private static string Branch(EditorPage page) => page.Text("#branch");
	private static string Scale(EditorPage page) => page.One("#p-scale").Value;
	private static string? Apply(EditorPage page) => page.Has("#apply") ? page.Text("#apply") : null;
	private static bool HasBranches(EditorPage page) => !page.Host.Store.Branches(Id).HasOnlyMain;
	private static double? Stored(EditorPage page, string route) => ((AxisRouteDto)page.Host.Stored(Id).Routes!.Value.Single(other => other.Id == route)).Scale;

	private static async Task ShowAsync(EditorPage page, string route)
	{
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync($"main [data-route={route}]");
	}

	private static async Task ScaleAsync(EditorPage page, string route, string scale)
	{
		await ShowAsync(page, route);
		await page.EnterAsync("#p-scale", scale);
	}

	/// <summary>Both change the same value at the same time. The second one gets a branch.</summary>
	private static async Task ContradictAsync(TwoWindows windows)
	{
		var (here, there) = windows;
		await windows.DoAsync(static page => ShowAsync(page, "roll"));
		await there.EnterAsync("#p-scale", "0.41");
		await here.EnterAsync("#p-scale", "0.42");
		await here.UntilAsync(() => HasBranches(here) || Stored(here, "roll") is not null);
		await windows.UntilAsync(() => here.Has("#conflict-bar") || there.Has("#conflict-bar"));
	}

	[Fact]
	public async Task AnEdit_ShowsInTheOtherWindow_WhichCanUndoIt()
	{
		await using var windows = await OpenAsync();
		var (here, there) = windows;
		await windows.UntilAsync(() => here.Has("#others") && there.Has("#others"));
		await windows.DoAsync(static page => ShowAsync(page, "roll"));
		var before = Scale(here);

		await here.EnterAsync("#p-scale", "0.5");
		await windows.UntilAsync(() => Scale(there) == "0.5");
		Assert.Equal("", Notes(there));
		Assert.Contains("another window", there.One("#undo")["title"], StringComparison.Ordinal);
		await there.ClickAsync("#undo");
		await windows.UntilAsync(() => Scale(here) == before);
		await there.ClickAsync("#redo");
		await windows.UntilAsync(() => Scale(here) == "0.5");
		Assert.False(HasBranches(here));
	}

	[Fact]
	public async Task ApplyRenameAndStop_AreNoticedInTheOther()
	{
		await using var windows = await OpenAsync(isRunning: true);
		var (here, there) = windows;
		await ScaleAsync(here, "roll", "0.5");
		await windows.UntilAsync(() => Apply(there) == "Apply 1");
		await here.ClickAsync("#apply");
		await windows.UntilAsync(() => Apply(there) == "Applied");
		Assert.Contains("Applied in another window", Notes(there), StringComparison.Ordinal);

		await here.ClickAsync("#tab-profile");
		await here.FillAsync("#pf-name", "New name");
		await windows.UntilAsync(() => Name(there) == "New name");
		Assert.Contains("renamed", Notes(there), StringComparison.Ordinal);
		Assert.True(there.One("#tab-routes").HasClass("on"));

		// Without a run nothing waits. That the app then stores what was held back, EditorSavingTests checks.
		await here.UntilAsync(() => here.Host.Store.ReadDraft(Id, BranchList.MainId) is not null);
		await here.ClickAsync("#run");
		await windows.UntilAsync(() => here.Text("#run") == "Start" && there.Text("#run") == "Start" && Apply(here) is null && Apply(there) is null);
		Assert.False(here.Has("#draft-question") || there.Has("#draft-question"));
	}

	[Fact]
	public async Task EditsOfDifferentRoutes_GoTogether()
	{
		await using var windows = await OpenAsync();
		var (here, there) = windows;
		await ShowAsync(here, "roll");
		await ShowAsync(there, "pitch");

		await here.EnterAsync("#p-scale", "0.6");
		await there.EnterAsync("#p-scale", "0.7");

		await windows.UntilAsync(() => (Stored(here, "roll"), Stored(here, "pitch")) == (0.6, 0.7));
		await ShowAsync(here, "pitch");
		await ShowAsync(there, "roll");
		await windows.UntilAsync(() => (Scale(here), Scale(there)) == ("0.7", "0.6"));
		Assert.False(HasBranches(here));
	}

	[Fact]
	public async Task EditsThatContradict_MakeOneBranch_AndItsEditsStayThereUntilTheyAreGivenUp()
	{
		await using var windows = await OpenAsync();
		await ContradictAsync(windows);
		var (mine, other) = windows.Here.Has("#conflict-bar") ? windows : new TwoWindows(windows.There, windows.Here);
		Assert.False(other.Has("#conflict-bar"));
		Assert.StartsWith("From another window", Branch(mine), StringComparison.Ordinal);
		Assert.Equal(Default, Branch(other));
		Assert.NotEqual(Scale(mine), Scale(other));
		Assert.Equal(Scale(other), FormattableString.Invariant($"{Stored(other, "roll")}"));
		Assert.Equal("Run this branch", Apply(mine));
		Assert.Equal("", Notes(other));

		await ScaleAsync(mine, "pitch", "0.8");
		await windows.PassAsync(1500);
		Assert.Null(Stored(mine, "pitch"));

		// Theirs for the one that both have changed, and the rest goes along.
		await mine.ClickAsync("#conflict-show");
		await mine.ClickAsync("#conflict-0");
		await windows.UntilAsync(() => Branch(mine) == Default && !mine.Has("#conflict-bar") && Stored(mine, "pitch") == 0.8);
		await ShowAsync(mine, "roll");
		Assert.Equal(Scale(other), Scale(mine));
		await windows.UntilAsync(() => !HasBranches(mine));
	}

	[Fact]
	public async Task Undo_TakesTheOtherOnesValue_AndTheBranchIsGone()
	{
		await using var windows = await OpenAsync();
		await ContradictAsync(windows);
		var (mine, other) = windows.Here.Has("#conflict-bar") ? windows : new TwoWindows(windows.There, windows.Here);

		await mine.ClickAsync("#undo");

		await windows.UntilAsync(() => Branch(mine) == Default && Scale(mine) == Scale(other) && !HasBranches(mine));
	}

	[Fact]
	public async Task TheBranchOfAConflict_CanBeKept_RenamedAndMerged()
	{
		await using var windows = await OpenAsync();
		await ContradictAsync(windows);
		var (mine, other) = windows.Here.Has("#conflict-bar") ? windows : new TwoWindows(windows.There, windows.Here);
		var (kept, theirs) = (Scale(mine), Scale(other));
		await windows.PassAsync(1500);
		await mine.ReloadAsync();
		await windows.UntilAsync(() => Branch(mine).StartsWith("From another window", StringComparison.Ordinal));
		await ShowAsync(mine, "roll");
		Assert.Equal(kept, Scale(mine));

		await ChooseAsync(mine, "Rename");
		await mine.FillAsync("#branch-input", "Mine");
		await mine.PressAsync("Enter");
		await windows.UntilAsync(() => Branch(mine) == "Mine");
		await other.ClickAsync("#branch");
		await windows.UntilAsync(() => other.All("#branch-dialog .row").Any(static row => row.Text.StartsWith("Mine", StringComparison.Ordinal)));
		await other.ClickAsync(other.All("#branch-dialog .row").First(static row => row.Text.StartsWith("Merge from", StringComparison.Ordinal)));
		await windows.UntilAsync(() => other.Has("#take-0"));
		Assert.Contains("Also changed here", other.Text("aside"), StringComparison.Ordinal);
		await other.ClickAsync("#take-0");
		await ShowAsync(other, "roll");
		Assert.Equal(kept, Scale(other));
		await other.ClickAsync("#undo");
		Assert.Equal(theirs, Scale(other));

		static async Task ChooseAsync(EditorPage page, string start)
		{
			await page.ClickAsync("#branch");
			await page.ClickAsync(page.All("#branch-dialog .row").First(row => row.Text.StartsWith(start, StringComparison.Ordinal)));
		}
	}

	[Fact]
	public async Task RunningAnotherBranch_AsksFirst_AndTheOtherWindowHearsOfIt()
	{
		await using var windows = await OpenAsync(isRunning: true);
		var (here, there) = windows;
		await here.ClickAsync("#branch");
		await here.PressAsync("ArrowDown", "Enter");
		await here.TypeAsync("Try");
		await here.PressAsync("Enter");
		await windows.UntilAsync(() => Branch(here) == "Try");
		Assert.Equal("Run this branch", Apply(here));

		await here.ClickAsync("#apply");
		Assert.Contains("Run “Try” instead of “Default”?", here.Text("#run-branch"), StringComparison.Ordinal);
		await here.PressAsync("Escape");
		Assert.False(here.Has("#run-branch"));
		Assert.Equal("Run this branch", Apply(here));
		await here.ClickAsync("#apply");
		await here.ClickAsync("#run-branch-yes");

		await windows.UntilAsync(() => Apply(here) == "Applied");
		Assert.NotEqual(BranchList.MainId, here.Host.Store.Branches(Id).Open);
		await windows.UntilAsync(() => Notes(there).Contains("another branch", StringComparison.Ordinal));
		Assert.Equal((Default, "Run this branch"), (Branch(there), Apply(there)));
	}

	[Fact]
	public async Task AFileChangedByHand_IsShownInBoth_AndWithEditsItAsksInBoth()
	{
		await using var windows = await OpenAsync(isRunning: true);
		var (here, there) = windows;
		here.Host.ChangeFile(Flight with { Name = "By hand" });
		await windows.UntilAsync(() => Name(here) == "By hand" && Name(there) == "By hand");
		await windows.DoAsync(static page =>
		{
			Assert.Contains("outside", Notes(page), StringComparison.Ordinal);
			return Task.CompletedTask;
		});

		await here.ClickAsync("#tab-profile");
		await here.EnterAsync("#pf-name", "Mine");
		await windows.UntilAsync(() => here.Host.Store.ReadDraft(Id, BranchList.MainId) is not null && Name(there) == "Mine");
		here.Host.ChangeFile(Flight with { Name = "By hand 2" });
		await windows.UntilAsync(() => here.Has("#draft-question") && there.Has("#draft-question"));

		await here.ClickAsync("#draft-discard");
		await windows.UntilAsync(() => !here.Has("#draft-question") && !there.Has("#draft-question") && Name(here) == "By hand 2" && Name(there) == "By hand 2");
		await windows.DoAsync(static page => page.ClickAsync("#tab-profile"));
		await windows.UntilAsync(() => Kept(here) && Kept(there));

		static bool Kept(EditorPage page) => page.All(".pf-version").Count(static row => row.Text.Contains("Edits from ", StringComparison.Ordinal)) == 1;
	}

	[Fact]
	public async Task WhatIsGone_IsNotShownAnymore()
	{
		await using var windows = await OpenAsync();
		var (here, there) = windows;
		await ShowAsync(here, "roll");
		here.Host.ChangeFile(Flight with { Routes = [..Flight.Routes!.Value.Where(static route => route.Id != "roll")] });
		await windows.UntilAsync(() => !here.Has("[data-route=roll]") && !there.Has("[data-route=roll]"));
		// Its neighbor is selected then.
		Assert.False(here.Has("#no-route"));
		Assert.True(here.Has("main [data-route].on"));

		await here.ClickAsync("#profile");
		await here.FillAsync("#picker-input", "Brand new");
		await here.ClickAsync(here.All("#picker-list .row").First(static row => row.Text.Contains("New profile", StringComparison.Ordinal)));
		await windows.UntilAsync(() => Name(here) == "Brand new");
		await there.ClickAsync("#profile");
		await windows.UntilAsync(() => there.Text("#picker-list").Contains("Brand new", StringComparison.Ordinal));
	}
}