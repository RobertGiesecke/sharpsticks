using SharpSticks.Profiles;

namespace SharpSticks.Tests;

public sealed class ListenDetectorTests
{
	private static readonly RuntimeControl X = new(RuntimeControlKind.Axis, 0, (int)Axis.X);
	private static readonly RuntimeControl Y = new(RuntimeControlKind.Axis, 0, (int)Axis.Y);
	private static readonly RuntimeControl Button5 = new(RuntimeControlKind.Button, 0, 5);

	private readonly ListenDetector _Detector = new([RuntimeControlKind.Axis, RuntimeControlKind.Button]);
	private readonly List<ListenCandidate> _Due = [];

	private static TimeSpan Ms(double ms) => FromMilliseconds(ms);

	private List<ListenCandidate> Collect(double ms)
	{
		_Due.Clear();
		_Detector.Collect(Ms(ms), _Due);
		return [.._Due];
	}

	/// <summary>Holds an axis still from the start of the round until the baseline is taken.</summary>
	private void Rest(RuntimeControl axis, double position, double noise = 0)
	{
		for (var ms = 0; ms <= 160; ms += 10)
		{
			_Detector.Axis(axis, position + (ms / 10 % 2 == 0 ? noise : -noise), Ms(ms));
		}
	}

	[Fact]
	public void AButton_CountsWhenItGoesDown()
	{
		_Detector.Restart(Zero);

		_Detector.Button(Button5, true, Ms(20));

		var found = Assert.Single(Collect(20));
		Assert.Equal((1, 1, Button5, true, 1, Ms(20)), (found.Round, found.Number, found.Control, found.Held, found.Presses, found.At));
		Assert.Null(found.Travel);
	}

	[Fact]
	public void AButtonHeldAtTheStart_HasToBeReleasedFirst()
	{
		_Detector.Restart(Zero);
		_Detector.Held(Button5);

		_Detector.Button(Button5, true, Ms(10));
		Assert.Empty(Collect(10));

		_Detector.Button(Button5, false, Ms(20));
		_Detector.Button(Button5, true, Ms(30));
		Assert.Equal(1, Assert.Single(Collect(30)).Presses);
	}

	[Fact]
	public void Releasing_IsAnUpdateOfTheSameCandidate_AndTheTimeStaysThatOfThePress()
	{
		_Detector.Restart(Zero);
		_Detector.Button(Button5, true, Ms(10));
		Collect(10);

		_Detector.Button(Button5, false, Ms(100));

		var update = Assert.Single(Collect(100));
		Assert.Equal((1, false, 1, Ms(10)), (update.Number, update.Held, update.Presses, update.At));
	}

	[Fact]
	public void AnAxis_NeedsTwoPercentForThirtyMilliseconds()
	{
		_Detector.Restart(Zero);
		Rest(X, 0.5);

		_Detector.Axis(X, 0.515, Ms(170));
		_Detector.Axis(X, 0.515, Ms(250));
		Assert.Empty(Collect(250));

		_Detector.Axis(X, 0.53, Ms(260));
		_Detector.Axis(X, 0.53, Ms(280));
		Assert.Empty(Collect(280));

		_Detector.Axis(X, 0.54, Ms(290));
		var found = Assert.Single(Collect(290));
		Assert.Equal(0.04, found.Travel!.Value, 3);
	}

	[Fact]
	public void AJump_ThatIsGoneAgain_IsNoise()
	{
		_Detector.Restart(Zero);
		Rest(X, 0.5);

		_Detector.Axis(X, 0.9, Ms(170));
		_Detector.Axis(X, 0.5, Ms(180));
		_Detector.Axis(X, 0.9, Ms(215));
		_Detector.Axis(X, 0.5, Ms(225));

		Assert.Empty(Collect(300));
	}

	[Fact]
	public void ANoisyAxis_NeedsThreeTimesItsNoise()
	{
		_Detector.Restart(Zero);
		Rest(X, 0.5, noise: 0.01);

		// Its spread is 0.02, so the limit is 0.06.
		_Detector.Axis(X, 0.55, Ms(170));
		_Detector.Axis(X, 0.55, Ms(260));
		Assert.Empty(Collect(260));

		_Detector.Axis(X, 0.57, Ms(270));
		_Detector.Axis(X, 0.57, Ms(300));
		Assert.Single(Collect(300));
	}

	[Fact]
	public void AnAxisThatMovesAtTheStart_IsMeasuredOnceItIsStill()
	{
		// Such as a stick that is let go while the round begins.
		_Detector.Restart(Zero);
		for (var ms = 0; ms <= 100; ms += 10)
		{
			_Detector.Axis(X, 0.95 - ms * 0.0045, Ms(ms));
		}

		for (var ms = 110; ms <= 300; ms += 10)
		{
			_Detector.Axis(X, 0.5, Ms(ms));
		}

		Assert.Empty(Collect(300));
		_Detector.Axis(X, 0.9, Ms(310));
		_Detector.Axis(X, 0.9, Ms(340));
		Assert.Equal(0.4, Assert.Single(Collect(340)).Travel!.Value, 1);
	}

	[Fact]
	public void Travel_NeverShrinks_AndALeverFromEndToEndGivesOne()
	{
		_Detector.Restart(Zero);
		Rest(X, 0.0);
		_Detector.Axis(X, 1.0, Ms(170));
		_Detector.Axis(X, 1.0, Ms(200));
		Assert.Equal(1.0, Assert.Single(Collect(200)).Travel);

		_Detector.Axis(X, 0.2, Ms(300));

		Assert.Empty(Collect(300));
	}

	[Fact]
	public void AnAxis_ThatIsMovedBeforeTheSecondLook_IsFound()
	{
		// On a busy PC the thread that looks can be without a turn for longer than the time of measuring.
		_Detector.Restart(Zero);
		_Detector.Axis(X, 0.5, Zero);

		_Detector.Axis(X, 1.0, Ms(300));
		_Detector.Axis(X, 1.0, Ms(340));

		Assert.Equal(0.5, Assert.Single(Collect(340)).Travel!.Value, 3);
	}

	[Fact]
	public void ADeviceThatSaidNothingAtFirst_StartsFromWhereItIs()
	{
		_Detector.Restart(Zero);

		_Detector.Axis(X, 0.8, Ms(500));
		_Detector.Axis(X, 0.8, Ms(600));
		Assert.Empty(Collect(600));

		_Detector.Axis(X, 0.3, Ms(610));
		_Detector.Axis(X, 0.3, Ms(640));
		Assert.Equal(0.5, Assert.Single(Collect(640)).Travel!.Value, 3);
	}

	[Fact]
	public void Updates_AreAtMostTwentyASecond_AndTheLastValueFollows()
	{
		_Detector.Restart(Zero);
		Rest(X, 0.0);
		_Detector.Axis(X, 0.1, Ms(170));
		_Detector.Axis(X, 0.1, Ms(200));
		Assert.Single(Collect(200));

		var sent = 0;
		for (var ms = 201; ms <= 400; ms++)
		{
			_Detector.Axis(X, 0.1 + (ms - 200) * 0.001, Ms(ms));
			sent += Collect(ms).Count;
		}

		Assert.Equal(4, sent);

		// Nothing moves anymore, and the value of the last look is still owed.
		_Detector.Axis(X, 0.35, Ms(401));
		Assert.Empty(Collect(410));
		Assert.Equal(0.35, Assert.Single(Collect(450)).Travel!.Value, 3);
	}

	[Fact]
	public void Candidates_AreNumberedInTheOrderTheyReact()
	{
		_Detector.Restart(Zero);
		Rest(Y, 0.5);
		_Detector.Button(Button5, true, Ms(170));
		_Detector.Axis(Y, 0.6, Ms(180));
		_Detector.Axis(Y, 0.6, Ms(215));

		Assert.Equal([(1, Button5), (2, Y)], Collect(215).Select(static found => (found.Number, found.Control)));
	}

	[Fact]
	public void Restart_ForgetsEverything_AndRaisesTheRound()
	{
		_Detector.Restart(Zero);
		Rest(X, 0.2);
		_Detector.Button(Button5, true, Ms(170));
		Collect(170);

		_Detector.Restart(Ms(1000));
		_Detector.Held(Button5);
		for (var ms = 1000; ms <= 1200; ms += 10)
		{
			// Where the lever is now is where it starts.
			_Detector.Axis(X, 0.9, Ms(ms));
		}

		Assert.Empty(Collect(1200));
		_Detector.Button(Button5, false, Ms(1210));
		_Detector.Button(Button5, true, Ms(1220));
		var found = Assert.Single(Collect(1220));
		Assert.Equal((2, 1, 1), (found.Round, found.Number, found.Presses));
	}

	[Fact]
	public void WhatIsNotAccepted_IsIgnored()
	{
		var buttons = new ListenDetector([RuntimeControlKind.Button]);
		buttons.Restart(Zero);

		buttons.Axis(X, 0.0, Ms(200));
		buttons.Axis(X, 1.0, Ms(300));
		buttons.Axis(X, 1.0, Ms(400));
		buttons.Button(new(RuntimeControlKind.Key, 0, 4), true, Ms(400));

		buttons.Collect(Ms(400), _Due);
		Assert.Empty(_Due);
	}

	[Fact]
	public void TheMouse_ReportsCounts()
	{
		var mouse = new ListenDetector([RuntimeControlKind.MouseAxis]);
		var wheel = new RuntimeControl(RuntimeControlKind.MouseAxis, 0, (int)MouseAxis.Wheel);
		mouse.Restart(Zero);
		mouse.Counts(wheel, 1200, Ms(10));
		mouse.Collect(Ms(10), _Due);
		Assert.Empty(_Due);

		mouse.Counts(wheel, 1080, Ms(20));

		mouse.Collect(Ms(20), _Due);
		Assert.Equal((120L, null), (Assert.Single(_Due).Counts, _Due[0].Travel));
	}
}

public sealed class ListenLoopTests
{
	private static readonly Guid Product = ProductGuidEncoder.Encode(0x3344, 0x80CB);
	private static readonly Guid Instance = Guid.Parse("e5521c10-e31a-11f0-8003-444553540000");

	private readonly FakeJoystickDevice _Stick = new(7, "LEFT VPC Stick", [Axis.X, Axis.Slider1], 32, instanceGuid: Instance, productGuid: Product);
	private readonly FakeJoystickDevice _VJoy = new(8, "vJoy Device", [Axis.X], 8, productGuid: VirtualOutputProducts.VJoyProductGuid);
	private readonly FakeHostInput _Host = new();
	private readonly List<JsonElement> _Sent = [];
	private double _Now;

	private void Send(string message) => _Sent.Add(JsonDocument.Parse(message).RootElement);

	private ListenLoop Loop(params RuntimeControlKind[] accept)
	{
		var loop = new ListenLoop("windows", [_Stick, _VJoy], _Host.Mouse, _Host.Keyboard, accept);
		loop.Restart(Zero, Send);
		return loop;
	}

	private void Run(ListenLoop loop, double ms)
	{
		for (var end = _Now + ms; _Now < end;)
		{
			_Now += 5;
			loop.Poll(FromMilliseconds(_Now), Send);
		}
	}

	private List<JsonElement> Candidates => [.._Sent.Where(static message => message.GetProperty("type").GetString() == "listen.candidate")];

	[Fact]
	public void TheFirstMessage_NamesTheRoundAndTheDevices()
	{
		Loop(RuntimeControlKind.Button);

		var listening = Assert.Single(_Sent);
		Assert.Equal(("listen.listening", 1, "windows"),
			(listening.GetProperty("type").GetString(), listening.GetProperty("round").GetInt32(), listening.GetProperty("system").GetString()));
		var devices = listening.GetProperty("devices");
		Assert.Equal(2, devices.GetArrayLength());
		Assert.Equal(("LEFT VPC Stick", 0, Instance, 32), (devices[0].GetProperty("productName").GetString(), devices[0].GetProperty("number").GetInt32(),
			devices[0].GetProperty("instanceGuid").GetGuid(), devices[0].GetProperty("buttonCount").GetInt32()));
		Assert.Equal(["x", "slider1"], devices[0].GetProperty("axes").EnumerateArray().Select(static axis => axis.GetString()));
		Assert.True(devices[1].GetProperty("virtualOutput").GetBoolean());
	}

	[Fact]
	public void AButton_IsACandidateWithItsDevice()
	{
		var loop = Loop(RuntimeControlKind.Button, RuntimeControlKind.Axis);
		Run(loop, 20);

		_Stick.PressButton(20);
		Run(loop, 10);

		var found = Assert.Single(Candidates);
		Assert.Equal("""{"kind":"button","button":20}""", found.GetProperty("control").GetRawText());
		Assert.Equal((1, 1, true, 1), (found.GetProperty("round").GetInt32(), found.GetProperty("candidate").GetInt32(), found.GetProperty("held").GetBoolean(), found.GetProperty("presses").GetInt32()));
		var device = found.GetProperty("device");
		Assert.Equal((0, "LEFT VPC Stick", Product, Instance),
			(device.GetProperty("number").GetInt32(), device.GetProperty("productName").GetString(), device.GetProperty("productGuid").GetGuid(), device.GetProperty("instanceGuid").GetGuid()));
		Assert.Equal(25, found.GetProperty("t").GetDouble());
	}

	[Fact]
	public void AButtonThatIsDownAtTheStart_CountsAfterItWasLetGo()
	{
		_Stick.PressButton(3);
		var loop = Loop(RuntimeControlKind.Button);
		Run(loop, 50);
		Assert.Empty(Candidates);

		_Stick.ReleaseButton(3);
		Run(loop, 10);
		_Stick.PressButton(3);
		Run(loop, 10);

		Assert.Single(Candidates);
	}

	[Fact]
	public void ALever_GivesItsTravelAsAShareOfTheWhole()
	{
		_Stick.SetAxisValue(Axis.Slider1, -1.0);
		var loop = Loop(RuntimeControlKind.Button, RuntimeControlKind.Axis);
		Run(loop, 200);
		Assert.Empty(Candidates);

		_Stick.SetAxisValue(Axis.Slider1, 0.3);
		Run(loop, 100);
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		Run(loop, 100);

		Assert.All(Candidates, static found => Assert.Equal("""{"kind":"axis","axis":"slider1"}""", found.GetProperty("control").GetRawText()));
		Assert.Equal(0.65, Candidates[0].GetProperty("travel").GetDouble(), 2);
		Assert.Equal(1.0, Candidates[^1].GetProperty("travel").GetDouble(), 2);
		Assert.All(Candidates, static found => Assert.Equal(1, found.GetProperty("candidate").GetInt32()));
	}

	[Fact]
	public void TheOutputsOfARunningProfile_AreLeftOut()
	{
		var loop = Loop(RuntimeControlKind.Button, RuntimeControlKind.Axis);
		Run(loop, 200);

		_VJoy.PressButton(1);
		_VJoy.SetAxisValue(Axis.X, 1.0);
		Run(loop, 100);

		Assert.Empty(Candidates);
	}

	[Fact]
	public void APickerForButtons_GetsNoAxes()
	{
		var loop = Loop(RuntimeControlKind.Button);
		Run(loop, 200);

		_Stick.SetAxisValue(Axis.X, 1.0);
		Run(loop, 100);

		Assert.Empty(Candidates);
	}

	[Fact]
	public void KeysAndMouseButtons_OnlyWhenAskedFor()
	{
		var loop = Loop(RuntimeControlKind.Button);
		Run(loop, 20);
		_Host.Keyboard.Press(NamedKey.F5);
		_Host.Mouse.Press(NamedMouseButton.X1);
		Run(loop, 20);
		Assert.Empty(Candidates);
		_Host.Keyboard.Release(NamedKey.F5);
		_Host.Mouse.Release(NamedMouseButton.X1);

		var all = Loop(RuntimeControlKind.Key, RuntimeControlKind.MouseButton);
		Run(all, 20);
		_Host.Keyboard.Press(NamedKey.F5);
		Run(all, 10);
		_Host.Mouse.Press(NamedMouseButton.X1);
		Run(all, 10);

		Assert.Equal(["""{"kind":"key","key":"F5"}""", """{"kind":"mouseButton","button":"x1"}"""], Candidates.Select(static found => found.GetProperty("control").GetRawText()));
		Assert.All(Candidates, static found => Assert.False(found.TryGetProperty("device", out _)));
	}

	[Fact]
	public void WhatIsSent_CanBeReadAgain()
	{
		var loop = Loop(RuntimeControlKind.Button, RuntimeControlKind.Axis, RuntimeControlKind.Key, RuntimeControlKind.MouseButton);
		var (round, list) = ListenMessages.ReadListening(_Sent[0]);
		Assert.Equal((1, "windows", 2, Instance, true), (round, list.System, list.Devices!.Value.Length, list.Devices.Value[0].InstanceGuid, list.Devices.Value[1].VirtualOutput));
		Run(loop, 200);

		_Stick.PressButton(20);
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		_Host.Keyboard.Press(NamedKey.F5);
		_Host.Mouse.Press(NamedMouseButton.X1);
		Run(loop, 100);

		var read = Candidates.Select(ListenMessages.ReadCandidate).ToList();
		Assert.Contains(read, static found => found is { Round: 1, Control: { Kind: RuntimeControlKind.Button, DeviceId: 0, Number: 20 }, Held: true, Presses: 1 });
		Assert.Contains(read, static found => found is { Control: { Kind: RuntimeControlKind.Axis, DeviceId: 0, Number: (int)Axis.Slider1 }, Travel: > 0.4 });
		Assert.Contains(read, found => found.Control == new RuntimeControl(RuntimeControlKind.Key, 0, ((Key)NamedKey.F5).Usage));
		Assert.Contains(read, found => found.Control == new RuntimeControl(RuntimeControlKind.MouseButton, 0, ((MouseButton)NamedMouseButton.X1).Index));
		Assert.Throws<JsonException>(() => ListenMessages.ReadCandidate(_Sent[0]));
	}

	[Fact]
	public void Restart_TakesANewBaseline_AndSaysTheRound()
	{
		var loop = Loop(RuntimeControlKind.Axis);
		Run(loop, 200);
		_Stick.SetAxisValue(Axis.X, 1.0);
		Run(loop, 100);
		Assert.NotEmpty(Candidates);
		_Sent.Clear();

		loop.Restart(FromMilliseconds(_Now), Send);
		Run(loop, 300);

		Assert.Equal(2, Assert.Single(_Sent).GetProperty("round").GetInt32());
	}

	[Fact]
	public void ThePump_RunsUntilTheTextEnds_AndRestartsWhenTold()
	{
		var loop = new ListenLoop("windows", [_Stick], null, null, [RuntimeControlKind.Button]);
		var sent = new System.Collections.Concurrent.BlockingCollection<JsonElement>();
		var (reader, writer) = Pipe();
		var pump = new ListenPump(message => sent.Add(JsonDocument.Parse(message).RootElement), FromMilliseconds(1));
		pump.Follow(reader);
		var running = Task.Run(() => pump.Run(loop), TestContext.Current.CancellationToken);

		Assert.Equal(1, Take().GetProperty("round").GetInt32());
		_Stick.PressButton(2);
		Assert.Equal(2, Take().GetProperty("control").GetProperty("button").GetInt32());
		writer.WriteLine(ListenPump.RestartLine);
		Assert.Equal(2, Take().GetProperty("round").GetInt32());
		writer.Dispose();

		Assert.True(running.Wait(FromSeconds(10), TestContext.Current.CancellationToken));

		JsonElement Take() => sent.TryTake(out var message, FromSeconds(10)) ? message : throw new TimeoutException();
	}

	private static (TextReader Reader, TextWriter Writer) Pipe()
	{
		var server = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
		var client = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, server.ClientSafePipeHandle);
		return (new StreamReader(client), new StreamWriter(server) { AutoFlush = true });
	}
}

public sealed class EditorSessionListenTests
{
	private static readonly string Hello = EditorHello.Text;

	private sealed class Listener : IInputListener
	{
		public readonly List<string> Calls = [];
		public Action<string>? Send;

		public void Start(object receiver, ImmutableArray<RuntimeControlKind> accept, Action<string> send, IgnoredHardware? ignored = null)
		{
			Calls.Add($"start {string.Join(',', accept)}");
			Send = send;
		}

		public bool Restart(object receiver)
		{
			Calls.Add("restart");
			return Send is not null;
		}

		public bool Stop(object receiver)
		{
			Calls.Add("stop");
			var listened = Send is not null;
			Send = null;
			return listened;
		}
	}

	private sealed class NoProfiles : IProfileStore
	{
		public ImmutableArray<StoredProfile> List() => [];
		public string? Read(string profileId) => null;
		public DeviceFileDocument ReadDeviceFile(string name) => throw new NotSupportedException();
		public int Revision(string profileId) => 1;
		public int Write(string profileId, string json) => throw new NotSupportedException();
		public void Create(string name, string json) => throw new NotSupportedException();
		public string? ReadDraft(string profileId, string branch) => null;
		public void WriteDraft(string profileId, string branch, string text) => throw new NotSupportedException();
		public void DeleteDraft(string profileId, string branch) => throw new NotSupportedException();
		public ImmutableArray<StoredVersion> Versions(string profileId) => [];
		public string? ReadVersion(string profileId, StoredVersion version) => null;
	}

	private readonly Listener _Listener = new();
	private readonly List<string> _Pushed = [];

	private EditorSession Session(bool listens = true)
	{
		var session = new EditorSession(new NoProfiles(), "secret") { Services = new() { Listener = listens ? _Listener : null }, Push = _Pushed.Add };
		session.Handle(Hello);
		return session;
	}

	private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

	[Fact]
	public void Start_ListensForButtonsAndAxes_UnlessItSaysWhatItAccepts()
	{
		using var session = Session();

		var reply = Json(session.Handle("""{ "type": "listen.start", "id": 2 }"""));
		session.Handle("""{ "type": "listen.start", "id": 3, "accept": ["button", "hat", "key", "mouseButton"] }""");

		Assert.Equal(("reply", 2), (reply.GetProperty("type").GetString(), reply.GetProperty("id").GetInt32()));
		Assert.Equal(["start Button,Hat,Axis", "start Button,Hat,Key,MouseButton"], _Listener.Calls);
	}

	[Fact]
	public void WhatTheListenerSends_GoesToThePageAsItIs()
	{
		using var session = Session();
		session.Handle("""{ "type": "listen.start", "id": 2 }""");

		_Listener.Send!("""{"type":"listen.candidate","round":1}""");

		Assert.Equal(["""{"type":"listen.candidate","round":1}"""], _Pushed);
	}

	[Fact]
	public void AnUnknownKind_IsRefused()
	{
		using var session = Session();

		var reply = Json(session.Handle("""{ "type": "listen.start", "id": 2, "accept": ["button", "pedal"] }"""));

		Assert.Equal("request.invalid", reply.GetProperty("code").GetString());
		Assert.Empty(_Listener.Calls);
	}

	[Fact]
	public void Restart_NeedsSomethingThatListens()
	{
		using var session = Session();

		var early = Json(session.Handle("""{ "type": "listen.restart", "id": 2 }"""));
		session.Handle("""{ "type": "listen.start", "id": 3 }""");
		var reply = Json(session.Handle("""{ "type": "listen.restart", "id": 4 }"""));

		Assert.Equal("listen.stopped", early.GetProperty("code").GetString());
		Assert.Equal("reply", reply.GetProperty("type").GetString());
	}

	[Fact]
	public void Stop_SaysThatItHasEnded_Once()
	{
		using var session = Session();
		session.Handle("""{ "type": "listen.start", "id": 2 }""");

		session.Handle("""{ "type": "listen.stop", "id": 3 }""");
		var again = Json(session.Handle("""{ "type": "listen.stop", "id": 4 }"""));

		Assert.Equal(["""{"type":"listen.ended","reason":"stopped"}"""], _Pushed);
		Assert.Equal("reply", again.GetProperty("type").GetString());
	}

	[Fact]
	public void AConnectionThatEnds_StopsListening()
	{
		var session = Session();
		session.Handle("""{ "type": "listen.start", "id": 2 }""");

		session.Dispose();

		Assert.Equal("stop", _Listener.Calls[^1]);
	}

	[Fact]
	public void WithoutAListener_ItSaysSo()
	{
		using var session = Session(listens: false);

		var reply = Json(session.Handle("""{ "type": "listen.start", "id": 2 }"""));

		Assert.Equal("listen.unavailable", reply.GetProperty("code").GetString());
	}

	[Fact]
	public void ALocalListener_ListensUntilItIsStopped_AndTellsWhyItCannot()
	{
		var stick = new FakeJoystickDevice(1, "Stick", [Axis.X]);
		var closed = new ManualResetEventSlim();
		using var listener = new LocalListener((accept, _) => (new ListenLoop("windows", [stick], null, null, accept), closed.Set));
		var sent = new System.Collections.Concurrent.BlockingCollection<JsonElement>();
		var receiver = new object();

		listener.Start(receiver, [RuntimeControlKind.Button], message => sent.Add(Json(message)));
		Assert.Equal("listen.listening", Take().GetProperty("type").GetString());
		stick.PressButton(4);
		Assert.Equal(4, Take().GetProperty("control").GetProperty("button").GetInt32());
		Assert.True(listener.Restart(receiver));
		Assert.Equal(2, Take().GetProperty("round").GetInt32());
		Assert.True(listener.Stop(receiver));
		Assert.True(closed.Wait(FromSeconds(10), TestContext.Current.CancellationToken));
		Assert.False(listener.Stop(receiver));
		Assert.False(listener.Restart(receiver));

		using var broken = new LocalListener(static (_, _) => throw new IOException("No device can be opened."));
		broken.Start(receiver, [RuntimeControlKind.Button], message => sent.Add(Json(message)));
		var ended = Take();
		Assert.Equal(("listen.ended", "failed", "No device can be opened."),
			(ended.GetProperty("type").GetString(), ended.GetProperty("reason").GetString(), ended.GetProperty("message").GetString()));

		JsonElement Take() => sent.TryTake(out var message, FromSeconds(10)) ? message : throw new TimeoutException();
	}
}
