using System.Text;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Repeating, chains, the new steps, recording, and the question for a program.</summary>
public sealed class MacroPageTests
{
	private static readonly byte[] _Wav = [.."RIFF"u8, 1, 2, 3, 4, .."WAVE"u8, 5, 6, 7, 8];

	private static ProfileDocument WithSteps(string press, string more = "", string parts = "") => Change("Macros", parts,
		$$"""{ "kind": "macro", "id": "mine", "layer": "main", "source": { "kind": "button", "device": "left", "button": 5 }, "onPress": [{{press}}]{{more}} }""");

	private static async Task<EditorPage> OpenAsync(EditorHost host)
	{
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=mine]");
		return page;
	}

	private static Task<EditorPage> OpenAsync(string press, string more = "", string parts = "") => OpenAsync(new EditorHost(WithSteps(press, more, parts)).With(Connected));
	private static MacroRouteDto Macro(EditorPage page) => page.Host.Stored("macros").Routes!.Value.OfType<MacroRouteDto>().Single(static route => route.Id == "mine");

	private static async Task AddAsync(EditorPage page, string step, string? answer = null, string list = "press")
	{
		await page.ClickAsync($"#macro-{list}-add");
		await page.FillAsync("#picker-text", step);
		await page.PressAsync("Enter");
		if (answer is not null)
		{
			await page.FillAsync("#picker-text", answer);
			await page.PressAsync("Enter");
		}
	}

	[Fact]
	public async Task TheUsualTime_SaysHowLongThatIsNow()
	{
		await using var page = await OpenAsync(string.Empty, parts: """ "defaults": [{ "type": "macroTimes", "values": { "heldMs": 50 } }] """);
		await page.ClickAsync("#macro-press-add");
		await page.FillAsync("#picker-text", "usual time");
		Assert.Contains("as set in Defaults, now 50 ms", page.Text("#picker"), StringComparison.Ordinal);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Macro(page).OnPress is [WaitHeldDto]);
		await AddAsync(page, "as long as a key is held");
		await page.UntilAsync(() => Macro(page).OnPress is [WaitHeldDto, WaitHeldDto]);
		// The step says it in the same words.
		Assert.Equal("the usual time 50 ms", page.Text("#macro-press-0-what"));
		Assert.Equal("50 ms", page.Text("#macro-press-0-what .d"));
	}

	[Fact]
	public async Task ARepeat_IsChosen_WithItsNumberAndItsPause()
	{
		await using var page = await OpenAsync("""{ "kind": "wait", "durationMs": 30 }""", parts: """ "defaults": [{ "type": "macroTimes", "values": { "pauseMs": 250 } }] """);
		Assert.False(page.Has("#macro-pause"));
		await page.ChooseAsync("#macro-repeat", "A number of times");
		Assert.Equal("250", page.One("#macro-pause")["placeholder"]);
		await page.EnterAsync("#macro-times", "5");
		await page.EnterAsync("#macro-pause", "40");
		await page.UntilAsync(() => Macro(page).Repeat == new MacroRepeatDto { How = Profiles.MacroRepeatKind.Times, Times = 5, PauseMs = 40 });

		// The pause stays, and the number has no place any more.
		await page.ChooseAsync("#macro-repeat", "While held");
		await page.UntilAsync(() => Macro(page).Repeat == new MacroRepeatDto { How = Profiles.MacroRepeatKind.WhileHeld, PauseMs = 40 });
		Assert.True(page.Has("#macro-again"));
		await page.ChooseAsync("#macro-repeat", "Until pressed again");
		Assert.False(page.Has("#macro-again"));
		await page.ChooseAsync("#macro-repeat", "Once");
		await page.UntilAsync(() => Macro(page).Repeat is null);
		await page.ClickAsync("#macro-others-wait");
		await page.UntilAsync(() => Macro(page).OthersWait == true);
	}

	[Fact]
	public async Task AChain_AndAWaitUntilItIsLetGo_AreStepsOfThePress()
	{
		await using var page = await OpenAsync("");
		await AddAsync(page, "chain");
		await AddAsync(page, "until it is let go");
		Assert.Contains("Run the next part afterwards", page.Text("#macro-again"), StringComparison.Ordinal);
		await page.UntilAsync(() => Macro(page).OnPress is [WaitForPressDto, WaitForReleaseDto]);
		await page.EnterAsync("#macro-press-0-startover", "600");
		await page.UntilAsync(() => Macro(page).OnPress is [WaitForPressDto { StartOverAfterMs: 600 }, _]);

		await page.ClickAsync("#macro-release-add");
		await page.FillAsync("#picker-text", "chain");
		Assert.DoesNotContain("next press", page.Text("#picker"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AnAxis_GoesToAPosition()
	{
		await using var page = await OpenAsync("");
		await page.ClickAsync("#macro-press-add");
		await page.FillAsync("#picker-text", "move an axis");
		await page.PressAsync("Enter");
		await page.FillAsync("#picker-text", "zoom");
		await page.PressAsync("Enter");
		await page.FillAsync("#picker-text", "-0.5");
		await page.PressAsync("Enter");
		await page.EnterAsync("#macro-press-0-over", "400");
		await page.UntilAsync(() => Macro(page).OnPress is [MoveAxisDto { Output: "vjoy", Axis: Axis.Rz, To: -0.5, OverMs: 400 }]);
		await page.EnterAsync("#macro-press-0-over", "");
		await page.UntilAsync(() => Macro(page).OnPress is [MoveAxisDto { OverMs: null }]);
	}

	[Fact]
	public async Task AText_IsSaid_WithAVoiceOfThisPc()
	{
		await using var page = await OpenAsync("");
		await AddAsync(page, "text to speech", "Gear down");
		await page.UntilAsync(() => page.All("#macro-press-0-voice option").Count() == 3);
		Assert.False(page.Has("#macro-press-0-other-voice"));
		await page.ChooseAsync("#macro-press-0-voice", "George");
		await page.EnterAsync("#macro-press-0-speed", "1.5");
		await page.ClickAsync("#macro-press-0-end");
		await page.UntilAsync(() => Macro(page).OnPress is [SayDto { Text: "Gear down", Voice: "George", Speed: 1.5, WaitForEnd: true }]);
	}

	/// <summary>None of it keeps the profile from running, so nothing of it is to fix.</summary>
	[Fact]
	public async Task WhatThisPcDoesNotHave_IsAHint()
	{
		await using var page = await OpenAsync("""{ "kind": "playSound", "file": "lost.wav" }, { "kind": "say", "text": "Gear", "voice": "Somebody" }""");
		await page.UntilAsync(() => page.Has("#macro-press-0-missing") && page.Has("#macro-press-1-other-voice"));
		Assert.Contains("usual one speaks", page.Text("#macro-press-1-other-voice"), StringComparison.Ordinal);
		var note = page.One("main [data-route=mine] .rt-note");
		Assert.Equal("sound missing", note.Text.Trim());
		Assert.Contains("live", note["class"], StringComparison.Ordinal);
		Assert.Contains("lost.wav", note["title"], StringComparison.Ordinal);
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task AProfileThatStartsItself_IsToldWhy()
	{
		await using var page = await OpenAsync("""{ "kind": "startProfile", "profile": "macros" }""");
		Assert.Contains("runs already", page.Text("#macro-press-0-itself"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheListOfSteps_CanBeOnlyOutputs_OrOnlyTheOthers()
	{
		await using var page = await OpenAsync("");
		await page.ClickAsync("#macro-press-add");
		Assert.Contains("Wait", page.Text("#pick-list"), StringComparison.Ordinal);
		Assert.Contains("Fire", page.Text("#pick-list"), StringComparison.Ordinal);
		await page.PressAsync("Tab");
		Assert.StartsWith("Outputs", page.Text("#picker-filter-1"), StringComparison.Ordinal);
		Assert.DoesNotContain("Play a sound", page.Text("#pick-list"), StringComparison.Ordinal);
		await page.ClickAsync("#picker-filter-2");
		Assert.Contains("Play a sound", page.Text("#pick-list"), StringComparison.Ordinal);
		Assert.DoesNotContain("Fire", page.Text("#pick-list"), StringComparison.Ordinal);
		await page.FillAsync("#picker-text", "nothing like that");
		Assert.Single(page.All("#picker-none"));
		Assert.False(page.Has("#picker-search"));
	}

	[Fact]
	public async Task AMode_CanSayItsName()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("[data-mode=landing]");
		await page.ClickAsync("#mode-enter-add");
		await page.FillAsync("#picker-text", "name of the mode");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Host.Stored("flight").Layers!.Value.Single(static layer => layer.Id == "landing").OnActivated is [.., SayDto { Text: null }]);
	}

	[Fact]
	public async Task ASound_ComesFromAFile_AndIsHeardInTheBrowser()
	{
		await using var page = await OpenAsync("""{ "kind": "playSound", "file": "lost.wav" }""");
		await page.UntilAsync(() => page.Has("#macro-press-0-missing"));
		await page.ClickAsync("#macro-press-0-what");
		await page.GiveFileAsync("notes.txt", "x"u8.ToArray());
		Assert.Contains("isn’t a WAV", page.Text("#picker-none"), StringComparison.Ordinal);
		await page.GiveFileAsync("Gear.wav", _Wav);
		await page.UntilAsync(() => Macro(page).OnPress is [PlaySoundDto { File: "Gear.wav" }]);
		Assert.False(page.Has("#macro-press-0-missing"));
		Assert.Equal(["Gear.wav"], page.Host.Sounds.List());

		await page.EnterAsync("#macro-press-0-volume", "50");
		await page.ClickAsync("#macro-press-0-hear");
		Assert.Equal([("Gear.wav", 0.5)], page.SoundsHeard);
	}

	[Fact]
	public async Task ASound_GoesAlongInTheFileOfAProfile_AndComesWithIt()
	{
		await using var page = await OpenAsync("""{ "kind": "playSound", "file": "Gear.wav" }""");
		page.Host.Sounds.Save("Gear.wav", _Wav);
		await page.DoAsync("Export profile…");
		await page.UntilAsync(() => page.Downloads.Count == 1);
		var file = page.Downloads[0].Content;
		Assert.Equal(_Wav, ProfileExport.Read(file).Sounds["Gear.wav"]);

		// On a PC that has another sound with that name.
		await using var other = await EditorPage.OpenAsync(Flight);
		other.Host.Sounds.Save("Gear.wav", [.._Wav, 1]);
		await other.DoAsync(ProfileEditor.ProfilePicker.ImportTitle);
		await other.GiveFileAsync("Macros.json", file);
		await other.UntilAsync(() => other.Host.Sounds.List().Length == 2);
		await other.UntilAsync(() => other.Host.Store.List().Any(profile => profile.Name == "Macros" && other.Host.Store.Read(profile.Id)?.Contains("Gear 2.wav", StringComparison.Ordinal) == true));
	}

	private const string Tool = """{ "kind": "startProgram", "program": "C:\\My tools\\tool.exe", "arguments": "-x" }""";

	[Fact]
	public async Task AProgram_IsAskedAbout_WithItsWholeCommand()
	{
		await using var page = await OpenAsync("");
		await page.ClickAsync("#macro-press-add");
		await page.FillAsync("#picker-text", "start a program");
		await page.PressAsync("Enter");
		await page.FillAsync("#picker-text", "tool.exe");
		Assert.Contains("whole path", page.Text("#picker"), StringComparison.Ordinal);
		await page.FillAsync("#picker-text", "\"C:\\My tools\\tool.exe\" -x");
		await page.PressAsync("Enter");
		Assert.Equal("May this profile start this program?", page.Text("#picker-asks"));
		Assert.Equal("\"C:\\My tools\\tool.exe\" -x", page.Text("#picker-quote"));
		// Nobody allows it with a second Enter.
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has("#programs-state") && Macro(page).OnPress is [StartProgramDto]);
		var command = Assert.Single(ProgramPermission.In(page.Host.Stored("macros")));
		Assert.Null(page.Host.Permissions.Find(command));

		await page.ClickAsync("#macro-press-0-allow");
		await page.ClickAsync(page.All("#pick-list .pick-row").First());
		await page.UntilAsync(() => page.Host.Permissions.Find(command) == true);
		Assert.False(page.Has("#programs-state"));
		Assert.Contains("It may start", page.Text("#macro-press-0-allowed"), StringComparison.Ordinal);
		Assert.Equal("C:\\My tools\\tool.exe", page.Text("#macro-press-0-path"));

		// Another command is another question.
		await page.EnterAsync("#macro-press-0-arguments", "-y");
		await page.UntilAsync(() => page.Has("#programs-state"));
		Assert.Contains("not start", page.Text("#macro-press-0-allowed"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AProgramThatIsRefused_IsNotAskedAboutAgain_AndCanBeAllowedLater()
	{
		await using var page = await OpenAsync(Tool);
		await page.UntilAsync(() => page.Has("#programs-state"));
		await page.ClickAsync("#programs-state");
		Assert.Contains("\"C:\\My tools\\tool.exe\" -x", page.Text("#programs"), StringComparison.Ordinal);
		// Without problems there is no heading for them.
		Assert.StartsWith("Programs to allow", Assert.Single(page.All(".problems-head")).Text, StringComparison.Ordinal);
		await page.ClickAsync("#program-refuse-0");
		await page.UntilAsync(() => !page.Has("#programs-state") && !page.Has("#programs"));
		Assert.False(page.Host.Permissions.Find(ProgramPermission.In(page.Host.Stored("macros"))[0]));
		await page.ClickAsync("main [data-route=mine]");
		Assert.Contains("don’t allow", page.Text("#macro-press-0-allowed"), StringComparison.Ordinal);
		Assert.True(page.Has("#macro-press-0-allow"));
	}

	[Fact]
	public async Task AButton_MovesTheMouse()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("main [data-route=mouse-left]");
		await page.ClickAsync("#origin-out");
		await page.FillAsync("#picker-text", "move the mouse");
		await page.PressAsync("Enter");
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.Text == "Right"));
		await page.EnterAsync("#p-speed", "800");
		await page.UntilAsync(() => page.Host.Stored("flight").Routes!.Value.OfType<ButtonRouteDto>().Single(static route => route.Id == "mouse-left").Target is MouseMoveTargetDto { Direction: 90, Speed: 800 });
		Assert.Contains("Move mouse right", page.Text("main [data-route=mouse-left]"), StringComparison.Ordinal);
	}

	private static async Task<(EditorPage Page, MadeUpListener Listener)> RecordAsync(string press = "")
	{
		var listener = new MadeUpListener();
		var host = new EditorHost(WithSteps(press)).With(Connected);
		host.Services = host.Services with { Listener = listener };
		var page = await OpenAsync(host);
		await page.ClickAsync("#macro-press-record");
		await page.UntilAsync(() => listener.IsListening && page.Text("#macro-recorder-title") == "Recording");
		return (page, listener);
	}

	[Fact]
	public async Task WhatIsPressed_BecomesSteps_AfterStop()
	{
		var (page, listener) = await RecordAsync("""{ "kind": "wait", "durationMs": 30 }""");
		await using var _ = page;
		await page.ClickAsync("#macro-recorder-times");
		Assert.True(page.Has("#macro-recorder"));
		listener.Key(NamedKey.A, true, 1000);
		listener.Key(NamedKey.A, false, 1080);
		await page.UntilAsync(() => page.Has("#macro-recorded") && page.Text("#macro-recorded").StartsWith('A'));
		await page.ClickAsync("#macro-recorder");
		Assert.True(page.Has("#macro-recorder"));
		await page.ClickAsync("#macro-recorder-stop");
		Assert.False(page.Has("#macro-recorder"));
		await page.UntilAsync(() => Macro(page).OnPress is [WaitDto, PressKeyDto, WaitDto { DurationMs: 80 }, ReleaseKeyDto]);
		Assert.False(listener.IsListening);
		Assert.Equal("macro-press-record", page.FocusedId);

		// All of it is one change.
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Macro(page).OnPress is [WaitDto]);
	}

	[Fact]
	public async Task ADeviceButton_IsWhatItDoesInThisMode()
	{
		var (page, listener) = await RecordAsync();
		await using var _ = page;
		// The trigger of the right stick fires, and its button 9 does nothing.
		listener.Press(2, 1);
		listener.Press(2, 1, isHeld: false);
		listener.Press(2, 9);
		listener.Press(2, 9, isHeld: false);
		await page.UntilAsync(() => page.Has(".macro-left-out"));
		Assert.EndsWith("Button 9 does nothing in this mode", page.Text(".macro-left-out"), StringComparison.Ordinal);
		Assert.DoesNotContain(",", page.Text("#macro-recorded"), StringComparison.Ordinal);
		await page.ClickAsync("#macro-recorder-stop");
		await page.UntilAsync(() => Macro(page).OnPress is [PressDto { Button: 1 }, WaitHeldDto, ReleaseDto { Button: 1 }]);
		Assert.Contains("Button 9 wasn’t recorded. It does nothing in this mode.", page.Text(".toasts"), StringComparison.Ordinal);
		Assert.False(page.Has(".toast.bad"));
	}

	[Fact]
	public async Task HoldingEscape_EndsIt()
	{
		var (page, listener) = await RecordAsync();
		await using var _ = page;
		listener.Key(NamedKey.B, true, 1000);
		listener.Key(NamedKey.B, false, 1050);
		listener.Key(NamedKey.Escape, true, 2000);
		await page.UntilAsync(() => !page.Has("#macro-recorder"));
		await page.UntilAsync(() => Macro(page).OnPress is [PressKeyDto, WaitHeldDto, ReleaseKeyDto]);
	}

	[Fact]
	public async Task WithoutAnybodyWhoListens_ItSaysSo()
	{
		await using var page = await OpenAsync("");
		await page.ClickAsync("#macro-press-record");
		await page.UntilAsync(() => page.Has("#macro-recorder-deaf"));
		await page.PressAsync("Escape");
		Assert.False(page.Has("#macro-recorder"));
	}

	[Theory]
	[InlineData("chain", "New macro…")]
	[InlineData("text to speech", "New macro…")]
	[InlineData("record", "New macro…")]
	public async Task TheSearch_KnowsItsWords(string word, string found)
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.PressAsync("Ctrl+k");
		await page.FillAsync("#search-text", word);
		Assert.Contains(page.All("#search-list .row"), row => row.Text.Contains(found, StringComparison.Ordinal));
	}

	[Fact]
	public async Task TheSearch_AddsAStepToTheMacroThatIsShown()
	{
		await using var page = await OpenAsync("");
		await page.DoAsync("Add step: wait for the next press");
		await page.UntilAsync(() => Macro(page).OnPress is [WaitForPressDto]);
	}
}
