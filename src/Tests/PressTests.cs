using SharpSticks.InputSynthesis.Keyboard;

namespace SharpSticks.Tests;

/// <summary>The ways in which a button can count: tapped, held for longer, pressed twice or once, switched or held.</summary>
public sealed class PressTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private readonly List<IDisposable> _Runtimes = [];
	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> _Runtime = null!;
	private int _Shown;

	/// <summary>In ms since the start.</summary>
	private int _Now;

	private int _Frames;
	private bool[] _Before = [];
	private readonly List<string> _Changes = [];

	public PressTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddButtons(4).AddHats(1).Build();
		_Output = _Fakes.AddOutputDevice().AddButtons(8).Build();
	}

	public void Dispose()
	{
		foreach (var runtime in _Runtimes)
		{
			runtime.Dispose();
		}

		_Fakes.Dispose();
	}

	private ButtonBinding Button(int number = 1) => _Stick.BindButton(number);

	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> Build(ImmutableArray<Layer> layers, LostDevices lost, params IConfigurableRoute[] routes)
	{
		var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource,
			HostInput = _Fakes.HostInput, DeviceOwnership = DeviceOwnership.Caller, LostDevices = lost, Layers = layers, Routes = [..routes],
		});
		_Runtimes.Add(runtime);
		return runtime;
	}

	private IConfigurableRoute[] Routes(IButtonSource[] sources) => [..sources.Select((source, index) => source.RouteTo(_Output.BindButton(index + 1)))];

	/// <summary>Each source on the output button with its number, from 1 on. One frame has run then.</summary>
	private void Show(params IButtonSource[] sources) => Show(LostDevices.Neutral, sources);

	private void Show(LostDevices lost, params IButtonSource[] sources) => Start(Build([], lost, Routes(sources)), sources.Length);

	private void Start(IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> runtime, int shown)
	{
		(_Runtime, _Shown, _Before) = (runtime, shown, new bool[shown]);
		Frame();
	}

	private void Frame()
	{
		_Runtime.ProcessFrame();
		_Frames++;
		Note();
	}

	private void Note()
	{
		for (var index = 0; index < _Shown; index++)
		{
			var isOn = _Output.GetButtonState(index + 1);
			if (isOn != _Before[index])
			{
				_Before[index] = isOn;
				_Changes.Add($"{index + 1}{(isOn ? '+' : '-')}{_Now}");
			}
		}
	}

	/// <summary>Lets time pass as the loop does: with a frame only where the runtime has asked for one.</summary>
	/// <param name="until">In ms since the start.</param>
	/// <param name="includesEnd">Whether the frame that is due right then runs too.</param>
	private void Wait(int until, bool includesEnd = true)
	{
		while (true)
		{
			var timeout = _Runtime.ComputeWaitTimeoutMs();
			var isDue = timeout != Timeout.Infinite && (_Now + timeout < until || includesEnd && _Now + timeout == until);
			var passes = isDue ? timeout : until - _Now;
			_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(passes));
			_Now += passes;
			if (!isDue)
			{
				return;
			}

			Frame();
		}
	}

	private void Set(int at, bool isPressed, bool timeFirst = false)
	{
		Wait(at, timeFirst);
		_Stick.SetButtonState(1, isPressed);
		Frame();
	}

	/// <summary>Presses button 1 and lets it go at these times, in turn, and waits for what follows.</summary>
	/// <returns>What came on and went off, with the time: "1+200 1-250".</returns>
	private string Play(params int[] changes)
	{
		for (var index = 0; index < changes.Length; index++)
		{
			Set(changes[index], index % 2 == 0);
		}

		Wait(_Now + 5000);
		return Changes();
	}

	private string Changes()
	{
		var text = string.Join(' ', _Changes);
		_Changes.Clear();
		return text;
	}

	private static IButtonSource Of(PressKind kind, IButtonSource button, double? ms = null) => new PressState { Button = button, Kind = kind, Ms = ms };

	// ---- Each way ---------------------------------------------------------------------------------

	[Theory]
	[InlineData(PressKind.Tapped, "1+200 1-250", 100, 200)]
	[InlineData(PressKind.Tapped, "", 100, 500)]
	[InlineData(PressKind.Tapped, "1+200 1-250 1+400 1-450", 100, 200, 300, 400)]
	[InlineData(PressKind.HeldFor, "", 100, 200)]
	[InlineData(PressKind.HeldFor, "1+400 1-900", 100, 900)]
	[InlineData(PressKind.PressedTwice, "", 100, 200)]
	[InlineData(PressKind.PressedTwice, "1+300 1-900", 100, 200, 300, 900)]
	[InlineData(PressKind.PressedTwice, "", 100, 200, 450, 500)]
	[InlineData(PressKind.PressedTwice, "", 100, 500, 550, 600)]
	// The third press begins anew.
	[InlineData(PressKind.PressedTwice, "1+200 1-250", 100, 150, 200, 250, 300, 350)]
	[InlineData(PressKind.PressedOnce, "1+400 1-450", 100, 200)]
	[InlineData(PressKind.PressedOnce, "", 100, 200, 300, 350)]
	[InlineData(PressKind.PressedOnce, "", 100, 900)]
	[InlineData(PressKind.PressedOnce, "1+400 1-450 1+750 1-800", 100, 200, 450, 500)]
	[InlineData(PressKind.ToggledOrHeld, "1+100 1-600", 100, 200, 500, 600)]
	[InlineData(PressKind.ToggledOrHeld, "1+100 1-900", 100, 900)]
	[InlineData(PressKind.ToggledOrHeld, "1+100 1-1500", 100, 200, 500, 1500)]
	public void EachWay_CountsWithTheUsualTimes(PressKind kind, string expected, params int[] changes)
	{
		Show(Of(kind, Button()));
		Assert.Equal(expected, Play(changes));
	}

	[Fact]
	public void OwnTimes_ComeBeforeChosenOnes_AndThoseBeforeTheUsualOnes()
	{
		var quick = new TapTimes { LongestMs = 100, HeldMs = 100, PulseMs = 20 };
		Show(Button().Tapped(150, 30), Button().Tapped(times: quick), Button().Tapped(150, times: quick), Button().HeldFor(times: quick), Button().HeldFor(), Button().PressedTwice(150));
		Assert.Equal("4+110 1+130 3+130 4-130 3-150 1-160", Play(10, 130));
	}

	/// <summary>Each way has its own of the shared times. A single press has two: how long the tap is, and how long a second one could follow.</summary>
	[Theory]
	[InlineData("1+200 1-250 2+300 2-900", 100, 200, 300, 900)]
	[InlineData("2+700 2-750 3+200 3-250", 100, 200)]
	public void EachWay_HasItsOwnTime(string expected, params int[] changes)
	{
		var times = new TapTimes { LongestMs = 150, HeldMs = 400, SecondPressMs = 600 };
		if (changes.Length == 4)
		{
			Show(Button().Tapped(times: times), Button().PressedTwice(times: times), Button().PressedOnce(times: times));
		}
		else
		{
			Show(Button().HeldFor(times: times), Button().PressedOnce(times: times), Button().Tapped(times: times));
		}

		Assert.Equal(string.Join(' ', expected.Split(' ').Order()), string.Join(' ', Play(changes).Split(' ').Order()));
	}

	/// <summary>A tap that is allowed to be longer than the wait comes as soon as the button is let go.</summary>
	[Fact]
	public void ALongTapAfterTheWait_ComesAtOnce()
	{
		Show(Button().PressedOnce(200, times: new() { LongestMs = 500 }));
		Assert.Equal("1+400 1-450", Play(100, 400));
		Assert.Equal("", Play(6000, 6700));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(-5)]
	[InlineData(double.NaN)]
	[InlineData(double.PositiveInfinity)]
	public void ATimeThatCantWork_IsRefused(double ms)
	{
		Assert.Throws<InvalidOperationException>(() => Show(Button().HeldFor(ms)));
		Assert.Throws<InvalidOperationException>(() => Show(Button().Tapped(pulseMs: ms)));
	}

	/// <summary>A game has to see that there were two. More than one doesn't wait, or they would come long after the finger.</summary>
	[Theory]
	[InlineData("1+120 1-170 1+220 1-270", 100, 120, 140, 160)]
	[InlineData("1+110 1-160 1+210 1-260", 100, 110, 120, 130, 140, 150)]
	public void QuickTaps_HaveABreakBetweenThem(string expected, params int[] changes)
	{
		Show(Button().Tapped());
		Assert.Equal(expected, Play(changes));
	}

	// ---- Pressed while something else is on ---------------------------------------------------------

	private IButtonSource While(bool isOn = true) => Button().PressedWhile(isOn ? Button(2) : Button(2).Inverted());

	private void Shift(int at, bool isPressed)
	{
		Wait(at);
		_Stick.SetButtonState(2, isPressed);
		Frame();
	}

	/// <summary>Only the press asks for it. Of a condition and its opposite, exactly one has the press.</summary>
	[Fact]
	public void PressedWhile_IsDecidedAtThePress_AndLastsUntilTheButtonIsLetGo()
	{
		Show(While(), While(false), Button() & Button(2));
		Shift(100, true);
		Set(200, true);
		Shift(300, false);
		Set(400, false);
		Assert.Equal("1+200 3+200 3-300 1-400", Changes());

		Set(500, true);
		Shift(600, true);
		Set(700, false);
		Assert.Equal("2+500 3+600 2-700 3-700", Changes());

		// It asks for no frame of its own.
		Assert.Equal(Timeout.Infinite, _Runtime.ComputeWaitTimeoutMs());
	}

	[Theory]
	[InlineData(true, "1+100")]
	[InlineData(false, "2+100")]
	public void PressedWhile_CountsWhatIsSoInTheFrameOfThePress(bool comesOn, string expected)
	{
		_Stick.SetButtonState(2, !comesOn);
		Show(While(), While(false));
		Wait(100);
		_Stick.SetButtonState(2, comesOn);
		_Stick.SetButtonState(1, true);
		Frame();
		Assert.Equal(expected, Changes());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void PressedWhile_IsOnAgainAfterAPause_IfTheButtonStillIs(bool isStillHeld)
	{
		Show(While());
		Shift(100, true);
		Set(200, true);
		_Runtime.Pause();
		Assert.False(_Output.GetButtonState(1));
		_Stick.SetButtonState(1, isStillHeld);
		_Stick.SetButtonState(2, false);
		_Runtime.Resume();
		Assert.Equal(isStillHeld, _Output.GetButtonState(1));
	}

	[Fact]
	public void PressedWhile_GoesOnInTheNextRuntime_AndEndsWithItsDevice()
	{
		Show(While());
		Shift(100, true);
		Set(200, true);
		Shift(300, false);
		Apply(400, While());
		Wait(500);
		Assert.Equal("1+200", Changes());
		_Stick.FailWith = "gone";
		Frame();
		_Stick.FailWith = null;
		Frame();
		Assert.Equal("1-500", Changes());
	}

	[Fact]
	public void PressedWhile_NeedsItsCondition_AndNothingElseHasOne()
	{
		Assert.Throws<InvalidOperationException>(() => Show(new PressState { Button = Button(), Kind = PressKind.PressedWhile }));
		Assert.Throws<InvalidOperationException>(() => Show(new PressState { Button = Button(), Kind = PressKind.Tapped, While = Button(2) }));
		Assert.Equal(While(), While());
		Assert.NotEqual(While(), While(false));
	}

	// ---- At the same time -------------------------------------------------------------------------

	/// <summary>The button is let go just as the time ends. Whichever the frame sees first, exactly one of the two counts.</summary>
	[Theory]
	[InlineData(false, "1+400 3+400 1-450 3-450")]
	[InlineData(true, "2+400 2-400")]
	public void LettingGoAsTheTimeEnds_IsEitherATapOrHeldForLonger(bool timeFirst, string expected)
	{
		Show(Button().Tapped(), Button().HeldFor(), Button().PressedOnce(), Button().PressedTwice());
		Set(100, true);
		Set(400, false, timeFirst);
		Wait(5000);
		Assert.Equal(expected, Changes());
	}

	[Theory]
	[InlineData(false, "2+400 2-450")]
	[InlineData(true, "1+400 1-450 1+700 1-750")]
	public void TheSecondPressAsTheTimeEnds_IsEitherTwiceOrOnce(bool timeFirst, string expected)
	{
		Show(Button().PressedOnce(), Button().PressedTwice());
		Set(100, true);
		Set(200, false);
		Set(400, true, timeFirst);
		Set(450, false);
		Wait(5000);
		Assert.Equal(expected, Changes());
	}

	[Fact]
	public void Time_CostsOneFrame_AndNoneAtRest()
	{
		Show(Button().Tapped(), Button().HeldFor(), Button().PressedOnce(), Button().PressedTwice(), Button().ToggledOrHeld());
		Assert.Equal(Timeout.Infinite, _Runtime.ComputeWaitTimeoutMs());
		_Frames = 0;
		Play(100, 60_000);

		// The press, the end of the time, letting go.
		Assert.Equal(3, _Frames);
		Assert.Equal(Timeout.Infinite, _Runtime.ComputeWaitTimeoutMs());
	}

	// ---- Everything that is a button --------------------------------------------------------------

	[Theory]
	[InlineData("hat")]
	[InlineData("key")]
	[InlineData("zone")]
	[InlineData("program")]
	[InlineData("all of")]
	[InlineData("not")]
	[InlineData("toggle")]
	[InlineData("tap")]
	public void EveryButton_CanBeHeldForLonger(string what)
	{
		(IButtonSource, Action<bool>) button = what switch
		{
			"hat" => (_Stick.BindHat(1, HatDirection.Up), isOn => _Stick.SetHat(1, isOn ? HatDirection.Up : null)),
			"key" => (Keyboard.Key(NamedKey.F9), isOn => _Fakes.HostInput.Keyboard.SetKey(NamedKey.F9, isOn)),
			"zone" => (_Stick.BindAxis(Axis.X).InZone(0.5, 1), isOn => _Stick.SetAxisValue(Axis.X, isOn ? 0.8 : 0)),
			"program" => (ProcessEvents.For("Game.exe").Running, isOn => _Fakes.HostInput.SetProcess("Game.exe", isOn)),
			"all of" => (Button() & Button(2), isOn => { _Stick.SetButtonState(1, isOn); _Stick.SetButtonState(2, isOn); }),
			"not" => (Button().Inverted(), isOn => _Stick.SetButtonState(1, !isOn)),
			"toggle" => (Button().Toggled(), _ => { _Stick.PressButton(1); _Runtime.ProcessFrame(); _Stick.ReleaseButton(1); }),
			_ => ((IButtonSource)Button().Tapped(pulseMs: 1000), isOn => { if (isOn) { _Stick.PressButton(1); _Runtime.ProcessFrame(); _Stick.ReleaseButton(1); } }),
		};
		var (source, set) = button;
		_Stick.SetButtonState(1, what == "not");
		Show(source.HeldFor(), source.Tapped());
		Wait(100);
		set(true);
		Frame();
		Wait(600);
		set(false);
		Frame();
		Wait(5000);
		Assert.Equal(what == "tap" ? "1+400 1-1100" : "1+400 1-600", Changes());
	}

	[Fact]
	public void AWay_IsAButtonForEverythingElse()
	{
		var second = new Layer("second");
		var tap = Button().Tapped();
		Start(Build([second], LostDevices.Neutral,
			tap.Inverted().RouteTo(_Output.BindButton(1)),
			tap.Toggled().RouteTo(_Output.BindButton(2)),
			(tap & Button(2)).RouteTo(_Output.BindButton(3)),
			tap.ComplexRoute(new() { OnPress = [Macros.Press(_Output.BindButton(4))], OnRelease = [Macros.Release(_Output.BindButton(4))] }),
			Button().HeldFor().UseLayer(second),
			Button(2).RouteTo(_Output.BindButton(5)).In(second)), 5);
		_Stick.PressButton(2);
		Frame();
		Assert.Equal("1+0", Changes());
		Assert.Equal("1-200 2+200 3+200 4+200 1+250 3-250 4-250", Play(100, 200));
		Assert.Contains("5+5550", Play(5250, 6000));
	}

	[Fact]
	public void EqualOnes_AreTheSameSource()
	{
		Assert.Equal(Button().Tapped(), Button().Tapped());
		Assert.NotEqual(Button().Tapped(), Button().Tapped(200));
		Assert.NotEqual<IButtonSource>(Button().Tapped(), Button().PressedOnce());
		Assert.Equal(Button().Tapped(), Button().Tapped().Inverted().Inverted());
	}

	// ---- What comes in between --------------------------------------------------------------------

	/// <summary>Whatever uses it in the layer where the press ends gets it.</summary>
	[Fact]
	public void APress_GoesOnInAnotherLayer()
	{
		var second = new Layer("second");
		Start(Build([second], LostDevices.Neutral,
			Button().Tapped().RouteTo(_Output.BindButton(1)),
			Button().HeldFor(400).RouteTo(_Output.BindButton(2)),
			Button(2).UseLayer(second),
			Button().Tapped().RouteTo(_Output.BindButton(3)).In(second)), 3);
		Set(100, true);
		Wait(200);
		_Stick.PressButton(2);
		Frame();
		Set(300, false);
		Wait(1000);
		Assert.Equal("3+300 3-350", Changes());

		Set(1100, true);
		Wait(1200);
		_Stick.ReleaseButton(2);
		Frame();
		Wait(1600);
		Assert.Equal("2+1500", Changes());
	}

	[Theory]
	[InlineData(PressKind.Tapped)]
	[InlineData(PressKind.HeldFor)]
	[InlineData(PressKind.PressedTwice)]
	[InlineData(PressKind.PressedOnce)]
	public void APressThatHasntCounted_IsForgottenByAPause(PressKind kind)
	{
		Show(Of(kind, Button()));
		Set(100, true);
		Pause(150, 10_000);
		Set(10_050, false);
		Wait(15_000);
		Assert.Equal("", Changes());

		// Between two presses too.
		Set(15_100, true);
		Set(15_150, false);
		if (kind == PressKind.Tapped)
		{
			Assert.Equal("1+15150", Changes());
			_Runtime.Pause();
			Note();
			Assert.Equal("1-15150", Changes());
			_Runtime.Resume();
			Note();
		}
		else
		{
			Pause(15_200, 15_210);
		}

		Set(15_250, true);
		Set(15_900, false);
		Wait(20_000);
		Assert.Equal(kind == PressKind.HeldFor ? "1+15550 1-15900" : "", Changes());
	}

	[Theory]
	[InlineData(PressKind.HeldFor, true)]
	[InlineData(PressKind.HeldFor, false)]
	[InlineData(PressKind.PressedTwice, true)]
	[InlineData(PressKind.PressedTwice, false)]
	[InlineData(PressKind.ToggledOrHeld, true)]
	[InlineData(PressKind.ToggledOrHeld, false)]
	public void WhatIsOnBecauseTheButtonIsHeld_IsOnAgainAfterAPause_IfItStillIs(PressKind kind, bool isStillHeld)
	{
		Show(Of(kind, Button()));
		if (kind == PressKind.PressedTwice)
		{
			Set(10, true);
			Set(20, false);
		}

		Set(100, true);
		Wait(kind == PressKind.ToggledOrHeld ? 200 : 500);
		Assert.True(_Output.GetButtonState(1));
		_Runtime.Pause();
		Assert.False(_Output.GetButtonState(1));
		_Stick.SetButtonState(1, isStillHeld);
		Wait(3000);
		_Runtime.Resume();
		Assert.Equal(isStillHeld, _Output.GetButtonState(1));

		// It began before the pause, so letting go is no tap.
		Set(3010, false);
		Assert.False(_Output.GetButtonState(1));
		Wait(6000);
		Assert.False(_Output.GetButtonState(1));
	}

	[Fact]
	public void APressDuringAPause_IsNone()
	{
		Show(Button().HeldFor(), Button().ToggledOrHeld(), Button().Tapped());
		_Runtime.Pause();
		_Stick.PressButton(1);
		_Runtime.Resume();
		Note();
		Set(600, false);
		Wait(2000);
		Assert.Equal("", Changes());
	}

	[Theory]
	[InlineData(LostDevices.Neutral)]
	[InlineData(LostDevices.Unavailable)]
	public void APress_IsForgottenWithItsDevice_AndWhatIsSwitchedOnStays(LostDevices lost)
	{
		Show(lost, Button().Tapped(), Button().HeldFor(), Button().PressedOnce(), Button().PressedTwice(), Button().ToggledOrHeld(), Button().HeldFor().Inverted());
		Assert.Equal("6+0", Changes());
		Set(100, true);
		Set(150, false);
		Wait(1000);
		Assert.Equal("5+100 1+150 1-200 3+400 3-450", Changes());

		Set(1100, true);
		Wait(1450);
		Assert.Equal("2+1400 6-1400", Changes());
		_Stick.FailWith = "gone";
		Frame();
		Assert.Equal("2-1450", Changes());
		Wait(3000);

		// Back, and still held: that is no press, and letting go is no tap.
		_Stick.FailWith = null;
		Frame();
		Assert.False(_Output.GetButtonState(2));
		Changes();
		Set(3050, false);
		Wait(6000);
		Assert.Equal("", Changes());
		Assert.True(_Output.GetButtonState(5));
		Assert.True(_Output.GetButtonState(6));

		// The next one counts again.
		Assert.Equal("1+6050 5-6050 1-6100 3+6300 3-6350", Play(6000, 6050));
	}

	[Fact]
	public void AButtonThatIsHeldAtTheStart_IsNoPress()
	{
		_Stick.PressButton(1);
		Show(Button().Tapped(), Button().HeldFor(), Button().ToggledOrHeld());
		Set(600, false);
		Wait(2000);
		Assert.Equal("", Changes());
	}

	// ---- The next runtime -------------------------------------------------------------------------

	/// <summary>It keeps the times that it began with. The next press has the new ones.</summary>
	[Fact]
	public void APress_GoesOnInTheNextRuntime()
	{
		Show(Button().Tapped(), Button().HeldFor(), Button().ToggledOrHeld());
		Set(100, true);
		Apply(200, Button().Tapped(50), Button().HeldFor(1000), Button().ToggledOrHeld(50));
		Set(300, false);
		Wait(1000);
		Assert.Equal("3+100 1+300 1-350", Changes());

		Assert.Equal("3-1200", Play(1100, 1200));
	}

	[Fact]
	public void WhatIsOn_StaysOnInTheNextRuntime()
	{
		IButtonSource[] before = [Button().HeldFor(), Button().ToggledOrHeld(), Button().Tapped()];
		Show(before);
		Set(10, true);
		Set(20, false);
		Apply(30, before);
		Wait(1000);
		Assert.Equal("2+10 3+20 3-70", Changes());

		Set(1100, true);
		Wait(1500);
		Assert.Equal("1+1400", Changes());
		Apply(1500, Button().HeldFor(5000), Button().ToggledOrHeld(), Button().Tapped());
		Wait(1600);
		Assert.Equal("", Changes());
		Set(1700, false);
		Assert.Equal("1-1700 2-1700", Changes());
	}

	/// <summary>Of several ways of the same button, the one with the same times goes on.</summary>
	[Fact]
	public void TheNextRuntime_TellsEqualWaysApart()
	{
		IButtonSource[] before = [Button().HeldFor(200), Button().HeldFor(600)];
		Show(before);
		Set(100, true);
		Apply(400, before);
		Wait(1000);
		Assert.Equal("1+300 2+700", Changes());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void WhatIsSwitchedOn_GoesToAnotherProcessByItsName(bool hasName)
	{
		var way = Button().ToggledOrHeld();
		HandoverNames? names = hasName ? new() { Presses = ImmutableDictionary<string, PressState>.Empty.Add("gear", way) } : null;
		Show(way);
		Set(100, true);
		Set(150, false);
		var handover = ((IHandoverRuntime)_Runtime).CaptureHandover(names);

		var next = Build([], LostDevices.Neutral, Routes([way]));
		((IHandoverRuntime)next).TakeOver(handover, names);
		Assert.Equal(hasName, _Output.GetButtonState(1));
	}

	private void Apply(int at, params IButtonSource[] sources)
	{
		Wait(at);
		var next = Build([], LostDevices.Neutral, Routes(sources));
		((IHandoverRuntime)next).TakeOverFrom((IHandoverRuntime)_Runtime);
		_Runtime = next;
		Note();
	}

	private void Pause(int at, int until)
	{
		Wait(at);
		_Runtime.Pause();
		Note();
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(until - at));
		_Now = until;
		_Runtime.Resume();
		Note();
	}

	// ---- The rest ---------------------------------------------------------------------------------

	[Fact]
	public void Frames_DontAllocate()
	{
		Show(Button().Tapped(), Button().HeldFor(20), Button().PressedOnce(40), Button().PressedTwice(), Button().ToggledOrHeld(30), Button().Tapped(pulseMs: 200).Inverted(), Button().PressedWhile(Button(2)));
		for (var frame = 0; frame < 100; frame++)
		{
			Change(frame);
		}

		var before = AllocatedBytes.Start();
		for (var frame = 0; frame < 400; frame++)
		{
			Change(frame);
		}

		Assert.Equal(0, AllocatedBytes.Since(before));

		void Change(int frame)
		{
			_Stick.SetButtonState(1, frame % 7 is 0 or 2 or 3 or 4);
			_Stick.SetButtonState(2, frame % 5 is 0 or 1 or 2);
			_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(11));
			_Runtime.ProcessFrame();
			_ = _Runtime.ComputeWaitTimeoutMs();
		}
	}
}
