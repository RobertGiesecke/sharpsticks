using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

public sealed class HeardListTests
{
	[Fact]
	public void OfSeveralButtons_TheNewestThatIsOnNow_IsMeant_ElseTheNewest()
	{
		var heard = new HeardList<string>();
		Press("26", 1, true);
		Press("26", 1, false);
		Press("27", 1, true);
		Assert.Equal("27", heard.Likely?.Item);

		// Away and back. Then a button that springs back while the switch stays on.
		Press("27", 1, false);
		Press("26", 2, true);
		Assert.Equal("26", heard.Likely?.Item);
		Press("5", 1, true);
		Assert.Equal("5", heard.Likely?.Item);
		Press("5", 1, false);
		Assert.Equal("26", heard.Likely?.Item);
		Press("26", 2, false);
		Assert.Equal("5", heard.Likely?.Item);

		void Press(string name, int presses, bool isHeld) => Assert.True(heard.Press(name, presses, () => name, isHeld));
	}

	[Fact]
	public void OneThatBlinks_KeepsItsPlace_AndIsOnInBetween()
	{
		var clock = new ManualTimers();
		var heard = new HeardList<string>(clock);
		var presses = 0;
		for (var time = 0; time < 3; time++)
		{
			heard.Press("55", ++presses, static () => "55", isHeld: true);
			clock.Pass(FromMilliseconds(100));
			heard.Press("55", presses, static () => "55");
			clock.Pass(FromMilliseconds(100));
			if (time == 1)
			{
				heard.Press("hat", 1, static () => "hat", isHeld: true);
			}
		}

		Assert.Equal("55", heard.Likely?.Item);
		Assert.Equal(["hat", "55"], heard.Entries.OrderByDescending(static entry => entry.Place).Select(static entry => entry.Item));
		clock.Pass(FromSeconds(1));
		Assert.Equal("hat", heard.Likely?.Item);
	}

	[Fact]
	public void WhatMayHaveBeenOn_IsListedLast_AndNotMeant_UntilItIsLetGo()
	{
		var heard = new HeardList<string>();
		Assert.True(heard.Press("36", 0, static () => "36", isHeld: true, isUnsure: true));
		Assert.False(heard.Press("36", 0, static () => "36", isHeld: true, isUnsure: true));
		Assert.Equal(("36", true), (heard.Likely?.Item, heard.Likely?.IsUnsure));
		heard.Press("5", 1, static () => "5", isHeld: true);
		Assert.Equal(["5", "36"], heard.Listed.Select(static entry => entry.Item));
		heard.Press("5", 1, static () => "5");

		heard.Press("36", 1, static () => "36");
		Assert.Equal(("36", false), (heard.Likely?.Item, heard.Likely?.IsUnsure));
	}

	private readonly HeardList<string> _List = new();

	private readonly Dictionary<string, int> _Presses = [];

	private bool Pressed(string key)
	{
		_Presses[key] = _Presses.GetValueOrDefault(key) + 1;
		return _List.Press(key, _Presses[key], () => key);
	}

	[Fact]
	public void TheyStayInTheOrderTheyCame_AlsoWhenOneReactsAgain()
	{
		Pressed("a");
		_List.Move("x", 0.1, () => "x");
		Pressed("b");

		Assert.True(Pressed("a"));
		Assert.True(_List.Move("x", 0.3, () => "x"));

		Assert.Equal(["a", "x", "b"], _List.Entries.Select(static entry => entry.Item));
	}

	[Fact]
	public void TheButtonPressedLast_IsLikely_UnlessAnAxisWentFar()
	{
		Pressed("a");
		Pressed("b");
		_List.Move("x", 0.39, () => "x");
		Assert.Equal("b", _List.Likely!.Item);

		Pressed("a");
		Assert.Equal("a", _List.Likely!.Item);

		_List.Move("y", HeardList<string>.Meant, () => "y");
		Assert.Equal("y", _List.Likely!.Item);

		_List.Move("x", 0.9, () => "x");
		Assert.Equal("x", _List.Likely!.Item);
	}

	[Fact]
	public void WithoutAButton_TheAxisThatWentFurthest_IsLikely()
	{
		_List.Move("x", 0.05, () => "x");
		_List.Move("y", 0.2, () => "y");

		Assert.Equal("y", _List.Likely!.Item);
		Assert.Null(new HeardList<string>().Likely);
	}

	[Fact]
	public void TheSamePressFromTwoSources_CountsOnce_AndAnAxisNeverGoesBack()
	{
		Assert.True(_List.Press("a", 1, () => "a"));
		Assert.False(_List.Press("a", 1, () => "a"));
		Assert.True(_List.Move("x", 0.5, () => "x"));
		Assert.False(_List.Move("x", 0.2, () => "x"));

		Assert.Equal(0.5, _List.Entries[1].Amount);
	}

	[Fact]
	public void WhatIsNoAnswer_IsAskedAboutOnce()
	{
		var asked = 0;
		Assert.False(_List.Press("a", 1, () => { asked++; return null; }));
		Assert.False(_List.Press("a", 2, () => { asked++; return null; }));

		Assert.Equal((1, 0), (asked, _List.Entries.Count));
	}

	[Fact]
	public void Clear_ForgetsEverything()
	{
		Pressed("a");

		_List.Clear();

		Assert.Empty(_List.Entries);
		Assert.True(_List.Press("a", 1, () => "a"));
	}
}

/// <summary>Which keys and mouse buttons are answers, by where the focus is.</summary>
public sealed class ListenRuleTests
{
	private static RuntimeControl Key(int usage) => new(RuntimeControlKind.Key, 0, usage);
	private static RuntimeControl Mouse(int button) => new(RuntimeControlKind.MouseButton, 0, button);

	private const int A = 0x04, F5 = 0x3E, Space = 0x2C, Backspace = 0x2A, Z = 0x1D, K = 0x0E;
	private const int LeftCtrl = 0xE0, LeftShift = 0xE1, LeftAlt = 0xE2, LeftGui = 0xE3, RightAlt = 0xE6, RightGui = 0xE7;

	[Theory]
	[InlineData(A)]
	[InlineData(F5)]
	[InlineData(Space)]
	[InlineData(Backspace)]
	[InlineData(LeftCtrl)]
	[InlineData(LeftShift)]
	[InlineData(LeftAlt)]
	public void AKey_Counts_InThePageAndInAnotherWindow_ButNotWhileAnotherFieldIsTypedIn(int usage)
	{
		Assert.True(ListenRule.Counts(Key(usage), PageFocus.Away));
		Assert.True(ListenRule.Counts(Key(usage), PageFocus.Page));
		Assert.False(ListenRule.Counts(Key(usage), PageFocus.OtherField));
	}

	[Theory]
	[InlineData(0x28)] // Enter
	[InlineData(0x58)] // Enter of the number pad
	[InlineData(0x29)] // Escape
	[InlineData(0x2B)] // Tab
	[InlineData(0x3B)] // F2
	[InlineData(0x4F)] // Right
	[InlineData(0x50)] // Left
	[InlineData(0x51)] // Down
	[InlineData(0x52)] // Up
	public void WhatThePageUsesItself_CountsOnlyInAnotherWindow(int usage)
	{
		Assert.True(ListenRule.Counts(Key(usage), PageFocus.Away));
		Assert.False(ListenRule.Counts(Key(usage), PageFocus.Page));
		Assert.False(ListenRule.Counts(Key(usage), PageFocus.OtherField));
	}

	[Theory]
	[InlineData(K)]
	[InlineData(Z)]
	[InlineData(0x1C)] // Y
	[InlineData(0x09)] // F
	[InlineData(LeftShift)]
	public void AShortcutWithCtrl_CountsOnlyInAnotherWindow(int usage)
	{
		Assert.True(ListenRule.Counts(Key(usage), PageFocus.Away, ListenHeld.Ctrl));
		Assert.False(ListenRule.Counts(Key(usage), PageFocus.Page, ListenHeld.Ctrl));
	}

	[Theory]
	[InlineData(PageFocus.Away)]
	[InlineData(PageFocus.Page)]
	public void WhatIsPressedWithAlt_AndTheWindowsKeyWithAllThatGoesWithIt_NeverCount(PageFocus focus)
	{
		// Alt and Tab, Alt and Left, AltGr and Q.
		Assert.False(ListenRule.Counts(Key(0x2B), focus, ListenHeld.Alt));
		Assert.False(ListenRule.Counts(Key(0x50), focus, ListenHeld.Alt));
		Assert.False(ListenRule.Counts(Key(0x14), focus, ListenHeld.Alt));
		Assert.False(ListenRule.Counts(Key(LeftGui), focus));
		Assert.False(ListenRule.Counts(Key(RightGui), focus));
		Assert.False(ListenRule.Counts(Key(0x07), focus, ListenHeld.System));

		// Alt by itself is a key like another, also the second one while the first is down.
		Assert.True(ListenRule.Counts(Key(RightAlt), focus, ListenHeld.Alt));
	}

	[Theory]
	[InlineData(1, false)] // left: presses what is under it
	[InlineData(2, true)]
	[InlineData(3, true)]
	[InlineData(4, false)] // back
	[InlineData(5, false)] // forward
	public void OfTheMouse_TheRightAndTheMiddleButtonCountInThePage_AndAllInAnotherWindow(int button, bool inPage)
	{
		Assert.True(ListenRule.Counts(Mouse(button), PageFocus.Away));
		Assert.Equal(inPage, ListenRule.Counts(Mouse(button), PageFocus.Page));
		Assert.False(ListenRule.Counts(Mouse(button), PageFocus.OtherField));
	}
}

public sealed class ListenClientTests
{
	private const string Listening =
		"""
		{ "type": "listen.listening", "round": 3, "system": "windows", "devices": [
		  { "productName": "Stick", "instanceGuid": "e5521c10-e31a-11f0-8003-444553540000", "axes": ["x","y"], "buttonCount": 8, "number": 0 },
		  { "productName": "Pedals", "instanceGuid": "c4d7e930-e0b2-11f0-8001-444553540000", "axes": ["z"], "buttonCount": 0, "number": 4 } ] }
		""";

	private PageFocus _Focus = PageFocus.Away;
	private int _Changes;
	private readonly ManualTimers _Clock = new();

	private bool _HasFocus
	{
		set => _Focus = value ? PageFocus.Page : PageFocus.Away;
	}

	private ListenClient Client()
	{
		// Not connected: what it asks goes nowhere.
		var client = new ListenClient(new HostConnection(), () => _Focus, _Clock);
		client.Changed += () => _Changes++;
		return client;
	}

	private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

	private static JsonElement Button(int round, int candidate, int device, int button, int presses = 1) => Json(
		$$"""{ "type": "listen.candidate", "round": {{round}}, "candidate": {{candidate}}, "device": { "number": {{device}}, "productName": "?" }, "control": { "kind": "button", "button": {{button}} }, "held": true, "presses": {{presses}}, "t": 12.5 }""");

	private static JsonElement Axis(int round, int candidate, int device, string axis, double travel) => Json(
		$$"""{ "type": "listen.candidate", "round": {{round}}, "candidate": {{candidate}}, "device": { "number": {{device}}, "productName": "?" }, "control": { "kind": "axis", "axis": "{{axis}}" }, "travel": {{travel.ToString(System.Globalization.CultureInfo.InvariantCulture)}}, "t": 12.5 }""");

	private static JsonElement Key(int candidate, int presses, string key = "F5", bool held = true) => Json(
		$$"""{ "type": "listen.candidate", "round": 3, "candidate": {{candidate}}, "control": { "kind": "key", "key": "{{key}}" }, "held": {{(held ? "true" : "false")}}, "presses": {{presses}}, "t": 1 }""");

	private static JsonElement Mouse(int candidate, int presses, string button = "left") => Json(
		$$"""{ "type": "listen.candidate", "round": 3, "candidate": {{candidate}}, "control": { "kind": "mouseButton", "button": "{{button}}" }, "held": true, "presses": {{presses}}, "t": 1 }""");

	/// <summary>Time goes by, and the client looks as often as it does in the page.</summary>
	private void Wait(ListenClient client, double ms)
	{
		for (var left = ms; left > 0; left -= 50)
		{
			_Clock.Pass(FromMilliseconds(50));
			client.Settle();
		}
	}

	private ListenClient Listening_(bool hasFocus)
	{
		_HasFocus = hasFocus;
		var client = Client();
		client.OnListening(Json(Listening));
		Wait(client, 1000);
		return client;
	}

	[Fact]
	public void ItListens_OnceTheAppSaysWhatTo()
	{
		using var client = Client();
		Assert.Equal((ListenState.Starting, null), (client.State, client.Devices));

		client.OnListening(Json(Listening));

		Assert.Equal((ListenState.Listening, 2, "windows", 1), (client.State, client.Devices!.Devices!.Value.Length, client.Devices.System, _Changes));
	}

	[Fact]
	public void ACandidate_IsKeptWithItsDevice_AndChangesInPlace()
	{
		using var client = Client();
		client.OnListening(Json(Listening));

		client.OnCandidate(Button(3, 1, 0, 5));
		client.OnCandidate(Axis(3, 2, 4, "z", 0.1));
		client.OnCandidate(Axis(3, 2, 4, "z", 0.6));

		Assert.Equal([("Stick", true, null), ("Pedals", false, 0.6)],
			client.Heard.Select(static heard => (heard.Device!.ProductName, heard.IsButton, heard.Candidate.Travel)));
		Assert.Equal(new RuntimeControl(RuntimeControlKind.Axis, 4, (int)SharpSticks.InputAbstractions.Axis.Z), client.Last!.Control);
	}

	[Fact]
	public void WhatBelongsToAnotherRound_OrToNoDevice_IsDropped()
	{
		using var client = Client();
		client.OnCandidate(Button(3, 1, 0, 5));
		client.OnListening(Json(Listening));

		client.OnCandidate(Button(2, 1, 0, 5));
		client.OnCandidate(Button(3, 1, 9, 5));
		client.OnCandidate(Json("""{ "type": "listen.candidate" }"""));

		Assert.Empty(client.Heard);
	}

	[Fact]
	public void Clear_DropsWhatIsStillOnItsWay_UntilTheAppListensAnew()
	{
		using var client = Client();
		client.OnListening(Json(Listening));
		client.OnCandidate(Button(3, 1, 0, 5));

		client.Clear();
		client.OnCandidate(Button(3, 2, 0, 6));
		Assert.Empty(client.Heard);
		Assert.Null(client.Last);

		client.OnListening(Json(Listening.Replace("\"round\": 3", "\"round\": 4")));
		client.OnCandidate(Button(4, 1, 0, 6));
		Assert.Single(client.Heard);
	}

	[Fact]
	public void AKey_IsAnAnswer_InThePageAndInAnotherWindow_AfterAMoment()
	{
		using var client = Listening_(hasFocus: true);

		client.OnCandidate(Key(1, 1));
		Assert.Empty(client.Heard);
		Wait(client, 300);
		Assert.Equal((null, 1), (client.Heard[0].Device, client.Heard[0].Candidate.Presses));

		_HasFocus = false;
		Wait(client, 1000);
		client.OnCandidate(Key(1, 2));
		Wait(client, 300);
		Assert.Equal(2, Assert.Single(client.Heard).Candidate.Presses);
	}

	[Fact]
	public void AKeyTypedIntoAnotherField_IsNoAnswer_AndIsNotCountedLater()
	{
		using var client = Listening_(hasFocus: true);

		_Focus = PageFocus.OtherField;
		client.OnCandidate(Key(1, 1, "A"));
		client.OnCandidate(Key(1, 2, "A"));
		Wait(client, 1000);
		Assert.Empty(client.Heard);

		_Focus = PageFocus.Page;
		client.OnCandidate(Key(1, 3, "A"));
		Wait(client, 300);
		Assert.Equal(1, Assert.Single(client.Heard).Candidate.Presses);
	}

	[Theory]
	[InlineData("Tab")]
	[InlineData("Enter")]
	[InlineData("Escape")]
	[InlineData("ArrowUp")]
	[InlineData("KeypadEnter")]
	[InlineData("F2")]
	public void WhatThePageUsesItself_IsNoAnswerInThePage_ButInAnotherWindow(string key)
	{
		using var client = Listening_(hasFocus: true);

		client.OnCandidate(Key(1, 1, key));
		Wait(client, 1000);
		Assert.Empty(client.Heard);

		_HasFocus = false;
		Wait(client, 1000);
		client.OnCandidate(Key(1, 2, key));
		Wait(client, 300);
		Assert.Equal(1, Assert.Single(client.Heard).Candidate.Presses);
	}

	[Theory]
	[InlineData("Tab", true)]
	[InlineData("Enter", true)]
	[InlineData("ArrowUp", true)]
	[InlineData("F2", true)]
	[InlineData("A", true)]
	[InlineData("LeftGui", false)]
	[InlineData("Escape", false)]
	public void WhereOneKeyIsAskedFor_ThoseOfThePageCountToo_ExceptEscape(string key, bool counts)
	{
		_HasFocus = true;
		using var client = new ListenClient(new HostConnection(), () => _Focus, _Clock) { TakesPageKeys = true };
		client.OnListening(Json(Listening));

		client.OnCandidate(Key(1, 1, key));
		Wait(client, 1000);

		Assert.Equal(counts ? 1 : 0, client.Heard.Count);
	}

	[Fact]
	public void AShortcutWithCtrl_IsNoAnswerInThePage_AndCtrlByItselfIs()
	{
		using var client = Listening_(hasFocus: true);

		client.OnCandidate(Key(1, 1, "LeftControl"));
		Wait(client, 500);
		client.OnCandidate(Key(2, 1, "Z"));
		Wait(client, 100);
		client.OnCandidate(Key(2, 1, "Z", held: false));
		client.OnCandidate(Key(1, 1, "LeftControl", held: false));
		Wait(client, 1000);
		Assert.Empty(client.Heard);

		// By itself it shows once it is let go, because until then another key may follow.
		client.OnCandidate(Key(1, 2, "LeftControl"));
		Wait(client, 1000);
		Assert.Empty(client.Heard);
		client.OnCandidate(Key(1, 2, "LeftControl", held: false));
		Wait(client, 50);
		Assert.Equal(0xE0, Assert.Single(client.Heard).Control.Number);
	}

	[Fact]
	public void ShiftForACapitalLetter_IsNoAnswerInThePage_AndTheLetterIs()
	{
		using var client = Listening_(hasFocus: true);

		client.OnCandidate(Key(1, 1, "LeftShift"));
		Wait(client, 100);
		client.OnCandidate(Key(2, 1, "T"));
		Wait(client, 100);
		client.OnCandidate(Key(2, 1, "T", held: false));
		client.OnCandidate(Key(1, 1, "LeftShift", held: false));
		Wait(client, 1000);

		Assert.Equal(0x17, Assert.Single(client.Heard).Control.Number);
	}

	[Fact]
	public void InAnotherWindow_CtrlAndShiftCountWithWhatIsPressedWithThem()
	{
		using var client = Listening_(hasFocus: false);

		client.OnCandidate(Key(1, 1, "LeftControl"));
		client.OnCandidate(Key(2, 1, "LeftShift"));
		Wait(client, 100);
		client.OnCandidate(Key(3, 1, "W"));
		Wait(client, 300);

		Assert.Equal([0xE0, 0xE1, 0x1A], client.Heard.Select(static heard => heard.Control.Number));
	}

	[Fact]
	public void InThePage_TheRightAndTheMiddleButtonAreAnswers_AndTheOthersPressWhatIsThere()
	{
		using var client = Listening_(hasFocus: true);

		client.OnCandidate(Mouse(1, 1));
		client.OnCandidate(Mouse(2, 1, "x1"));
		client.OnCandidate(Mouse(3, 1, "x2"));
		Wait(client, 1000);
		Assert.Empty(client.Heard);

		client.OnCandidate(Mouse(4, 1, "right"));
		client.OnCandidate(Mouse(5, 1, "middle"));
		Wait(client, 300);
		Assert.Equal([2, 3], client.Heard.Select(static heard => heard.Control.Number));
	}

	[Fact]
	public void AKeyPressedAMomentBeforeTheFocusLeaves_IsNoAnswer()
	{
		using var client = Listening_(hasFocus: true);

		client.OnCandidate(Key(1, 1));
		Wait(client, 100);
		_HasFocus = false;
		Wait(client, 1000);

		Assert.Empty(client.Heard);
	}

	[Fact]
	public void TheClickThatLeavesThePage_AndTheOneThatComesBack_AreNoAnswers()
	{
		using var client = Listening_(hasFocus: true);

		// The app reports the click on another window a moment after the focus is gone.
		_HasFocus = false;
		Wait(client, 50);
		client.OnCandidate(Mouse(1, 1));
		Wait(client, 1000);
		Assert.Empty(client.Heard);

		// And the click on the page before the browser says that it has the focus.
		client.OnCandidate(Mouse(1, 2));
		Wait(client, 100);
		_HasFocus = true;
		Wait(client, 1000);
		Assert.Empty(client.Heard);

		_HasFocus = false;
		Wait(client, 1000);
		client.OnCandidate(Mouse(1, 3));
		Wait(client, 300);
		Assert.Equal(1, Assert.Single(client.Heard).Candidate.Presses);
	}

	[Fact]
	public void AltAndTab_AreTheWayToAnotherWindow_HoweverLongTheyTake()
	{
		using var client = Listening_(hasFocus: false);

		client.OnCandidate(Key(1, 1, "LeftAlt"));
		Wait(client, 2000);
		Assert.Empty(client.Heard);
		client.OnCandidate(Key(2, 1, "Tab"));
		Wait(client, 2000);
		client.OnCandidate(Key(2, 1, "Tab", held: false));
		client.OnCandidate(Key(1, 1, "LeftAlt", held: false));
		Wait(client, 2000);

		Assert.Empty(client.Heard);
	}

	[Fact]
	public void AltByItself_IsAnAnswer_OnceItIsLetGo()
	{
		using var client = Listening_(hasFocus: false);

		client.OnCandidate(Key(1, 1, "LeftAlt"));
		Wait(client, 1000);
		Assert.Empty(client.Heard);
		client.OnCandidate(Key(1, 1, "LeftAlt", held: false));
		Wait(client, 150);
		client.OnCandidate(Key(2, 1, "Tab"));
		Wait(client, 300);

		Assert.Equal([0xE2, 0x2B], client.Heard.Select(static heard => heard.Control.Number));
	}

	[Fact]
	public void TheWindowsKey_AndWhatIsPressedWithIt_AreNoAnswers()
	{
		using var client = Listening_(hasFocus: false);

		client.OnCandidate(Key(1, 1, "LeftGui"));
		client.OnCandidate(Key(2, 1, "D"));
		Wait(client, 1000);

		Assert.Empty(client.Heard);
	}

	[Fact]
	public void Clear_ForgetsWhatWaits()
	{
		using var client = Listening_(hasFocus: false);
		client.OnCandidate(Key(1, 1));

		client.Clear();
		client.OnListening(Json(Listening.Replace("\"round\": 3", "\"round\": 4")));
		Wait(client, 1000);

		Assert.Empty(client.Heard);
	}

	[Fact]
	public void AFailure_IsSaid_AndStoppingIsNone()
	{
		using var client = Client();
		client.OnListening(Json(Listening));

		client.OnEnded(Json("""{ "type": "listen.ended", "reason": "stopped" }"""));
		Assert.Equal(ListenState.Listening, client.State);

		client.OnEnded(Json("""{ "type": "listen.ended", "reason": "failed", "message": "No device can be opened." }"""));
		Assert.Equal((ListenState.Failed, "No device can be opened."), (client.State, client.Failure));
	}

	[Fact]
	public void TheSameDevice_IsFoundInAnotherList()
	{
		var one = new ConnectedDevice { ProductName = "Stick", InstanceGuid = Guid.Parse("e5521c10-e31a-11f0-8003-444553540000"), Number = 0 };

		Assert.True(ListenClient.IsSame(one, one with { Number = 3 }));
		Assert.False(ListenClient.IsSame(one, one with { InstanceGuid = Guid.NewGuid() }));
		Assert.True(ListenClient.IsSame(one with { InstanceGuid = null }, one with { InstanceGuid = null }));
		Assert.False(ListenClient.IsSame(one with { InstanceGuid = null }, one with { InstanceGuid = null, Number = 1 }));
	}
}

public sealed class JustUsedTests
{
	private readonly JustUsed _Used = new();
	private readonly LiveControl _Button = new("device/stick", "Button 1") { Button = 1, Value = 0.0 };
	private readonly LiveControl _Switch = new("device/stick", "Button 2") { Button = 2, Value = 1.0 };
	private readonly LiveControl _Axis = new("device/stick", "X") { Axis = SharpSticks.InputAbstractions.Axis.X, Value = 0.1 };
	private readonly LiveControl _Key = new("keyboard", "F5") { Value = 0.0 };
	private readonly List<(LiveControl Control, int Presses)> _Pressed = [];
	private readonly Dictionary<LiveControl, double> _Moved = new(ReferenceEqualityComparer.Instance);
	private TimeSpan _Now = FromSeconds(100);

	private void Look(int milliseconds = 20, int times = 1)
	{
		for (var count = 0; count < times; count++)
		{
			_Now += FromMilliseconds(milliseconds);
			_Used.Update([_Button, _Switch, _Axis, _Key], _Now, (control, did) =>
			{
				var presses = did.Presses;
				// A release is told too, with the same number.
				if (!_Pressed.Contains((control, presses)))
				{
					_Pressed.Add((control, presses));
				}
			}, (control, amount) => _Moved[control] = amount);
		}
	}

	[Fact]
	public void APress_IsFound_AndASwitchThatIsOn_OnlyAfterItWasOff()
	{
		Look();

		_Button.Value = 1.0;
		Look();
		_Switch.Value = 0.0;
		Look();
		_Switch.Value = 1.0;
		_Key.Value = 1.0;
		Look();
		_Button.Value = 0.0;
		Look();
		_Button.Value = 1.0;
		Look(times: 5);

		Assert.Equal([(_Button, 1), (_Switch, 1), (_Button, 2)], _Pressed);
	}

	[Fact]
	public void AnAxis_CountsFromWhereItRested_AndBySharesOfItsTravel()
	{
		Look(times: 12);
		Assert.Empty(_Moved);

		_Axis.Value = 0.7;
		Look(times: 4);

		Assert.Equal(0.3, _Moved[_Axis], 3);
	}

	[Fact]
	public void Clear_StartsAgainFromWhatIsHeldAndWhereTheAxesAre()
	{
		Look(times: 12);
		_Axis.Value = 0.7;
		_Button.Value = 1.0;
		Look(times: 4);
		_Pressed.Clear();
		_Moved.Clear();

		_Used.Clear(_Now);
		Look(times: 12);

		Assert.Empty(_Pressed);
		Assert.Empty(_Moved);
	}
}
