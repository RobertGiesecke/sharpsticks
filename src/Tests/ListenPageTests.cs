using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

public sealed class HeardListTests
{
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

public sealed class ListenClientTests
{
	private const string Listening =
		"""
		{ "type": "listen.listening", "round": 3, "system": "windows", "devices": [
		  { "productName": "Stick", "instanceGuid": "e5521c10-e31a-11f0-8003-444553540000", "axes": ["x","y"], "buttonCount": 8, "number": 0 },
		  { "productName": "Pedals", "instanceGuid": "c4d7e930-e0b2-11f0-8001-444553540000", "axes": ["z"], "buttonCount": 0, "number": 4 } ] }
		""";

	private bool _HasFocus;
	private int _Changes;
	private double _Now;

	private ListenClient Client()
	{
		// Not connected: what it asks goes nowhere.
		var client = new ListenClient(new HostConnection(), () => _HasFocus, () => FromMilliseconds(_Now));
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

	private static JsonElement Mouse(int candidate, int presses) => Json(
		$$"""{ "type": "listen.candidate", "round": 3, "candidate": {{candidate}}, "control": { "kind": "mouseButton", "button": "left" }, "held": true, "presses": {{presses}}, "t": 1 }""");

	/// <summary>Time goes by, and the client looks as often as it does in the page.</summary>
	private void Wait(ListenClient client, double ms)
	{
		for (var end = _Now + ms; _Now < end;)
		{
			_Now += 50;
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
	public void AKeyThatThePageGotItself_IsNoAnswer()
	{
		using var client = Listening_(hasFocus: true);

		client.OnCandidate(Key(1, 1));
		Wait(client, 1000);
		Assert.Empty(client.Heard);

		_HasFocus = false;
		Wait(client, 1000);
		client.OnCandidate(Key(1, 2));
		Assert.Empty(client.Heard);
		Wait(client, 300);

		Assert.Equal((null, 1), (client.Heard[0].Device, client.Heard[0].Candidate.Presses));
		client.OnCandidate(Key(1, 3));
		Wait(client, 300);
		Assert.Equal(2, Assert.Single(client.Heard).Candidate.Presses);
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
			_Used.Update([_Button, _Switch, _Axis, _Key], _Now, (control, presses) =>
			{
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
