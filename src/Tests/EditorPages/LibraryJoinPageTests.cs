using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.LibraryPages;
using static SharpSticks.Tests.JoinedLibraryTests;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A folder with two device libraries in the editor, and the way to one. What the app does is in <see cref="JoinedLibraryTests"/>.</summary>
public sealed class LibraryJoinPageTests
{
	/// <param name="rests">The library knows where an axis rests, and the other one doesn't.</param>
	private static async Task<EditorPage> OpenAsync(bool isRunning = false, string first = "Racing", bool rests = false, ProfileDocument? racing = null)
	{
		racing ??= Racing;
		var right = KeptOnes["right"];
		var kept = rests ? KeptOnes : KeptOnes.SetItem("right", right with { Axes = right.Axes!.SetItem("z", right.Axes["z"] with { Neutral = null }) });
		var host = new EditorHost(first == "Racing" ? [racing, Follower("Flight"), Follower("Training")] : [Follower("Flight"), Follower("Training"), racing]) { IsRunning = isRunning };
		File.WriteAllText(Path.Combine(host.Folder, Kept), TextOf(kept));
		File.WriteAllText(Path.Combine(host.Folder, Other), TextOf(OtherOnes));
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		return page;
	}

	private static string[] Lines(EditorPage page) => [..page.All(".join-line").Select(static line => line.Text)];
	private static string Everything(EditorPage page) => string.Join('\n', Directory.GetFiles(page.Host.Folder).Order(StringComparer.Ordinal).Select(static path => $"{Path.GetFileName(path)}: {File.ReadAllText(path)}"));

	private static async Task AskAsync(EditorPage page)
	{
		await page.ClickAsync("#library-join");
		await page.UntilAsync(() => page.Has("#join-yes") && !page.One("#join-yes").IsDisabled);
	}

	private const string Notice = "[data-about=libraryJoined]";

	[Fact]
	public async Task TheProfileOfTheOtherLibrary_SaysSo_AndAllFollowOneAfterThat()
	{
		await using var page = await OpenAsync(rests: true);
		var before = Everything(page);
		Assert.Equal("This profile follows another device library than your other profiles.", page.Text("#library-another span"));
		await SelectAsync(page, "Stick B");
		Assert.Equal("From the library (library)", Source(page));

		await AskAsync(page);
		Assert.Equal("join-yes", page.FocusedId);
		Assert.Equal(["My devices, followed by 2 profiles", "library, followed by 1 profile"], page.All("#join-keep option").Select(static option => option.Text));
		Assert.Equal(
		[
			"Racing gets 2 groups, 1 resting position and 1 picture.", "Flight and Training get 1 name.", "2 routes of Racing then behave differently.",
			"1 device is added to My devices.", "3 things differ. They stay in Racing as its own.",
		], Lines(page).OrderBy(static line => line.StartsWith("Flight", StringComparison.Ordinal) ? 1 : line.StartsWith("Racing", StringComparison.Ordinal) ? 0 : 2));
		Assert.Equal(before, Everything(page));

		await page.ClickAsync("#join-yes");
		await page.UntilAsync(() => page.Has(Notice));
		Assert.False(page.Has("#join-dialog"));
		Assert.Equal("All profiles follow My devices now.", page.Text($"{Notice} .toast-text"));
		await page.UntilAsync(() => !page.Has("#library-another"));
		Assert.False(page.Has("[data-about=deviceFile]"));
		await SelectAsync(page, "Stick B");
		Assert.Equal("From the library", Source(page));
		Assert.Equal(["Device name: Right stick → Stick B", "Name of Button 1: Trigger → Fire"], page.All(".lib-own-text").Select(static line => line.Text));
		Assert.Equal(Kept, page.Host.Stored("racing").DeviceFile);

		await page.ClickAsync($"{Notice} .b");
		await page.UntilAsync(() => page.Has("#library-another"));
		Assert.False(page.Has(Notice));
		Assert.Equal(before, Everything(page));
	}

	[Fact]
	public async Task TheOtherOne_CanStayInstead_AndCancelChangesNothing()
	{
		await using var page = await OpenAsync();
		var before = Everything(page);
		await AskAsync(page);
		await page.ChooseAsync("#join-keep", "library, followed by 1 profile");
		await page.UntilAsync(() => Lines(page).Any(static line => line.EndsWith("in Flight and Training as their own.", StringComparison.Ordinal)));
		await page.PressAsync("Escape");
		Assert.False(page.Has("#join-dialog"));
		Assert.Equal("library-join", page.FocusedId);
		await AskAsync(page);
		await page.ClickAsync("#join-no");
		Assert.False(page.Has("#join-dialog"));
		Assert.Equal(before, Everything(page));
	}

	/// <summary>The app doesn't have the edit yet when the question is asked.</summary>
	[Fact]
	public async Task WhatWasJustEdited_IsPartOfIt()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "Stick B");
		await page.EnterAsync("#device-name", "Side stick");
		await AskAsync(page);
		await page.ClickAsync("#join-yes");
		await page.UntilAsync(() => page.Host.Stored("racing").DeviceFile == Kept);
		Assert.Equal("Side stick", page.Host.Stored("racing").Devices!["right"].Name);
	}

	/// <summary>An edit after it would be lost, so it can't be undone as a whole anymore. The name goes to the library here.</summary>
	[Fact]
	public async Task AfterAnEdit_ItCantBeUndone_AndSaysSo()
	{
		await using var page = await OpenAsync();
		await AskAsync(page);
		await page.ClickAsync("#join-yes");
		await page.UntilAsync(() => page.Has(Notice) && !page.Has("#library-another"));
		await SelectAsync(page, "Stick B");
		await page.EnterAsync("#device-name", "Side stick");
		await page.ClickAsync($"{Notice} .b");
		await page.UntilAsync(() => page.Text($"{Notice} .toast-text") == "Can’t be undone, because the device library was changed since.");
		Assert.Equal(Kept, page.Host.Stored("racing").DeviceFile);
	}

	/// <summary>Two of the routes that read the twist, with a scale of their own.</summary>
	private static readonly ProfileDocument _NeedsChoices = Racing with
	{
		Routes = [..Racing.Routes!.Value.Select(static route => route is AxisRouteDto { Id: "yaw" or "landing-yaw" } yaw ? yaw with { Scale = 0.5 } : route)],
	};

	private const string Waits = "Flight and Training follow My devices now. Racing does once you have chosen how 2 routes read their axis";

	/// <summary>The profile that waits is the one that is open, or another one.</summary>
	[Theory]
	[InlineData("Racing", false)]
	[InlineData("Flight", false)]
	[InlineData("Racing", true)]
	public async Task AProfileThatNeedsAChoice_IsNotSaidToFollow_AndLeadsToIt(string open, bool isRunning)
	{
		await using var page = await OpenAsync(isRunning, open, rests: true, racing: _NeedsChoices);
		if (open == "Racing")
		{
			await AskAsync(page);
			Assert.Contains("2 routes of Racing have settings of their own. You then choose how they read their axis.", Lines(page));
			await page.ClickAsync("#join-yes");
		}
		else
		{
			// Only a profile of the other library asks. This one was open there and isn't anymore.
			await page.OpenProfileAsync("Racing");
			await page.ClickAsync("#tab-devices");
			await AskAsync(page);
			await page.ClickAsync("#join-yes");
			await page.UntilAsync(() => page.Has(Notice));
			await page.OpenProfileAsync("Flight");
		}

		await page.UntilAsync(() => page.Has(Notice));
		Assert.Equal(isRunning ? $"{Waits}, and after Apply or a stop, because it runs." : $"{Waits}.", page.Text($"{Notice} .toast-text"));
		Assert.Equal(Other, page.Host.Stored("racing").DeviceFile);
		Assert.False(page.Has(".problems-head"));

		await page.ClickAsync(page.All($"{Notice} .b").Single(static button => button.Text == "Show them"));
		await page.UntilAsync(() => page.Has(".problems-head") && page.Text("#profile").Contains("Racing", StringComparison.Ordinal));
		Assert.Equal("2 to fix", page.Text("#to-fix"));

		await page.ClickAsync(page.All($"{Notice} .b").Single(static button => button.Text == "Undo"));
		await page.UntilAsync(() => !page.Has(Notice) && !page.Has("#to-fix"));
		Assert.Null(page.Host.Store.ReadDraft("racing", BranchList.MainId));
	}

	[Fact]
	public async Task WithNothingToChoose_ItIsTheProfileAtOnce()
	{
		await using var page = await OpenAsync();
		await AskAsync(page);
		Assert.DoesNotContain(Lines(page), static line => line.Contains("route", StringComparison.Ordinal));
		await page.ClickAsync("#join-yes");
		await page.UntilAsync(() => page.Has(Notice));
		Assert.Equal(Kept, page.Host.Stored("racing").DeviceFile);
		Assert.Null(page.Host.Store.ReadDraft("racing", BranchList.MainId));
	}

	[Fact]
	public async Task WhileItRuns_ItWaitsForApply()
	{
		await using var page = await OpenAsync(isRunning: true);
		var stored = page.Host.Store.Read("racing");
		await AskAsync(page);
		await page.ClickAsync("#join-yes");
		await page.UntilAsync(() => !page.Has("#library-another"));
		Assert.Equal(stored, page.Host.Store.Read("racing"));
		Assert.Equal("Apply 1", page.Text("#apply"));
		Assert.Equal("Flight and Training follow My devices now. Racing does after Apply or a stop, because it runs.", page.Text($"{Notice} .toast-text"));
		Assert.Equal("Undo", Assert.Single(page.All($"{Notice} .b")).Text);
		await page.ClickAsync("#apply");
		await page.UntilAsync(() => page.Host.Stored("racing").DeviceFile == Kept);

		// It follows now, so it isn't said to wait. Ctrl+Z still takes back all of it, which the game gets with the next Apply.
		await page.UntilAsync(() => !page.Has(Notice));
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Has("#library-another"));
		Assert.Equal(Kept, page.Host.Stored("racing").DeviceFile);
		Assert.Empty(page.Host.Store.JoinedLibraries());
		Assert.Equal("Apply 1", page.Text("#apply"));
		Assert.True(page.One("#undo").IsDisabled);
	}

	/// <summary>The text was about what is to be chosen.</summary>
	[Fact]
	public async Task OnceAllIsChosen_TheNoticeGoes()
	{
		await using var page = await OpenAsync(rests: true, racing: _NeedsChoices);
		await JoinAsync(page, Kept);
		Assert.StartsWith(Waits, page.Text($"{Notice} .toast-text"), StringComparison.Ordinal);

		await page.ClickAsync(page.All($"{Notice} .b").Single(static button => button.Text == "Show them"));
		for (var left = 2; left > 0; left--)
		{
			Assert.True(page.Has(Notice));
			if (!page.Has(".problems-head"))
			{
				await page.ClickAsync("#to-fix");
			}

			await page.ClickAsync(page.All("a.problem")[0]);
			await page.ChooseAsync("#reads-source", "Relative to the axis");
		}

		await page.UntilAsync(() => page.Host.Stored("racing").DeviceFile == Kept);
		await page.UntilAsync(() => !page.Has(Notice));
	}

	// ---- Ctrl+Z ---------------------------------------------------------------------------------

	/// <summary>All follow the library of the open profile then, so that the others are changed.</summary>
	private static async Task JoinAsync(EditorPage page, string keep = Other)
	{
		await AskAsync(page);
		if (keep == Other)
		{
			await page.ChooseAsync("#join-keep", "library, followed by 1 profile");
			await page.UntilAsync(() => Lines(page).Any(static line => line.EndsWith("in Flight and Training as their own.", StringComparison.Ordinal)));
		}

		await page.ClickAsync("#join-yes");
		await page.UntilAsync(() => page.Has(Notice) && !page.Has("#library-another"));
	}

	private static string[] Followed(EditorPage page) => [..((string[])["flight", "racing", "training"]).Select(id => page.Host.Stored(id).DeviceFile!)];

	/// <summary>The open profile is changed by it, and what the others follow as well: with a profile open that isn't changed, there is no step.</summary>
	[Fact]
	public async Task CtrlZ_TakesAllOfItBack_FromAnyTab()
	{
		await using var page = await OpenAsync();
		var before = Everything(page);
		await JoinAsync(page, Kept);
		Assert.Equal("Undo the one device library, for all profiles (Ctrl+Z)", page.One("#undo")["title"]);
		await page.ClickAsync("#tab-routes");
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Host.Stored("racing").DeviceFile == Other && page.One("#undo").IsDisabled);
		Assert.Equal(before, Everything(page));
		Assert.False(page.Has(Notice));
		Assert.False(page.Has("[data-about=undone]"));

		// Redo would join only this one.
		Assert.True(page.One("#redo").IsDisabled);
		await page.ClickAsync("#tab-devices");
		Assert.True(page.Has("#library-another"));
	}

	[Fact]
	public async Task TheButtonAtTheTop_DoesTheSame_AndTwiceIsOnce()
	{
		await using var page = await OpenAsync();
		var before = Everything(page);
		await JoinAsync(page, Kept);
		await page.ClickAsync("#undo");
		if (!page.One("#undo").IsDisabled)
		{
			await page.ClickAsync("#undo");
		}

		await page.UntilAsync(() => page.Has("#library-another"));
		Assert.False(page.Has(Notice));
		Assert.Equal(before, Everything(page));
	}

	/// <summary>One edit of the library and one of the profile, before the joining and after it.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task EditsBeforeAndAfterIt_AreStepsOfTheirOwn(bool isOfLibrary)
	{
		await using var page = await OpenAsync();
		var first = Everything(page);
		await EditAsync("One");
		await page.UntilAsync(() => Everything(page).Contains("\"One\"", StringComparison.Ordinal));
		var before = Files();
		await page.ClickAsync("#tab-devices");
		await JoinAsync(page, Kept);
		await EditAsync("Two");
		await page.UntilAsync(() => Everything(page).Contains("\"Two\"", StringComparison.Ordinal));

		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => !Everything(page).Contains("\"Two\"", StringComparison.Ordinal));
		Assert.Equal([Kept, Kept, Kept], Followed(page));
		Assert.False(page.One("#redo").IsDisabled);

		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Host.Stored("racing").DeviceFile == Other && page.One("#redo").IsDisabled);
		Assert.Equal(before, Files());
		Assert.False(page.Has(Notice));

		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => !Everything(page).Contains("\"One\"", StringComparison.Ordinal));
		Assert.True(page.One("#undo").IsDisabled);
		Assert.Equal([Kept, Other, Kept], Followed(page));

		string Files() => string.Join('\n', ((string[])["racing", "flight", "training"]).Select(id => ProfileJson.Write(page.Host.Stored(id))).Append(TextOf(page.Host.Store.ReadDeviceFile(Kept).Devices!)).Append(TextOf(page.Host.Store.ReadDeviceFile(Other).Devices!)));

		async Task EditAsync(string name)
		{
			if (isOfLibrary)
			{
				await SelectAsync(page, page.All("#devices-list .row .nm").Select(static cell => cell.Text).First(static text => text is "Stick B" or "One"));
				await page.EnterAsync("#device-name", name);
			}
			else
			{
				await page.ClickAsync("#tab-profile");
				await page.EnterAsync("#pf-name", name);
			}
		}
	}

	/// <summary>Somebody has edited a profile that isn't open here. Nothing is taken back then, also not in the open one.</summary>
	[Fact]
	public async Task IfAnotherProfileWasChanged_CtrlZ_DoesNothing_AndSaysWhy()
	{
		await using var page = await OpenAsync();
		await JoinAsync(page);
		// The one that is open wasn't changed by it, and has no step.
		Assert.True(page.One("#undo").IsDisabled);

		await page.OpenProfileAsync("Flight");
		page.Host.Store.WriteDraft("training", BranchList.MainId, page.Host.Store.ReadDraft("training", BranchList.MainId)!.Replace("\"Training\"", "\"Mine\"", StringComparison.Ordinal));
		var before = Everything(page);
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Text($"{Notice} .toast-text") == "Can’t be undone, because Training was changed since.");
		Assert.Equal(before, Everything(page));

		// Said once. There was nothing before it.
		Assert.True(page.One("#undo").IsDisabled);
	}

	/// <summary>What was edited before it has the devices of the other library, and that must not come back for this profile alone.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task IfItIsRefused_CtrlZ_GetsPastIt_ButNotToTheOtherLibrary(bool isRunning)
	{
		await using var page = await OpenAsync(isRunning);
		await page.ClickAsync("#tab-profile");
		await page.EnterAsync("#pf-name", "One");
		await page.UntilAsync(() => Seen().Name == "One");
		await page.ClickAsync("#tab-devices");
		await JoinAsync(page, Kept);
		await page.ClickAsync("#tab-profile");
		await page.EnterAsync("#pf-name", "Two");
		await page.UntilAsync(() => Seen().Name == "Two");
		var library = page.Host.Store.ReadDeviceFile(Kept).Devices!;
		page.Host.Store.WriteDeviceFile(Kept, TextOf(library.SetItem("left", library["left"] with { Name = "Mine" })));

		// The edit since then first. The notice can't take that back, so it leaves all steps as they are.
		await page.ClickAsync(page.All($"{Notice} .b").Single(static button => button.Text == "Undo"));
		await page.UntilAsync(() => page.Text($"{Notice} .toast-text").StartsWith("Can’t be undone, because ", StringComparison.Ordinal));
		Assert.DoesNotContain("Earlier", page.Text($"{Notice} .toast-text"), StringComparison.Ordinal);
		await page.PressAsync("Ctrl+z");
		Assert.Equal("One", page.One("#pf-name")["value"]);
		Assert.StartsWith("Undo the one device library", page.One("#undo")["title"], StringComparison.Ordinal);

		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Text($"{Notice} .toast-text").EndsWith(" Earlier changes can’t be undone either.", StringComparison.Ordinal));
		Assert.Equal("Can’t be undone, because the device library was changed since. Earlier changes can’t be undone either.", page.Text($"{Notice} .toast-text"));
		Assert.True(page.One("#undo").IsDisabled);
		if (isRunning)
		{
			Assert.StartsWith("Apply ", page.Text("#apply"), StringComparison.Ordinal);
		}

		await page.PressAsync("Ctrl+z");
		Assert.Equal("One", page.One("#pf-name")["value"]);

		// What is edited from now on is undone as always, with the one library.
		await page.EnterAsync("#pf-name", "Three");
		await page.PressAsync("Ctrl+z");
		Assert.Equal("One", page.One("#pf-name")["value"]);
		Assert.True(page.One("#undo").IsDisabled);
		await page.PassAsync(3000);
		Assert.Equal(("One", Kept), (Seen().Name, Seen().DeviceFile));
		Assert.Equal(isRunning ? Other : Kept, page.Host.Stored("racing").DeviceFile);

		// As the app has it: a profile that runs has its edits beside it.
		ProfileDocument Seen() => page.Host.Store.ReadDraft("racing", BranchList.MainId) is { } draft
			? ProfileJson.Parse(JsonElement.Parse(draft) is var kept && kept.TryGetProperty("document", out var document) ? document.GetRawText() : draft)
			: page.Host.Stored("racing");
	}

	/// <summary>The page stays open and connects again. Only the app that has done it knew what there was before.</summary>
	[Fact]
	public async Task AfterARestartOfTheApp_CtrlZ_SaysThat()
	{
		await using var page = await OpenAsync();
		await JoinAsync(page, Kept);
		page.Host.Restart();
		await page.UntilAsync(() => page.Host.HasPage && !page.Has(Notice));
		var before = Everything(page);
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Has(Notice));
		Assert.EndsWith("t be undone after a restart of SharpSticks.", page.Text($"{Notice} .toast-text"), StringComparison.Ordinal);
		Assert.Equal(before, Everything(page));
		Assert.True(page.One("#undo").IsDisabled);
	}

	/// <summary>The other window shows the profile that was changed, or another one.</summary>
	[Theory]
	[InlineData("Racing")]
	[InlineData("Flight")]
	public async Task InAnotherWindow_CtrlZ_TakesAllOfItBack_IfItsProfileWasChanged(string there)
	{
		var host = new EditorHost(Racing, Follower("Flight"), Follower("Training"));
		File.WriteAllText(Path.Combine(host.Folder, Kept), TextOf(KeptOnes));
		File.WriteAllText(Path.Combine(host.Folder, Other), TextOf(OtherOnes));
		await using var windows = await TwoWindows.OpenAsync(host);
		var before = Everything(windows.Here);
		if (there == "Flight")
		{
			await windows.There.OpenProfileAsync("Flight");
		}

		await windows.Here.ClickAsync("#tab-devices");
		await JoinAsync(windows.Here, Kept);
		await windows.UntilAsync(() => windows.There.One("#undo").IsDisabled == (there == "Flight"));
		var joined = Everything(windows.Here);
		await windows.There.PressAsync("Ctrl+z");
		if (there == "Flight")
		{
			// Nothing of it is a step there.
			await windows.PassAsync(1000);
			Assert.Equal(joined, Everything(windows.Here));
			Assert.True(windows.Here.Has(Notice));
			return;
		}

		await windows.UntilAsync(() => !windows.Here.Has(Notice) && windows.Here.Has("#library-another"));
		Assert.Equal(before, Everything(windows.Here));
		await windows.UntilAsync(() => windows.Here.One("#undo").IsDisabled && windows.There.One("#undo").IsDisabled);
	}

	/// <summary>It follows the library only in its edits, until somebody has chosen. They were one step back to the other library.</summary>
	[Fact]
	public async Task AProfileThatWaits_AndIsOpenedAfterIt_TakesAllOfItBackToo()
	{
		await using var page = await OpenAsync();
		var before = Everything(page);
		await JoinAsync(page);
		await page.OpenProfileAsync("Flight");
		Assert.StartsWith("Undo the one device library", page.One("#undo")["title"], StringComparison.Ordinal);
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => !page.Has(Notice) && page.One("#undo").IsDisabled);
		Assert.Equal(before, Everything(page));
		Assert.True(page.One("#redo").IsDisabled);
	}

	/// <summary>Nothing can take it back as a whole then, so nothing takes back this one alone.</summary>
	[Fact]
	public async Task AProfileThatWaits_AndWasEditedSince_HasNoStepBackToTheOtherLibrary()
	{
		await using var page = await OpenAsync(rests: true, racing: _NeedsChoices);
		await JoinAsync(page, Kept);
		await page.ClickAsync("#tab-profile");
		await page.EnterAsync("#pf-name", "Mine");
		await page.UntilAsync(() => page.Host.Store.ReadDraft("racing", BranchList.MainId)?.Contains("Mine", StringComparison.Ordinal) == true);
		await page.ReloadAsync();
		Assert.True(page.One("#undo").IsDisabled);
		await page.UntilAsync(() => page.Text("#to-fix") == "2 to fix");
		Assert.Equal(Other, page.Host.Stored("racing").DeviceFile);
	}

	/// <summary>It was stored at once, so a window that opens it later has no step. None may come from taking it back: that would join it alone again.</summary>
	[Fact]
	public async Task AWindowThatOpensItLater_HasNoStepOfIt()
	{
		var host = new EditorHost(Racing, Follower("Flight"), Follower("Training"));
		File.WriteAllText(Path.Combine(host.Folder, Kept), TextOf(KeptOnes));
		File.WriteAllText(Path.Combine(host.Folder, Other), TextOf(OtherOnes));
		await using var windows = await TwoWindows.OpenAsync(host);
		await windows.Here.ClickAsync("#tab-devices");
		await JoinAsync(windows.Here, Kept);
		await windows.There.ReloadAsync();
		Assert.True(windows.There.One("#undo").IsDisabled);
		await windows.Here.PressAsync("Ctrl+z");
		await windows.UntilAsync(() => windows.Here.Has("#library-another"));
		await windows.There.ClickAsync("#tab-devices");
		await windows.UntilAsync(() => windows.There.Has("#library-another"));
		Assert.True(windows.There.One("#undo").IsDisabled && windows.There.One("#redo").IsDisabled);
	}

	[Fact]
	public async Task TheOthers_SayWhichLibraryItIs_AndHaveNoQuestion()
	{
		await using var page = await OpenAsync(first: "Flight");
		Assert.False(page.Has("#library-another"));
		await SelectAsync(page, "Right stick");
		Assert.Equal("From the library (My devices)", Source(page));
	}

	/// <summary>Whatever the open profile follows, there is only one for new ones.</summary>
	[Fact]
	public async Task ANewProfile_FollowsTheLibrary()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("#picker-list .row").Single(static row => row.One(".nm").Text == "New profile"));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Host.Store.List().Length == 4);
		var made = page.Host.Stored(page.Host.Store.List().Single(static profile => profile.Id is not ("racing" or "flight" or "training")).Id);
		Assert.Equal((Kept, "left pedals right"), (made.DeviceFile, string.Join(' ', made.Devices!.Keys)));
	}

	/// <summary>Going back over the time before the joining, with a library that has a name of its own.</summary>
	[Fact]
	public async Task AVersionFromBefore_FollowsTheOneLibrary_AndSaysThatItIsShared()
	{
		const string old = "20201220-100000-000";
		await using var page = await OpenAsync();
		page.Host.WithVersion(old, Racing with { Name = "First" });
		await AskAsync(page);
		await page.ClickAsync("#join-yes");
		await page.UntilAsync(() => page.Has(Notice) && !page.Has("#library-another"));
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has($"#pf-version-{old}"));
		await page.ClickAsync($"#pf-version-{old}");
		await page.UntilAsync(() => page.Has(".ver-change"));
		Assert.Equal("The device library is shared and not part of versions, so going back leaves it as it is.", page.Text("#ver-devices"));
		Assert.Single(page.All(".ver-change"));

		await page.ClickAsync("#pf-back");
		await page.UntilAsync(() => page.Host.Stored("racing").Name == "First");
		Assert.Equal(Kept, page.Host.Stored("racing").DeviceFile);
		await page.ClickAsync("#tab-devices");
		Assert.False(page.Has("#library-another"));
		Assert.DoesNotContain("missing", page.Text("#devices-state"), StringComparison.Ordinal);
	}
}
