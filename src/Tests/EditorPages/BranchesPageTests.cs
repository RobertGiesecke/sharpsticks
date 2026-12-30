using System.Collections.Immutable;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Branches of a profile: starting one, what each of them has, merging, and their versions.</summary>
public sealed class BranchesPageTests
{
	private const string Id = "branchy";
	private const string Try = "Try";

	private static readonly ProfileDocument _Start = Scaled(Change("Branchy"), zoom: 0.61, seesaw: 1);

	private static ProfileDocument Scaled(ProfileDocument document, double zoom, double seesaw) => document with
	{
		Routes = [..document.Routes!.Value.Select(route => route is AxisRouteDto { Id: "zoom" or "seesaw" } axis ? axis with { Scale = axis.Id == "zoom" ? zoom : seesaw } : route)],
	};

	private static string Json(double zoom, double seesaw) => ProfileJson.Write(Scaled(_Start, zoom, seesaw));

	/// <summary>Since the branch Try has started, it has another zoom and seesaw, and Default another zoom.</summary>
	private static EditorHost WithTry(bool isRunning = false)
	{
		var host = new EditorHost(_Start) { IsRunning = isRunning };
		host.Store.Write(Id, Json(0.61, 1));
		var branch = host.Store.CreateBranch(Id, BranchList.MainId, Try, Json(0.61, 1));
		host.Store.WriteBranch(Id, branch, Json(0.34, 0.81));
		host.Store.KeepVersion(Id, branch, Json(0.34, 0.81), "Kept there");
		// The one that is written last is the one that runs.
		host.Store.WriteBranch(Id, BranchList.MainId, Json(0.7, 1));
		return host;
	}

	private static async Task<EditorPage> OpenAsync(bool isRunning = false)
	{
		var page = await EditorPage.OpenAsync(WithTry(isRunning));
		Assert.Equal("Default", Shown(page));
		return page;
	}

	/// <summary>Try is selected in the list of versions, with what it has that isn't in Default.</summary>
	private static async Task<EditorPage> OpenMergeAsync(bool isRunning = false)
	{
		var page = await OpenAsync(isRunning);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has(".pf-branch"));
		await page.ClickAsync(".pf-branch");
		await page.UntilAsync(() => Changes(page).Length == 2);
		return page;
	}

	[Fact]
	public async Task AnotherBranch_IsExportedAsItIsThere()
	{
		await using var page = await OpenMergeAsync();
		var buttons = page.All(".ver-buttons .b").Select(static button => button.Text).ToList();
		Assert.Equal(buttons.IndexOf("Export as C#…") - 1, buttons.IndexOf("Export profile…"));

		await page.ClickAsync("#ver-export");

		var (name, content) = Assert.Single(page.Downloads);
		Assert.Equal(("Branchy.sharpsticks.json", 0.34), (name, Zoom(ProfileJson.Parse(ProfileExport.Read(content).Text))));
		Assert.Equal("Default", Shown(page));
	}

	private static string Shown(EditorPage page) => page.Text("#branch");
	private static string[] Choices(EditorPage page) => [..page.All("#branch-dialog .row").Select(static row => row.Text)];
	private static string[] Changes(EditorPage page) => [..page.All(".ver-change").Select(static change => change.Parts)];
	private static string Summary(EditorPage page) => page.Text("#br-summary");
	private static bool CanTake(EditorPage page) => page.Has("[id^=take-]");
	private static string[] Compare(EditorPage page) => [..page.All("#br-compare option").Select(static option => option.Text)];
	private static PageElement Version(EditorPage page, string text) => page.All(".pf-version").First(row => row.Text.Contains(text, StringComparison.Ordinal));
	private static bool HasVersion(EditorPage page, string text) => page.All(".pf-version").Any(row => row.Text.Contains(text, StringComparison.Ordinal));

	private static double Zoom(ProfileDocument document) => document.Routes!.Value.OfType<AxisRouteDto>().Single(static route => route.Id == "zoom").Scale ?? 1;

	private static async Task ChooseAsync(EditorPage page, string start)
	{
		await page.ClickAsync("#branch");
		await page.ClickAsync(page.All("#branch-dialog .row").First(row => row.Text.StartsWith(start, StringComparison.Ordinal)));
	}

	private static async Task SwitchAsync(EditorPage page, string branch)
	{
		await ChooseAsync(page, branch);
		await page.UntilAsync(() => Shown(page) == branch);
	}

	private static async Task<string> ScaleAsync(EditorPage page, string route)
	{
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync($"main [data-route={route}]");
		return page.One("#p-scale").Value;
	}

	private static async Task ScaleAsync(EditorPage page, string route, string value)
	{
		await ScaleAsync(page, route);
		await page.EnterAsync("#p-scale", value);
	}

	private static async Task SearchAsync(EditorPage page, string text)
	{
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync(text);
		await page.PressAsync("Enter");
	}

	private static async Task SelectAsync(EditorPage page, string version)
	{
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => HasVersion(page, version));
		await page.ClickAsync(Version(page, version));
	}

	[Fact]
	public async Task WithOneBranch_OnlyANewOneIsOffered()
	{
		await using var page = await EditorPage.OpenAsync(_Start);
		Assert.Equal("Default", Shown(page));

		await page.ClickAsync("#branch");

		Assert.Equal(2, Choices(page).Length);
		Assert.StartsWith("New branch…", Choices(page)[1], StringComparison.Ordinal);
	}

	[Fact]
	public async Task ANewBranch_StartsAsTheProfileIsNow_AndIsShown()
	{
		await using var page = await EditorPage.OpenAsync(_Start);
		await page.ClickAsync("#branch");
		await page.PressAsync("ArrowDown", "Enter");

		Assert.Equal(("branch-input", "Branch 2"), (page.FocusedId, page.One("#branch-input").Value));
		Assert.True(page.IsSelected("#branch-input"));
		Assert.Contains("stay on “Default” until you click “Run this branch”", page.Text("#branch-note"), StringComparison.Ordinal);

		await page.TypeAsync(Try);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Shown(page) == Try);

		Assert.True(page.One("#undo").IsDisabled);
		Assert.Contains("Run this branch", page.Text("#apply"), StringComparison.Ordinal);
		Assert.Equal("0.61", await ScaleAsync(page, "zoom"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task AnEditOnABranch_StaysThere_AndLeavesTheFileOfTheProfileAlone(bool isRunning)
	{
		await using var page = await OpenAsync(isRunning);
		var file = page.Host.Store.Read(Id);
		var branch = page.Host.Store.Branches(Id).Branches.Single(static branch => branch.Name == Try).Id;
		await SwitchAsync(page, Try);
		Assert.Contains("Default", page.Text("#run-state"), StringComparison.Ordinal);

		await ScaleAsync(page, "zoom", "0.33");
		await page.UntilAsync(() => page.Host.Store.ReadDraft(Id, branch)?.Contains("0.33", StringComparison.Ordinal) == true
			|| Zoom(ProfileJson.Parse(page.Host.Store.ReadBranch(Id, branch)!)) == 0.33);

		Assert.Equal(file, page.Host.Store.Read(Id));
		await SwitchAsync(page, "Default");
		Assert.Equal("0.7", await ScaleAsync(page, "zoom"));
		await SwitchAsync(page, Try);
		Assert.Equal("0.33", await ScaleAsync(page, "zoom"));
	}

	[Fact]
	public async Task AMerge_ListsWhatIsNotHere_AndMarksWhatWasChangedOnBoth()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#branch");
		Assert.Contains(Choices(page), static text => text.StartsWith("Merge from “Try”…", StringComparison.Ordinal));
		Assert.DoesNotContain(Choices(page), static text => text.StartsWith("Merge into", StringComparison.Ordinal));
		await page.PressAsync("Escape");

		await ChooseAsync(page, "Merge from");
		await page.UntilAsync(() => Changes(page).Length == 2);

		Assert.Equal("2 changes not in “Default”, 1 to decide", Summary(page));
		var both = Assert.Single(Changes(page), static change => change.Contains("Also changed here", StringComparison.Ordinal));
		Assert.Contains("Brake lever → Zoom, Main", both, StringComparison.Ordinal);
		Assert.Contains("0.61 | 0.34 | here 0.7", both, StringComparison.Ordinal);
		Assert.Contains(Changes(page), static change => change.Contains("Seesaw → Seesaw, Main", StringComparison.Ordinal));
		Assert.Contains("branch", page.Address, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AMerge_SaysWhatWasRemovedHere_AndBringsItBack()
	{
		var host = WithTry();
		var ours = Scaled(_Start, 0.61, 1);
		host.Store.WriteBranch(Id, BranchList.MainId, ProfileJson.Write(ours with { Routes = ours.Routes!.Value.RemoveAll(static route => route.Id == "zoom") }));
		await using var page = await EditorPage.OpenAsync(host);
		await ChooseAsync(page, "Merge from");
		await page.UntilAsync(() => Changes(page).Length == 2);

		Assert.Equal("2 changes not in “Default”, 1 to decide", Summary(page));
		// What was done with it there, and not all of it as if it were new.
		var gone = Assert.Single(Changes(page), static change => change.Contains("Removed here", StringComparison.Ordinal));
		Assert.StartsWith("~", gone, StringComparison.Ordinal);
		Assert.Contains("0.61 | 0.34", gone, StringComparison.Ordinal);
		Assert.DoesNotContain(Changes(page), static change => change.Contains("Also changed here", StringComparison.Ordinal));

		await page.ClickAsync(page.All(".ver-change").First(static change => change.Text.Contains("Removed here", StringComparison.Ordinal)).One("[id^=take-]"));
		await page.UntilAsync(() => Changes(page).Length == 1);
		Assert.Equal("0.34", await ScaleAsync(page, "zoom"));
	}

	[Fact]
	public async Task TheListOfVersions_SaysWhatABranchHas()
	{
		await using var page = await OpenMergeAsync(isRunning: true);

		await page.UntilAsync(() => page.Text(".pf-branch").Contains("2 not in Default", StringComparison.Ordinal));

		Assert.Contains("Try branch", page.Text(".pf-branch"), StringComparison.Ordinal);
		Assert.Contains("started today, ", page.Text(".pf-branch"), StringComparison.Ordinal);
		Assert.StartsWith("Now on Default", page.Text("#pf-version-now"), StringComparison.Ordinal);
		Assert.StartsWith("Where it branched off, ", Compare(page)[0], StringComparison.Ordinal);
		Assert.Equal("Where it branched off", page.Text("#ver-with"));
		Assert.Equal("Now", Compare(page)[1]);
		Assert.Equal(2 + page.All(".pf-version:not(.pf-branch):not(#pf-version-now)").Count, Compare(page).Length);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task DevicesFromAnotherPlace_AreTakenOverInOneStep(bool isFollowing)
	{
		var alone = Change("Branchy") with { Devices = LibraryPages.Library };
		var following = LibraryPages.Following("""{ "left": {}, "right": {}, "pedals": {} }""", "Branchy");
		var (ours, theirs) = isFollowing ? (following, alone) : (alone, following);
		var host = new EditorHost(ours).WithLibrary(LibraryPages.Library.SetItem("left", LibraryPages.Library["left"] with { Name = "Desk stick" }));
		host.Store.WriteBranch(Id, host.Store.CreateBranch(Id, BranchList.MainId, Try, ProfileJson.Write(ours)), ProfileJson.Write(theirs));
		// The one that is written last is the one that runs.
		host.Store.WriteBranch(Id, BranchList.MainId, ProfileJson.Write(ours));
		await using var page = await EditorPage.OpenAsync(host);
		await ChooseAsync(page, "Merge from");
		await page.UntilAsync(() => Changes(page).Length == 3);
		Assert.All(Changes(page), change => Assert.Contains(isFollowing ? "Settings: | from the library | only in this profile" : "Settings: | only in this profile | from the library", change, StringComparison.Ordinal));
		Assert.Equal("Take over all", page.Text("#take-all"));

		await page.ClickAsync("#take-all");
		await page.UntilAsync(() => page.Has("#ver-same"));
		await page.UntilAsync(() => FollowedDevices.Stored(host.Edited(Id)).Devices!["left"].From == (isFollowing ? DeviceOrigin.Profile : null) && host.Edited(Id).DeviceFile is not null);
		Assert.Equal(DeviceLibrary.FileName, host.Edited(Id).DeviceFile);
		// The library itself is as it was.
		Assert.Equal("Desk stick", host.Library["left"].Name);
		// No route reads anything else.
		Assert.False(page.Has(".toast[data-about=change]"));

		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => Changes(page).Length == 3);
		await page.UntilAsync(() => ProfileDiff.Compare(ours, host.Edited(Id)).IsEmpty);
	}

	[Theory]
	[InlineData("#take-all", 0, false)]
	[InlineData("right", 2, false)]
	[InlineData("#take-all", 0, true)]
	[InlineData("right", 2, true)]
	public async Task RoutesThatReadOtherwise_AreSaid_WhenADeviceComesFromElsewhere(string taken, int left, bool isFollowing)
	{
		var alone = Change("Branchy") with { Devices = LibraryPages.Library };
		var following = LibraryPages.Following("""{ "left": {}, "right": {}, "pedals": {} }""", "Branchy");
		var (ours, other) = isFollowing ? (following, alone) : (alone, following);
		// A route that is new here has never read anything else.
		var theirs = other with { Routes = other.Routes!.Value.AddRange(Change("New", more: AxisRoute("extra", "right", "z", "x", "gimbals")).Routes!.Value.Where(static route => route.Id == "extra")) };
		var host = new EditorHost(ours).WithLibrary(LibraryPages.LibraryWithRest);
		host.Store.WriteBranch(Id, host.Store.CreateBranch(Id, BranchList.MainId, Try, ProfileJson.Write(ours)), ProfileJson.Write(theirs));
		host.Store.WriteBranch(Id, BranchList.MainId, ProfileJson.Write(ours));
		await using var page = await EditorPage.OpenAsync(host);
		await ChooseAsync(page, "Merge from");
		await page.UntilAsync(() => Changes(page).Length == 4);

		await page.ClickAsync(taken == "#take-all" ? page.One(taken) : page.All(".ver-change").Single(static change => change.Text.Contains("Right stick", StringComparison.Ordinal) && change.Text.Contains("Settings: ", StringComparison.Ordinal)).One("[id^=take-]"));
		await page.UntilAsync(() => page.Has(".toast[data-about=change]"));
		Assert.Equal(LibraryPages.BehaveDifferently, page.Text(".toast[data-about=change] .toast-text"));
		await page.UntilAsync(() => Changes(page).Length == (left == 0 ? 0 : 3));

		await page.ClickAsync(".toast[data-about=change] .b");
		await page.UntilAsync(() => Changes(page).Length == 4);
		Assert.False(page.Has(".toast[data-about=change]"));
		await page.UntilAsync(() => ProfileDiff.Compare(ours, host.Edited(Id)).IsEmpty);
	}

	private static async Task<EditorPage> OpenMergeAsync(EditorHost host, ProfileDocument ours, ProfileDocument theirs)
	{
		host.Store.WriteBranch(Id, host.Store.CreateBranch(Id, BranchList.MainId, Try, ProfileJson.Write(ours)), ProfileJson.Write(theirs));
		// The one that is written last is the one that runs.
		host.Store.WriteBranch(Id, BranchList.MainId, ProfileJson.Write(ours));
		var page = await EditorPage.OpenAsync(host);
		await ChooseAsync(page, "Merge from");
		await page.UntilAsync(() => page.Has("#take-all"));
		return page;
	}

	[Theory]
	[InlineData(false, "z", true)]
	[InlineData(true, "z", true)]
	// No route reads this one.
	[InlineData(false, "slider2", false)]
	public async Task RoutesThatReadOtherwise_AreSaid_WhenADeviceRestsElsewhere(bool isLost, string axis, bool isSaid)
	{
		var without = Change("Branchy") with { Devices = LibraryPages.Library };
		var with = without with
		{
			Devices = LibraryPages.Library.SetItem("right", LibraryPages.Library["right"] with
			{
				Axes = (LibraryPages.Library["right"].Axes ?? ImmutableSortedDictionary<string, DeviceAxisDto>.Empty).SetItem(axis, new() { Name = "Lever", Neutral = new() { Kind = NeutralKind.Min } }),
			}),
		};
		var (ours, theirs) = isLost ? (with, without) : (without, with);
		var host = new EditorHost(ours);
		await using var page = await OpenMergeAsync(host, ours, theirs);

		await page.ClickAsync("#take-all");
		await page.UntilAsync(() => page.Has("#ver-same"));
		Assert.Equal(isSaid, page.Has(".toast[data-about=change]"));
		if (!isSaid)
		{
			return;
		}

		Assert.Equal(LibraryPages.BehaveDifferently, page.Text(".toast[data-about=change] .toast-text"));
		await page.ClickAsync(".toast[data-about=change] .b");
		await page.UntilAsync(() => ProfileDiff.Compare(ours, host.Edited(Id)).IsEmpty);
	}

	[Fact]
	public async Task ARouteThatNeedsAChoice_IsShown_WhenItsDeviceIsTakenOver()
	{
		var more = AxisRoute("scaled", "right", "z", "x", "gimbals", """, "scale": 0.5""");
		var ours = Change("Branchy", more: more) with { Devices = LibraryPages.Library };
		var theirs = LibraryPages.Following("""{ "left": {}, "right": {}, "pedals": {} }""", "Branchy") with { Routes = ours.Routes };
		var host = new EditorHost(ours).WithLibrary(LibraryPages.LibraryWithRest);
		await using var page = await OpenMergeAsync(host, ours, theirs);

		await page.ClickAsync("#take-all");
		await page.UntilAsync(() => page.Has(".toast[data-about=choices]"));
		Assert.False(page.Has(".toast[data-about=change]"));
		Assert.Contains("1 route on these axes has settings of its own.", page.Text(".toast[data-about=choices] .toast-text"), StringComparison.Ordinal);
		Assert.Equal(["Show them", "Undo"], page.All(".toast[data-about=choices] .b").Select(static button => button.Text));

		await page.ClickAsync(page.All(".toast[data-about=choices] .b")[1]);
		await page.UntilAsync(() => Changes(page).Length == 3);
		Assert.False(page.Has(".toast[data-about=choices]"));
		await page.UntilAsync(() => ProfileDiff.Compare(ours, host.Edited(Id)).IsEmpty);
	}

	[Fact]
	public async Task TakeOver_LeavesWhatIsToDecide_AndCanBeUndone()
	{
		await using var page = await OpenMergeAsync();
		Assert.Equal("Take over 1", page.Text("#take-all"));

		await page.ClickAsync("#take-all");
		await page.UntilAsync(() => Changes(page).Length == 1);
		Assert.Equal("1 change not in “Default”, 1 to decide", Summary(page));
		Assert.False(page.Has("#take-all"));
		Assert.True(page.Has("#keep-rest"));
		Assert.Equal("0.81", await ScaleAsync(page, "seesaw"));
		Assert.Equal("0.7", await ScaleAsync(page, "zoom"));

		await page.ClickAsync("#tab-profile");
		await page.ClickAsync("#take-0");
		await page.UntilAsync(() => page.Has("#ver-same"));
		Assert.Equal("Nothing left to take over into “Default”.", page.Text("#ver-same"));
		Assert.Equal("0.34", await ScaleAsync(page, "zoom"));

		await page.ClickAsync("#undo");
		Assert.Equal("0.7", await ScaleAsync(page, "zoom"));
	}

	[Fact]
	public async Task WhatWasMerged_IsNotOfferedAgain_WhenItIsChangedHereLater()
	{
		await using var page = await OpenMergeAsync();
		await page.ClickAsync("#take-all");
		await page.UntilAsync(() => Changes(page).Length == 1);
		await page.ClickAsync("#take-0");
		await page.UntilAsync(() => page.Has("#ver-same"));

		await ScaleAsync(page, "zoom", "0.5");
		await page.UntilAsync(() => Zoom(page.Host.Stored(Id)) == 0.5);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.All(".pf-version").Any(static row => row.Text.Contains("merged", StringComparison.Ordinal)));

		await page.ClickAsync(".pf-branch");
		await page.UntilAsync(() => page.Has("#ver-same"));
		Assert.Empty(Changes(page));
	}

	[Fact]
	public async Task KeepTheRest_TakesNothing_AndTheBranchHasNothingNew()
	{
		await using var page = await OpenMergeAsync();

		await SearchAsync(page, "keep the rest");
		await page.UntilAsync(() => page.Has("#ver-same"));

		await page.UntilAsync(() => page.Text(".pf-branch").Contains("nothing new", StringComparison.Ordinal));
		Assert.Equal("0.7", await ScaleAsync(page, "zoom"));
	}

	[Fact]
	public async Task MergeInto_ShowsTheOtherBranchWithTheChangesFromHere()
	{
		await using var page = await OpenAsync();
		await SwitchAsync(page, Try);

		await ChooseAsync(page, "Merge into “Default”…");

		await page.UntilAsync(() => Shown(page) == "Default" && Changes(page).Length == 2);
	}

	[Fact]
	public async Task ComparedWithNowOrAVersion_ThereIsNothingToTake()
	{
		await using var page = await OpenMergeAsync();
		Assert.True(CanTake(page));

		await page.ChooseAsync("#br-compare", "Now");
		await page.UntilAsync(() => !CanTake(page));
		Assert.Equal(2, Changes(page).Length);
		Assert.DoesNotContain(Changes(page), static change => change.Contains("Also changed here", StringComparison.Ordinal));

		await page.ChooseAsync("#br-compare", Compare(page)[2]);
		await page.UntilAsync(() => page.Has("#ver-same") || page.Has(".ver-change"));
		Assert.False(CanTake(page));

		await page.ChooseAsync("#br-compare", Compare(page)[0]);
		await page.UntilAsync(() => CanTake(page));
	}

	[Fact]
	public async Task F2_RenamesTheBranch()
	{
		await using var page = await OpenMergeAsync();
		await page.FocusAsync("#pf-versions");

		await page.PressAsync("F2");
		await page.TypeAsync("Second try");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Text(".pf-branch").StartsWith("Second try", StringComparison.Ordinal));
	}

	[Fact]
	public async Task TheNameOfTheShownBranch_IsWithNow_AlsoIfItIsTheOnlyOne()
	{
		await using var page = await EditorPage.OpenAsync(_Start);
		await page.ClickAsync("#tab-profile");
		Assert.Equal("Default", page.One("#br-name").Value);

		await page.FocusAsync("#pf-versions");
		await page.PressAsync("F2");
		Assert.Equal("br-name", page.FocusedId);
		Assert.True(page.IsSelected("#br-name"));
		await page.TypeAsync("Races");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => Shown(page) == "Races");
		Assert.Equal("Races", page.One("#br-name").Value);
		Assert.Equal("pf-versions", page.FocusedId);

		await page.ReloadAsync();
		Assert.Equal("Races", Shown(page));
	}

	[Fact]
	public async Task AVersionOfAnotherBranch_IsMarked_AndHasItsOwnDetails()
	{
		await using var page = await OpenAsync();

		await SelectAsync(page, "Kept there");
		await page.UntilAsync(() => page.Has("#br-version") && (page.Has("#ver-same") || page.Has(".ver-change")));

		Assert.True(Version(page, "Kept there").HasClass("pf-foreign"));
		Assert.Contains("Kept there", page.Text("#br-version"), StringComparison.Ordinal);
		Assert.StartsWith("Previous version, ", Compare(page)[0], StringComparison.Ordinal);
		Assert.StartsWith("Where it branched off, ", Compare(page)[1], StringComparison.Ordinal);
		Assert.Equal("Now", Compare(page)[2]);
		Assert.Equal("previous", page.One("#br-compare").Value);
		Assert.False(CanTake(page));

		await page.ChooseAsync("#br-compare", Compare(page)[1]);
		await page.UntilAsync(() => CanTake(page) && Changes(page).Length == 2);
	}

	[Fact]
	public async Task ABranch_CanStartFromAVersion_AlsoFromTheSearch()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "Kept there");
		await page.UntilAsync(() => !page.One("#ver-branch").IsDisabled);

		await SearchAsync(page, "start a new branch from this version");
		Assert.True(page.Has("#branch-input"));
		await page.PressAsync("Escape");

		await page.ClickAsync("#ver-branch");
		Assert.Contains("Kept there", page.Text("#branch-note"), StringComparison.Ordinal);
		await page.TypeAsync("Third");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Shown(page) == "Third");
		Assert.Equal("0.34", await ScaleAsync(page, "zoom"));
	}

	[Fact]
	public async Task AProfile_CanStartFromAVersion()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "Kept there");
		await page.UntilAsync(() => !page.One("#ver-profile").IsDisabled);

		await page.ClickAsync("#ver-profile");
		await page.FillAsync("#picker-text", "Out of it");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Text("#profile") == "Out of it");
		Assert.Equal("0.34", await ScaleAsync(page, "zoom"));
	}

	[Theory]
	[InlineData("new branch from now", "#branch-input")]
	[InlineData("merge changes from branch try", "#branch-details")]
	[InlineData("kept there", "#br-version")]
	public async Task TheSearch_KnowsBranchesAndVersions(string text, string opens)
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => HasVersion(page, "Kept there"));

		await SearchAsync(page, text);

		await page.UntilAsync(() => page.Has(opens));
	}

	[Fact]
	public async Task TheSearch_SwitchesToABranch()
	{
		await using var page = await OpenAsync();

		await SearchAsync(page, "switch to branch try");

		await page.UntilAsync(() => Shown(page) == Try);
	}

	[Fact]
	public async Task TheGraph_HasALaneForEachBranch_AndADotOnEachLine()
	{
		await using var page = await OpenMergeAsync();
		await page.UntilAsync(() => page.Has(".pf-graph"));

		var rows = page.All(".pf-version");
		Assert.All(rows, static row => Assert.Single(row.All(".pf-graph circle")));
		Assert.Equal(2, rows.Select(static row => row.One(".pf-graph circle")["cx"]).Distinct().Count());
		Assert.Single(rows.SelectMany(static row => row.All(".pf-graph path")), static path => path["d"]!.Contains('C'));
	}

	[Fact]
	public async Task DeletingABranch_AsksFirst()
	{
		await using var page = await OpenMergeAsync();

		await page.ClickAsync("#br-remove");
		Assert.StartsWith("Really delete it", page.Text("#br-remove-yes"), StringComparison.Ordinal);
		Assert.True(page.Has(".pf-branch"));

		await page.ClickAsync("#br-remove-yes");
		await page.UntilAsync(() => !page.Has(".pf-branch"));
		Assert.Equal("Default", Shown(page));
		Assert.True(page.Host.Store.Branches(Id).HasOnlyMain);
	}

	[Fact]
	public async Task ADoubleClickOnABranch_ShowsIt()
	{
		await using var page = await OpenMergeAsync();

		await page.DoubleClickAsync(".pf-branch");

		await page.UntilAsync(() => Shown(page) == Try);
	}

	[Fact]
	public async Task ANote_IsMarkedInTheList()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "Kept there");
		Assert.False(page.Has(".pf-note"));

		await page.ClickAsync("#ver-note");
		await page.TypeAsync("Before the new throttle");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Has(".pf-note"));
	}

	[Fact]
	public async Task AVersion_CanBeSavedFromTheListOfProfiles_AndDeleted()
	{
		await using var page = await OpenAsync();
		await ScaleAsync(page, "zoom", "0.51");
		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("[role=dialog] .row").Single(static row => row.Text.StartsWith("Save a version…", StringComparison.Ordinal)));
		await page.FillAsync("#picker-text", "From the picker");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.All(".pf-version.on").Any(static row => row.Text.Contains("From the picker", StringComparison.Ordinal)));

		await ScaleAsync(page, "zoom", "0.52");
		await SelectAsync(page, "From the picker");
		await page.UntilAsync(() => page.Has("#ver-delete"));
		await page.ClickAsync("#ver-delete");
		await page.UntilAsync(() => !HasVersion(page, "From the picker"));
	}

	[Fact]
	public async Task ANewBranch_HasTheVersionsFromBefore()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => HasVersion(page, "Applied"));
		var before = page.All(".pf-version:not(.pf-branch)").Count;

		await page.ClickAsync("#pf-branch");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Shown(page) == "Branch 2");

		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.All(".pf-version:not(.pf-branch)").Count >= before);
	}
}
