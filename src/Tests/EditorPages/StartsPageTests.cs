using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Profiles that programs start and pause: what the Profile tab, the header, the questions and the settings say and do.</summary>
public sealed class StartsPageTests : StartsPageTestBase
{
	[Fact]
	public async Task AProfileStartsByHand_UntilAProgramIsChosen()
	{
		var page = await OpenAsync(Flight);

		Assert.Equal(("manual", "Start now", "Not running"), (page.One("#pf-how").Value, page.Text("#pf-run"), page.Text("#pf-state")));
		Assert.False(page.Has("#pf-programs"));
		Assert.False(page.Has("#pf-blur"));
	}

	[Fact]
	public async Task ChoosingAProgram_OffersThoseThatRun_AndTakesAnyFileName()
	{
		_Programs.Start("Other.exe");
		var page = await OpenAsync(Flight);

		await page.ChooseAsync("#pf-how", "With a program");
		await page.UntilAsync(() => page.Has("#picker"));

		Assert.StartsWith("Which program? Choose a running one or type its file name", page.One("#picker-text")["placeholder"]);
		Assert.Contains(page.All("#picker .row"), static row => row.Text.Contains("Other.exe", StringComparison.Ordinal) && row.Text.Contains("running", StringComparison.Ordinal));
		await page.TypeAsync("Game");
		Assert.Contains(page.All("#picker .row"), static row => row.Text.Contains("Use Game.exe", StringComparison.Ordinal) && row.Text.Contains("a program that is not running", StringComparison.Ordinal));

		await page.PressAsync("Enter");
		await StateAsync(page, "Waiting for Game.exe");
		await HeaderAsync(page, "Waiting for Game.exe");
		Assert.Equal("not running", page.Text(".pf-program .small"));
		Assert.Equal(["Game.exe"], page.Host.Stored("flight").Activation!.Programs!.Value);
		// It is no edit: nothing to apply, and nothing to undo.
		Assert.False(page.Has("#apply"));
		Assert.True(page.One("#undo").IsDisabled);
		Assert.False(page.Has("#pf-run"));
		Assert.Equal("pause", page.One("#pf-blur").Value);
		Assert.Contains("buttons are released, axes go to neutral and macros stop", page.One("#pf-blur")["title"], StringComparison.Ordinal);
		Assert.True(page.One("#pf-editor-run").IsChecked);
	}

	/// <summary>Own code can ask for a program too, and the question is the same.</summary>
	[Fact]
	public async Task ASettingOfOwnCode_IsChosenFromTheProgramsThatRun()
	{
		const string field = ".custom-setting[data-setting=program] input";
		const string choose = ".custom-setting[data-setting=program] .custom-hear";
		_Programs.Start("Game.exe");
		_Programs.Start("Other.exe");
		var page = await OpenAsync("""{ "type": "test.program", "category": "modifier", "properties": [ { "name": "program", "value": "process", "required": false, "nullable": true }, { "name": "text", "value": "text", "required": false } ] }""",
			Change("Own", more: AxisRoute("own", "left", "x", "slider2", more: """, "modifier": { "kind": "custom", "type": "test.program", "values": {} }""")));
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("main [data-route=own]");
		await page.UntilAsync(() => page.Has(choose));
		Assert.Equal("Choose…", page.Text(choose));
		Assert.False(page.Has(".custom-setting[data-setting=text] .custom-hear"));
		Assert.Contains(await page.ActionsAsync("running program"), static title => title.StartsWith("Choose a running program for", StringComparison.Ordinal));

		await page.ClickAsync(choose);
		await page.UntilAsync(() => page.Has("#picker"));
		await page.AnswerAsync("oth");
		Assert.Equal("Other.exe", page.One(field).Value);
		await page.ClickAsync("#undo");
		Assert.Equal("", page.One(field).Value ?? "");
		await page.ClickAsync("#redo");

		await page.ClickAsync(choose);
		await page.UntilAsync(() => page.Has("#picker"));
		// The one it has isn't offered again.
		Assert.DoesNotContain(page.All("#picker .row"), static row => row.Text.Contains("Other.exe", StringComparison.Ordinal));
		await page.AnswerAsync("Absent.exe");
		Assert.Equal("Absent.exe", page.One(field).Value);
		await page.EnterAsync(field, "typed.exe");
		// Until the code is built it is a draft.
		await page.UntilAsync(() => page.Host.Store.ReadDraft("own", BranchList.MainId)?.Contains("typed.exe", StringComparison.Ordinal) == true);
	}

	[Fact]
	public async Task AProfile_RunsWithItsProgram_AndPausesOutOfFocus()
	{
		var page = await OpenAsync(StartedBy("Flight"));
		await StateAsync(page, "Waiting for Game.exe");

		_Programs.Start("Game.exe");
		await StateAsync(page, "Running");
		await page.UntilAsync(() => page.Text(".pf-program .small") == "running");
		Assert.Equal("Stop", page.Text("#run"));

		// This page is in front.
		_Programs.Focus("Other.exe");
		await StateAsync(page, "Running for this editor, keys and mouse are not sent");
		Assert.Contains("for this editor", page.Text("#run-state"));

		await page.ClickAsync("#pf-editor-run");
		await StateAsync(page, "Paused, Game.exe is not in focus");
		await HeaderAsync(page, "Paused, Game.exe is not in focus");
		Assert.False(page.Host.Stored("flight").Activation!.RunWhileEditorFocused);

		await page.ChooseAsync("#pf-blur", "Keep running");
		await StateAsync(page, "Running");
		Assert.False(page.Has("#pf-editor-run"));
	}

	[Fact]
	public async Task AnOutputAxis_CanStaySomewhereWhilePaused_IfTheProfilePauses()
	{
		_Programs.Start("Game.exe");
		var page = await OpenAsync(StartedBy("Flight"));
		await StateAsync(page, "Running");
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-control=X]");
		Assert.Equal("rest", page.One("#while-paused").Value);

		await page.ChooseAsync("#while-paused", "Center");
		Assert.False(page.Has("#while-paused-value"));
		await page.ChooseAsync("#while-paused", "A value");
		await page.EnterAsync("#while-paused-value", "0.25");
		// An edit like others, so it waits for Apply while the profile runs.
		await page.ClickAsync("#apply");
		await page.UntilAsync(() => page.Host.Stored("flight").Outputs!["vjoy"].WhilePaused is { } paused && paused["x"] is { Output: BlockedAxisBehavior.Value, Value: 0.25 });
		Assert.Equal(["Game.exe"], page.Host.Stored("flight").Activation!.Programs!.Value);

		await page.ClickAsync("[data-control=\"Button 1\"]");
		Assert.False(page.Has("#while-paused"));

		await page.ClickAsync("#tab-profile");
		await page.ChooseAsync("#pf-blur", "Keep running");
		await page.UntilAsync(() => page.Host.Stored("flight").Activation!.WhenUnfocused == UnfocusedBehavior.KeepRunning);
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-control=X]");
		Assert.False(page.Has("#while-paused"));
	}

	/// <summary>Wayland, for example, tells no program which window is in front.</summary>
	[Fact]
	public async Task WhereTheFocusIsNotKnown_ThePageWarnsThatNothingPauses()
	{
		_Programs.FocusKnown = false;
		_Programs.Start("Game.exe");
		var page = await OpenAsync(StartedBy("Flight"));
		await StateAsync(page, "Running");

		Assert.Equal("This PC can't tell which window is in front. The profile keeps running out of focus. It runs as long as its program does.", page.Text("#pf-no-focus"));
		Assert.False(page.Has("#pf-blur"));
		Assert.False(page.One("#to-fix").HasClass("bad"));
		await page.ClickAsync("#to-fix");
		var problem = page.All(".problem").Single(static row => row.Text.Contains("This PC can't tell which window is in front. The profile keeps running out of focus.", StringComparison.Ordinal));
		Assert.Null(problem.Find("span.bad"));
		// It is about this PC, so it isn't in the file.
		Assert.DoesNotContain("focus", page.Host.Store.Read("flight"), StringComparison.OrdinalIgnoreCase);
	}
}
