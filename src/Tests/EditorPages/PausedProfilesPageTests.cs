using System.Text.Json;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What the page says while profiles are paused: in the header, its tooltip, the list of profiles and the Profile tab.</summary>
public sealed class PausedProfilesPageTests
{
	private const string OutOfFocus = "Paused, Game.exe is not in focus";
	private const string Uses = "“Landing” uses VJoy1 until this one goes on.";
	private const string StartsOver = "This profile goes on in Main, because its process had to be ended.";

	private static readonly ProfileRunStatus _Paused = new() { State = ProfileRunState.Paused, Program = "Game.exe" };
	private static readonly ProfileRunStatus _Runs = new() { State = ProfileRunState.Running, Program = "Other.exe" };
	private static readonly ProfileRunStatus _RunsByHand = new() { State = ProfileRunState.Running };

	private readonly MadeUpRuns _All = new();

	/// <summary>Combat is on screen, Landing runs, and Docking does nothing.</summary>
	private EditorHost Host(ProfileRunStatus combat, ProfileRunStatus? landing = null, bool? hasProcess = null)
	{
		var host = _All.Host(Change("Combat", """ "activation": { "programs": ["Game.exe"] } """), Change("Landing", """ "activation": { "programs": ["Other.exe"] } """), Change("Docking"));
		_All.Set("combat", combat, hasProcess);
		_All.Set("landing", landing ?? _Runs);
		return host;
	}

	private static (string Text, string? Tip, string Button) Header(EditorPage page) => (page.Text("#run-state"), page.One("#run-text")["title"], page.Text("#run"));

	public static TheoryData<string, string, string?> States => new()
	{
		{ "out of focus", OutOfFocus, null },
		{ "out of focus, lent", OutOfFocus, Uses },
		{ "out of focus, ended", OutOfFocus, StartsOver },
		{ "out of focus, lent and ended", OutOfFocus, $"{Uses} {StartsOver}" },
		{ "behind one by hand", "Paused, “Landing” was started by hand", null },
		{ "behind one by hand, lent", "Paused, “Landing” was started by hand", Uses },
		{ "behind one that goes first", "Paused, “Landing” runs instead", null },
		{ "no program known", "Paused", null },
	};

	private static ProfileRunStatus Status(string state)
	{
		var status = state == "no program known" ? _Paused with { Program = null } : _Paused;
		status = state.StartsWith("behind", StringComparison.Ordinal) ? status with { Behind = "landing", IsBehindManual = state.Contains("by hand", StringComparison.Ordinal) } : status;
		status = state.Contains("lent", StringComparison.Ordinal) ? status with { LentTo = "landing", LentOutputs = "VJoy1" } : status;
		return status with { StartsOver = state.EndsWith("ended", StringComparison.Ordinal) };
	}

	[Theory]
	[MemberData(nameof(States))]
	public async Task HeaderAndProfileTab_SayWhyItIsPaused_AndTheTooltipSaysTheRest(string state, string text, string? more)
	{
		await using var page = await EditorPage.OpenAsync(Host(Status(state)));

		Assert.Equal((text, more is null ? text : $"{text}. {more}", "Stop"), Header(page));
		Assert.Equal("Stop this profile. It stays stopped until its program is started again.", page.One("#run")["title"]);

		await page.ClickAsync("#tab-profile");
		Assert.Equal((text, more), (page.Text("#pf-state"), page.One("#pf-state")["title"]));
		Assert.True(page.One("#pf-state").HasClass("d"));
	}

	/// <summary>Its own button pauses it: it still runs for the app, but it does nothing, so the page doesn't say "Running".</summary>
	[Fact]
	public async Task AProfileThatItsButtonPauses_SaysPaused_AndByWhat()
	{
		var host = _All.Host(Change("Flight", """ "pausedWhile": { "kind": "button", "device": "left", "button": 1 } """));
		_All.Set("flight", new() { State = ProfileRunState.Running });
		await using var page = await EditorPage.OpenAsync(host);
		Assert.Equal(("Running", "Stop"), (page.Text("#run-state"), page.Text("#run")));

		_All.Set("flight", new() { State = ProfileRunState.Running, IsPausedByButton = true });
		await page.UntilAsync(() => page.Text("#run-state") == "Paused");
		Assert.Equal(("Paused", "Paused while Left trigger is on", "Stop"), Header(page));
		await page.ClickAsync("#tab-profile");
		Assert.Equal(("Paused", "Paused while Left trigger is on"), (page.Text("#pf-state"), page.One("#pf-state")["title"]));

		_All.Set("flight", new() { State = ProfileRunState.Running });
		await page.UntilAsync(() => page.Text("#run-state") == "Running" && page.Text("#pf-state") != "Paused");
	}

	/// <summary>Apply works while a profile is paused. Without a process there is nothing to apply, and it says that.</summary>
	[Theory]
	[MemberData(nameof(States))]
	public async Task Applied_IsInTheHeader_WhateverPausesIt(string state, string text, string? more)
	{
		foreach (var hasProcess in new[] { true, false })
		{
			var host = Host(Status(state), hasProcess: hasProcess);
			await using var page = await EditorPage.OpenAsync(host);
			Assert.True(page.Text("#run-state") == text, more);
			Assert.Equal("Applied", page.Text("#apply"));

			await page.ClickAsync("#tab-profile");
			await page.FillAsync("#pf-name", "Combat 2");
			Assert.Equal(hasProcess ? "Apply 1" : "Applied", page.Text("#apply"));
			await page.UntilAsync(() => host.Store.Find("combat")!.Name == (hasProcess ? "Combat" : "Combat 2"));
		}
	}

	/// <summary>"Applied" says that all is well, and next to "Can’t run" nothing is. What the next try wouldn't take by itself still needs Apply.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task ProfileThatCannotRun_ShowsApplyOnlyForChangesThatWaitForIt(bool hasProcess)
	{
		var taken = new ProfileRunStatus { State = ProfileRunState.Blocked, Program = "Game.exe", Reason = "vJoy device 1 is in use.", TakenOutputs = "VJoy1", TriesAgain = true };
		var host = Host(taken, hasProcess: hasProcess);
		await using var page = await EditorPage.OpenAsync(host);
		Assert.False(page.Has("#apply"));

		_All.Set("combat", new() { State = ProfileRunState.Blocked, Program = "Game.exe", Reason = "vJoy is not installed." }, hasProcess);
		await page.UntilAsync(() => page.Text("#run-state") == "Can’t run: vJoy is not installed.");
		Assert.False(page.Has("#apply"));

		await page.ClickAsync("#tab-profile");
		await page.FillAsync("#pf-name", "Combat 2");
		if (hasProcess)
		{
			// Its process goes on with what it has read.
			Assert.Equal("Apply 1", page.Text("#apply"));
		}
		else
		{
			// The next try starts a process, which reads the file.
			await page.UntilAsync(() => host.Store.Find("combat")!.Name == "Combat 2");
			Assert.False(page.Has("#apply"));
		}

		_All.Set("combat", _Paused, hasProcess);
		await page.UntilAsync(() => page.Has("#apply"));
		Assert.Equal(hasProcess ? "Apply 1" : "Applied", page.Text("#apply"));
	}

	/// <summary>A paused profile whose output another program has. It tries again by itself, so it isn't one to start.</summary>
	[Fact]
	public async Task OutputOfAnotherProgram_IsAFault_AndItCanBeStopped()
	{
		const string text = "Can’t run: another program uses VJoy1";
		var status = new ProfileRunStatus { State = ProfileRunState.Blocked, Program = "Game.exe", Reason = "vJoy device 1 is already in use by another feeder.", TakenOutputs = "VJoy1", TriesAgain = true };
		await using var page = await EditorPage.OpenAsync(Host(status, hasProcess: true));

		Assert.Equal((text, $"{text}. It tries again by itself while Game.exe is in focus.", "Stop"), Header(page));
		Assert.True(page.One("#run-text").HasClass("bad"));
		await page.ClickAsync("#tab-profile");
		Assert.True(page.One("#pf-state").HasClass("bad"));

		_All.Set("combat", status with { StartsOver = true }, hasProcess: true);
		await page.UntilAsync(() => page.One("#run-text")["title"] == $"{text}. It tries again by itself while Game.exe is in focus. {StartsOver}");

		// What only the user can change.
		_All.Set("combat", new() { State = ProfileRunState.Blocked, Program = "Game.exe", Reason = "vJoy is not installed." }, hasProcess: true);
		await page.UntilAsync(() => Header(page) == ("Can’t run: vJoy is not installed.", "Can’t run: vJoy is not installed.", "Stop"));

		await page.ClickAsync("#profile");
		Assert.Equal("paused, open", Listed(page, "Combat"));
	}

	/// <summary>The one before it hangs and still has its output. Where that doesn't fit, only the tooltip says all of it.</summary>
	[Fact]
	public async Task OutputOfAProcessThatCannotBeEnded_IsAFault_WithAShorterText()
	{
		const string text = "Can’t run: “Combat 2” can’t be ended and still has VJoy1";
		await using var page = await EditorPage.OpenAsync(Host(new()
		{
			State = ProfileRunState.Blocked, Program = "Game.exe", Reason = "“Combat 2” can’t be ended and still has VJoy1", ShortReason = "“Combat 2” still has VJoy1",
			WayOut = "Restarting the PC ends it.", TriesAgain = true,
		}, hasProcess: false));
		Assert.Equal((text, "Can’t run: “Combat 2” still has VJoy1"), (page.Text("#run-text"), page.One("#run-text .run-short")["data-text"]));
		Assert.Equal($"{text}. Restarting the PC ends it. This profile tries again by itself while Game.exe is in focus.", page.One("#run-text")["title"]);
		Assert.True(page.One("#run-text").HasClass("bad"));
	}

	/// <summary>Whether it ever had a process makes no difference: it would start by itself, and Stop ends that. Without that, Start is the way to try it.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task ProfileThatTriesAgainByItself_CanBeStopped(bool hasProcess)
	{
		var status = new ProfileRunStatus { State = ProfileRunState.Blocked, Program = "Game.exe", Reason = "vJoy device 1 is in use.", TakenOutputs = "VJoy1", TriesAgain = true };
		await using var page = await EditorPage.OpenAsync(Host(status, hasProcess: hasProcess));
		Assert.Equal(("Stop", "Stop this profile. It stays stopped until its program is started again."), (page.Text("#run"), page.One("#run")["title"]));
		await page.ClickAsync("#run");
		await page.UntilAsync(() => _All.Asked.Count == 1);
		Assert.Equal(["stop combat"], _All.Asked);

		_All.Set("combat", status with { TriesAgain = false, TakenOutputs = null }, hasProcess: false);
		await page.UntilAsync(() => page.Text("#run") == "Start");
	}

	/// <summary>It stays until it is closed, or until the process is gone after all. What was said about the profile before that stays.</summary>
	[Fact]
	public async Task ProcessThatCannotBeEnded_IsANoticeThatGoesAwayWithIt()
	{
		var host = Host(Status("out of focus"));
		await using var page = await EditorPage.OpenAsync(host);
		const string text = "“Combat” hangs and can’t be ended. Until it is gone, no other profile can use VJoy1 or press keys. Restarting the PC ends it.";
		host.Tell("""{ "type": "profile.ended", "profile": "combat", "text": "Before." }""");
		host.Tell($$"""{ "type": "profile.stuck", "profile": "combat", "text": {{JsonSerializer.Serialize(text)}} }""");
		await page.UntilAsync(() => page.All(".toast").Count == 2);
		await page.PassAsync(20000);
		Assert.Equal(["Before.", text], page.All(".toast .toast-text").Select(static toast => toast.Text));

		host.Tell("""{ "type": "profile.stuck", "profile": "landing" }""");
		host.Tell("""{ "type": "profile.stuck", "profile": "combat" }""");
		await page.UntilAsync(() => page.All(".toast").Count == 1);
		Assert.Equal("Before.", page.Text(".toast .toast-text"));
	}

	/// <summary>Which of the two is seen is up to the width of the header. Only the whole one is text.</summary>
	[Fact]
	public async Task TextThatIsLong_HasAShorterOne()
	{
		await using var page = await EditorPage.OpenAsync(Host(Status("behind one by hand")));
		Assert.Equal("Paused, “Landing” runs instead", page.One("#run-text .run-short")["data-text"]);
		Assert.Equal("Paused, “Landing” was started by hand", page.Text("#run-text"));

		_All.Set("combat", Status("behind one that goes first"));
		await page.UntilAsync(() => page.Text("#run-text") == "Paused, “Landing” runs instead");
		Assert.False(page.Has("#run-text .run-short"));
	}

	private static string Notes(EditorPage page) => string.Join(", ", page.All("#mode-tree .mode-row").Select(static row => row.One(".m").Text));

	/// <summary>Main, Gimbals, Gimbals fine and Landing: no mode of a paused profile is live, and one of them comes back.</summary>
	[Fact]
	public async Task ModeThatComesBack_SaysPaused_AndAnEndedProfileComesBackInMain()
	{
		var host = Host(_Paused with { Mode = "landing" });
		host.Store.CreateBranch("combat", BranchList.MainId, "Try", host.Store.Read("combat")!);
		await using var page = await EditorPage.OpenAsync(host);
		Assert.Equal(", hold, hold, paused", Notes(page));
		Assert.False(page.One("#mode-tree [data-mode=landing] .m").HasClass("live"));

		_All.Set("combat", _Paused with { StartsOver = true });
		await page.UntilAsync(() => Notes(page) == "paused, hold, hold, cycle");

		// It has a process, but the app doesn't know its mode.
		_All.Set("combat", _Paused);
		await page.UntilAsync(() => Notes(page) == ", hold, hold, cycle");

		// The app has ended its process, and keeps the mode for the next one.
		_All.Set("combat", _Paused with { Mode = "landing" }, hasProcess: false);
		await page.UntilAsync(() => Notes(page) == ", hold, hold, paused");

		// A mode of the branch that is paused, not of the one on screen.
		_All.Set("combat", _Paused with { Mode = "landing" });
		await page.UntilAsync(() => Notes(page) == ", hold, hold, paused");
		await page.ClickAsync("#branch");
		await page.ClickAsync(page.All("#branch-dialog .row").First(static row => row.Text.StartsWith("Try", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Text("#branch") == "Try");
		Assert.Equal(", hold, hold, cycle", Notes(page));
	}

	/// <summary>Its program was never in focus. It has no process and no mode yet, and starts in Main.</summary>
	[Fact]
	public async Task ProfileThatNeverRan_IsPausedInMain()
	{
		await using var page = await EditorPage.OpenAsync(Host(_Paused, hasProcess: false));
		Assert.Equal("paused, hold, hold, cycle", Notes(page));
		Assert.False(page.One("#mode-tree [data-mode=main] .m").HasClass("live"));

		_All.Set("combat", ProfileRunStatus.Stopped with { Program = "Game.exe" });
		await page.UntilAsync(() => Notes(page) == ", hold, hold, cycle");
	}

	private static string Listed(EditorPage page, string name) => page.All("#picker-list .row").Single(row => row.All(".nm").First().Text == name).All(".nm").ElementAt(1).Text;

	[Fact]
	public async Task ListOfProfiles_SaysWhichOneRuns_AndWhichOnesArePaused()
	{
		await using var page = await EditorPage.OpenAsync(Host(_Paused));

		await page.ClickAsync("#profile");
		Assert.Equal(["paused, open", "running", ""], [Listed(page, "Combat"), Listed(page, "Landing"), Listed(page, "Docking")]);
		Assert.Equal("open, running", string.Join(", ", page.All("#picker-list .small .live").Select(static word => word.Text)));

		// While the list is open.
		_All.Set("landing", _Paused);
		_All.Set("combat", _Runs);
		await page.UntilAsync(() => Listed(page, "Combat") == "running, open");
		Assert.Equal("paused", Listed(page, "Landing"));
	}

	[Fact]
	public async Task Search_SaysItToo()
	{
		await using var page = await EditorPage.OpenAsync(Host(_Paused, _Paused));

		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("Landing");

		Assert.Contains(page.All("#search-list .row"), static row => row.Parts.Contains("paused", StringComparison.Ordinal));
	}

	/// <summary>One that never ran has no process, and is as paused as the others for whoever looks at it.</summary>
	[Fact]
	public async Task Stop_StopsThePausedOne_AlsoWithoutAProcess()
	{
		await using var page = await EditorPage.OpenAsync(Host(_Paused, hasProcess: false));

		Assert.Equal("Stop", page.Text("#run"));
		await page.ClickAsync("#run");
		await page.UntilAsync(() => _All.Asked.Count == 1);
		Assert.Equal(["stop combat"], _All.Asked);

		_All.Set("combat", ProfileRunStatus.Stopped with { Program = "Game.exe" });
		await page.UntilAsync(() => page.Text("#run") == "Start");
	}

	/// <summary>The profile that a tooltip and a header name changes, and so do the texts, without anything that is done on the page.</summary>
	[Fact]
	public async Task WhenItGoesOn_NothingOfThePauseIsLeft()
	{
		await using var page = await EditorPage.OpenAsync(Host(Status("out of focus, lent and ended")));
		Assert.Equal(OutOfFocus, page.Text("#run-state"));

		_All.Set("landing", _Paused);
		_All.Set("combat", _Runs);

		await page.UntilAsync(() => page.Text("#run-state") == "Running");
		Assert.False(page.Has("#run-text"));
		Assert.Equal("Stop this profile. The game then gets nothing from it.", page.One("#run")["title"]);
	}

	/// <summary>Nothing that is only paused runs in the place of one that doesn't run.</summary>
	[Fact]
	public async Task ProfileThatDoesNotRun_NamesTheOneThatRuns_AndNoPausedOne()
	{
		var host = Host(_Paused, _RunsByHand);
		_All.Set("docking", new() { State = ProfileRunState.Queued, Program = "Game.exe", Behind = "landing", IsBehindManual = true });
		await using var page = await EditorPage.OpenAsync(host);

		await page.OpenProfileAsync("Docking");

		Assert.Equal("Not running, “Landing” runs instead", page.Text("#run-state"));
		Assert.Equal("Start", page.Text("#run"));
	}

	[Fact]
	public async Task AnotherBranchOnScreen_TheHeaderSaysThatThePausedOneIsPaused()
	{
		var host = Host(Status("out of focus, lent"));
		host.Store.CreateBranch("combat", BranchList.MainId, "Try", host.Store.Read("combat")!);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#branch");
		await page.ClickAsync(page.All("#branch-dialog .row").First(static row => row.Text.StartsWith("Try", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Text("#branch") == "Try");

		Assert.Equal("“Default” is paused", page.Text("#run-state"));
		Assert.Equal($"“Default” is paused, Game.exe is not in focus. {Uses}", page.One("#run-state")["title"]);
		Assert.Equal("Stop", page.Text("#run"));
	}

	/// <summary>Its version is the one that it goes on with, but nothing of it runs.</summary>
	[Fact]
	public async Task AppliedVersion_IsPausedNow()
	{
		await using var page = await EditorPage.OpenAsync(Host(_Paused));
		await page.ClickAsync("#tab-profile");
		await page.FillAsync("#pf-name", "Combat 2");
		await page.ClickAsync("#apply");
		await page.UntilAsync(() => page.Has(".pf-version .pf-when") && page.All(".pf-version .pf-when").Any(static when => when.Text.EndsWith(", paused now", StringComparison.Ordinal)));

		_All.Set("combat", _Runs);
		await page.UntilAsync(() => page.All(".pf-version .pf-when").Any(static when => when.Text.EndsWith(", runs now", StringComparison.Ordinal)));
	}

	/// <summary>Whichever profile the page shows: the user is probably in the game, and finds it later.</summary>
	[Theory]
	[InlineData("Combat")]
	[InlineData("Landing")]
	public async Task EndedProcess_IsANoticeThatStays(string shown)
	{
		var host = Host(Status("out of focus, ended"));
		await using var page = await EditorPage.OpenAsync(host);
		if (shown != "Combat")
		{
			await page.OpenProfileAsync(shown);
		}

		const string text = "“Combat” didn’t let go of VJoy1 and was ended. It goes on in Main, not in Landing.";
		host.Tell($$"""{ "type": "profile.ended", "profile": "combat", "text": {{JsonSerializer.Serialize(text)}} }""");
		await page.UntilAsync(() => page.Has(".toast"));
		await page.PassAsync(20000);
		Assert.Equal(text, page.Text(".toast .toast-text"));

		// The next one about the same profile takes its place.
		host.Tell("""{ "type": "profile.ended", "profile": "combat", "text": "Again." }""");
		await page.UntilAsync(() => page.Text(".toast .toast-text") == "Again.");
		Assert.Single(page.All(".toast"));

		await page.ClickAsync(".toast [aria-label=Dismiss]");
		Assert.False(page.Has(".toast"));
	}
}
