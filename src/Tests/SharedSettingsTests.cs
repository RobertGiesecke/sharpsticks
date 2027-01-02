using System.Text.Json;

namespace SharpSticks.Tests;

/// <summary>Settings of an extension that are set once, with one of each kind of value.</summary>
[DeriveConfig("test.tempo")]
internal sealed record Tempo : SharedSettings<Tempo>
{
	internal enum Kind
	{
		Soft,
		Hard,
	}

	[Factor(Min = 0, Max = 10)] public double Strength { get; init; } = 1;
	[Duration(Min = 0)] public TimeSpan Wait { get; init; } = TimeSpan.FromMilliseconds(40);
	public int Steps { get; init; } = 3;
	public bool Twice { get; init; }
	public Kind How { get; init; } = Kind.Hard;
	public string Sound { get; init; } = "click";
}

/// <summary>A button of an extension that is on once another has been held for long enough. It follows the times of the library.</summary>
[DeriveConfig("test.heldButton")]
internal sealed record HeldButton : IComputedButtonSource
{
	public required IButtonSource Button { get; init; }

	public TapTimes? Times { get; init; }

	[Duration(Min = 0), InPlaceOf(nameof(Times), nameof(TapTimes.HeldMs))]
	public double? HeldMs { get; init; }

	public void FillDevices(ICollection<int> deviceIds) => Button.FillDevices(deviceIds);

	public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context) where TInputDevice : JoystickDevice =>
		new Runtime(context.RegisterButtonSource(Button), context.Follow(Times), HeldMs, context.TimeSource);

	private sealed class Runtime(ButtonSourceSlot button, FollowedSettings<TapTimes> times, double? heldMs, ITimeSource time) : IRuntimeButtonSource, IContinuousRuntimeModifier
	{
		private bool _WasPressed;
		private long _Until;

		public bool IsPressed(InputFrame frame)
		{
			var isPressed = frame.IsButtonPressed(button);
			if (isPressed && !_WasPressed)
			{
				_Until = time.GetTimestamp() + (long)((heldMs ?? times.Current.HeldMs) / 1000.0 * time.Frequency);
			}

			_WasPressed = isPressed;
			return isPressed && time.GetTimestamp() >= _Until;
		}
	}
}

/// <summary>Settings that are set once, for this PC, a setup, a layer or under a name.</summary>
public sealed class SharedSettingsTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>? _Runtime;

	public SharedSettingsTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddButtons(8).Build();
	}

	public void Dispose()
	{
		_Runtime?.Dispose();
		_Fakes.Dispose();
	}

	private ButtonBinding Button(int number) => _Stick.BindButton(number);
	private AxisBinding X => _Stick.BindAxis(Axis.X);

	private Runtime<FakeJoystickDevice, FakeOutputDevice> Build(RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options)
	{
		_Runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options with
		{
			OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
		});
		return (Runtime<FakeJoystickDevice, FakeOutputDevice>)_Runtime;
	}

	private bool Step(double milliseconds = 1)
	{
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(milliseconds));
		_Runtime!.ProcessFrame();
		return _Output.GetButtonState(1);
	}

	private bool Press(int button, bool isPressed = true)
	{
		_Stick.SetButtonState(button, isPressed);
		return Step();
	}

	private bool At(double position)
	{
		_Stick.SetAxisValue(Axis.X, position);
		return Step();
	}

	private static SettingsOfThisPc Pc(params ImmutableArray<SharedSettings> settings) => SettingsOfThisPc.Of(settings);

	// ---- The order --------------------------------------------------------------------------------

	[Fact]
	public void WithoutAnything_TheUsualValuesCount()
	{
		var runtime = Build(new() { Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [] });

		Assert.Equal(new TapTimes(), runtime.Follow<TapTimes>().Current);
		Assert.Equal((300.0, 300.0, 300.0, 50.0), runtime.Follow<TapTimes>().Current is var times ? (times.LongestMs, times.HeldMs, times.SecondPressMs, times.PulseMs) : default);
	}

	/// <summary>Each level that says something counts before those after it, and each value is on its own.</summary>
	[Theory]
	[InlineData(true, true, true, true, 10)]
	[InlineData(false, true, true, true, 20)]
	[InlineData(false, false, true, true, 30)]
	[InlineData(false, false, false, true, 40)]
	[InlineData(false, false, false, false, 300)]
	[InlineData(true, false, false, true, 10)]
	[InlineData(false, true, false, false, 20)]
	public void TheFirstLevelThatSaysAValue_Counts(bool isNamed, bool isInLayer, bool isInSetup, bool isOnPc, double expected)
	{
		var combat = new Layer("combat");
		if (isInLayer)
		{
			combat.Defaults(new TapTimes { LongestMs = 20 });
		}

		var runtime = Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, Layers = [combat], Routes = [Button(8).UseLayer(combat)],
			Defaults = isInSetup ? [new TapTimes { LongestMs = 30, HeldMs = 31 }] : [new TapTimes { HeldMs = 31 }],
			DefaultsOfThisPc = Pc(isOnPc ? new TapTimes { LongestMs = 40, PulseMs = 41 } : new TapTimes { PulseMs = 41 }),
		});
		var followed = runtime.Follow(isNamed ? new TapTimes { Name = "Quick", LongestMs = 10 } : null);
		Press(8);

		Assert.Equal((expected, 31.0, 300.0, 41.0), (followed.Current.LongestMs, followed.Current.HeldMs, followed.Current.SecondPressMs, followed.Current.PulseMs));
	}

	[Fact]
	public void ALayer_StartsFromTheOneItIsBasedOn()
	{
		var combat = new Layer("combat").Defaults(new TapTimes { LongestMs = 200, HeldMs = 210 });
		// Before its base, as a user may list them.
		var guns = new Layer("guns", combat).Defaults<TapTimes>(static times => times with { LongestMs = times.LongestMs / 2 });
		var cruise = new Layer("cruise", guns);
		var runtime = Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, Layers = [cruise, guns, combat], Defaults = [new TapTimes { PulseMs = 70 }],
			Routes = [Button(5).UseLayer(combat), Button(6).UseLayer(guns), Button(7).UseLayer(cruise)],
		});
		var followed = runtime.Follow<TapTimes>();
		Assert.Equal((300.0, 300.0, 70.0), Now());
		Press(5);
		Assert.Equal((200.0, 210.0, 70.0), Now());
		Press(5, false);
		Press(6);
		Assert.Equal((100.0, 210.0, 70.0), Now());
		Press(6, false);
		Press(7);
		Assert.Equal((100.0, 210.0, 70.0), Now());
		Press(7, false);
		Assert.Equal((300.0, 300.0, 70.0), Now());

		(double, double, double) Now() => (followed.Current.LongestMs, followed.Current.HeldMs, followed.Current.PulseMs);
	}

	/// <summary>A value that is the usual one says nothing, unless it is named.</summary>
	[Fact]
	public void TheUsualValue_CountsWhenItIsNamed()
	{
		var runtime = Build(new() { Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [], Defaults = [new TapTimes { LongestMs = 250 }] });

		Assert.Equal(250, runtime.Follow(new TapTimes { Name = "Usual", LongestMs = 300 }).Current.LongestMs);
		Assert.Equal(300, runtime.Follow(new TapTimes { Name = "Usual", LongestMs = 300, EvenIfUsual = [nameof(TapTimes.LongestMs)] }).Current.LongestMs);
	}

	/// <summary>What a function gives a layer counts as a whole, also where it goes back to the usual value.</summary>
	[Fact]
	public void AFunctionOfALayer_CanGoBackToTheUsualValue()
	{
		var combat = new Layer("combat").Defaults<TapTimes>(static times => times with { LongestMs = 300 });
		var runtime = Build(new() { Name = "test", ConnectedDevices = _Fakes.InputDevices, Layers = [combat], Routes = [Button(8).UseLayer(combat)], Defaults = [new TapTimes { LongestMs = 250, HeldMs = 251 }] });
		var followed = runtime.Follow<TapTimes>();
		Press(8);

		Assert.Equal((300.0, 251.0), (followed.Current.LongestMs, followed.Current.HeldMs));
	}

	[Fact]
	public void SettingsOfAnExtension_AreTakenValueByValue()
	{
		var runtime = Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [],
			Defaults = [new Tempo { Wait = TimeSpan.FromMilliseconds(5), How = Tempo.Kind.Soft, Twice = true }],
			DefaultsOfThisPc = Pc(new Tempo { Strength = 2, Steps = 7, Wait = TimeSpan.FromMilliseconds(6) }),
		});

		Assert.Equal(new() { Name = "Loud", Strength = 2, Wait = TimeSpan.FromMilliseconds(5), Steps = 7, Twice = true, How = Tempo.Kind.Soft, Sound = "bang" },
			runtime.Follow(new Tempo { Name = "Loud", Sound = "bang" }).Current);
	}

	[Fact]
	public void TwoOfTheSame_AreRefused()
	{
		Assert.Contains("TapTimes", Assert.Throws<InvalidOperationException>(() => Build(new() { Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [], Defaults = [new TapTimes(), new TapTimes()] })).Message);
		Assert.Throws<InvalidOperationException>(static () => new Layer("a").Defaults(new TapTimes()).Defaults<TapTimes>(static times => times));
		Assert.Throws<InvalidOperationException>(static () => Layer.Main.Defaults(new TapTimes()));
	}

	// ---- In use -----------------------------------------------------------------------------------

	[Fact]
	public void ASinglePlace_CountsBeforeEverything()
	{
		Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, Defaults = [new TapTimes { HeldMs = 100 }],
			Routes =
			[
				new HeldButton { Button = Button(1) }.RouteTo(_Output.BindButton(1)),
				new HeldButton { Button = Button(1), HeldMs = 50 }.RouteTo(_Output.BindButton(2)),
				new HeldButton { Button = Button(1), Times = new() { Name = "Long", HeldMs = 200 } }.RouteTo(_Output.BindButton(3)),
			],
		});
		Press(1);
		Assert.Equal("000", Shown());
		Step(50);
		Assert.Equal("010", Shown());
		Step(50);
		Assert.Equal("110", Shown());
		Step(100);
		Assert.Equal("111", Shown());

		string Shown() => string.Concat(Enumerable.Range(1, 3).Select(button => _Output.GetButtonState(button) ? '1' : '0'));
	}

	/// <summary>A press that has begun ends as it began, although the mode is another one by then.</summary>
	[Fact]
	public void WhatHasBegun_KeepsItsValues()
	{
		var combat = new Layer("combat").Defaults(new TapTimes { HeldMs = 1000 });
		Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, Layers = [combat], Defaults = [new TapTimes { HeldMs = 100 }],
			Routes = [new HeldButton { Button = Button(1) }.RouteTo(_Output.BindButton(1)), Button(8).UseLayer(combat)],
		});
		Press(1);
		Press(8);
		Assert.True(Step(100));
		Press(1, false);
		Press(1);
		Assert.False(Step(100));
		Assert.True(Step(900));
	}

	/// <summary>The shared margins are a part of the travel, which is 2 here.</summary>
	[Fact]
	public void AZone_KeepsItsMarginUntilTheAxisIsOut()
	{
		var combat = new Layer("combat").Defaults(new ZoneSettings { Margin = 0.15 });
		Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, Layers = [combat], Defaults = [new ZoneSettings { Margin = 0.05 }],
			Routes =
			[
				X.InZone(0, 0.2).RouteTo(_Output.BindButton(1)), X.InZone(0, 0.2, margin: 0.05).RouteTo(_Output.BindButton(2)),
				Button(8).UseLayer(combat),
			],
		});
		Assert.True(At(0.1));
		Assert.True(At(0.29));
		Assert.False(_Output.GetButtonState(2));
		Press(8);
		Assert.False(At(0.31));
		Assert.True(At(0.1));
		Assert.True(At(0.45));
		Press(8, false);
		Assert.True(At(0.45));
		Assert.False(At(0.51));
	}

	[Fact]
	public void ThePulseOfAZone_Follows()
	{
		Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, Defaults = [new ZoneSettings { PulseMs = 80 }],
			Routes =
			[
				X.RouteWhenInRange(0.3, 0.6, _Output.BindButton(1), new() { Mode = AxisZoneTriggerMode.Pulse }),
				X.RouteWhenInRange(0.3, 0.6, _Output.BindButton(2), new() { Mode = AxisZoneTriggerMode.Pulse, PulseDuration = TimeSpan.FromMilliseconds(20) }),
				X.RouteWhenInRange(0.3, 0.6, _Output.BindButton(3), new() { Mode = AxisZoneTriggerMode.Pulse, Settings = new() { Name = "Long", PulseMs = 200 } }),
			],
		});
		At(0.4);
		Step(20);
		Assert.Equal((true, false, true), Shown());
		Step(60);
		Assert.Equal((false, false, true), Shown());
		Step(120);
		Assert.Equal((false, false, false), Shown());

		(bool, bool, bool) Shown() => (_Output.GetButtonState(1), _Output.GetButtonState(2), _Output.GetButtonState(3));
	}

	// ---- While it runs ----------------------------------------------------------------------------

	[Fact]
	public void AChange_CountsFromTheNextFrameOn()
	{
		var combat = new Layer("combat").Defaults(new TapTimes { HeldMs = 200 });
		var runtime = Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, EnableLiveTuning = true, Layers = [combat], Routes = [Button(8).UseLayer(combat)], Defaults = [new TapTimes { LongestMs = 250 }],
		});
		var (plain, quick) = (runtime.Follow<TapTimes>(), runtime.Follow(new TapTimes { Name = "Quick", LongestMs = 100 }));
		Press(8);
		Assert.Equal((250.0, 200.0, 100.0, 200.0), Now());

		Assert.True(runtime.TryChange(new()
		{
			Defaults = [new TapTimes { LongestMs = 240 }], DefaultsOfThisPc = Pc(new TapTimes { HeldMs = 90 }), Named = [new TapTimes { Name = "Quick", LongestMs = 110 }],
			Layers = [new Layer("Combat").Defaults(new TapTimes { LongestMs = 190 })],
		}));
		Assert.Equal((250.0, 200.0, 100.0, 200.0), Now());
		Step();
		Assert.Equal((190.0, 90.0, 110.0, 90.0), Now());
		Press(8, false);
		Assert.Equal((240.0, 90.0, 110.0, 90.0), Now());

		// One that comes later has the changed values too.
		Assert.Equal((240.0, 90.0), runtime.Follow<TapTimes>().Current is var late ? (late.LongestMs, late.HeldMs) : default);

		(double, double, double, double) Now() => (plain.Current.LongestMs, plain.Current.HeldMs, quick.Current.LongestMs, quick.Current.HeldMs);
	}

	[Fact]
	public void WithoutTuningOrDefaults_NothingCanChange()
	{
		Assert.False(Build(new() { Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [], Defaults = [] }).TryChange(new()));
		_Runtime!.Dispose();
		Assert.False(Build(new() { Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [], EnableLiveTuning = true }).TryChange(new()));
		_Runtime.Dispose();
		Assert.True(Build(new() { Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [], EnableLiveTuning = true, Defaults = [] }).TryChange(new()));
	}

	[Fact]
	public void AFrame_AllocatesNothing()
	{
		var combat = new Layer("combat").Defaults(new TapTimes { HeldMs = 5 }).Defaults(new ZoneSettings { Margin = 0.1, PulseMs = 10 });
		var runtime = Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, EnableLiveTuning = true, Layers = [combat], Defaults = [new TapTimes { HeldMs = 2 }],
			Routes =
			[
				new HeldButton { Button = Button(1) }.RouteTo(_Output.BindButton(1)), X.InZone(0, 0.5).RouteTo(_Output.BindButton(2)),
				X.RouteWhenInRange(0.3, 0.6, _Output.BindButton(3), new() { Mode = AxisZoneTriggerMode.Pulse }), Button(8).UseLayer(combat),
			],
		});
		for (var index = 0; index < 60; index++)
		{
			Move(index);
		}

		Assert.True(runtime.TryChange(new() { Defaults = [new TapTimes { HeldMs = 3 }] }));
		var start = AllocatedBytes.Start();
		for (var index = 0; index < 200; index++)
		{
			Move(index);
		}

		Assert.Equal(0, AllocatedBytes.Since(start));

		void Move(int index)
		{
			_Stick.SetButtonState(1, index % 7 < 5);
			_Stick.SetButtonState(8, index % 20 < 10);
			_Stick.SetAxisValue(Axis.X, index % 10 / 10.0);
			Step();
		}
	}

	// ---- This PC ----------------------------------------------------------------------------------

	private const string Stored = """
		{
			"formatVersion": 1,
			"defaults": [
				{ "type": "tapTimes", "values": { "longestMs": 300, "heldMs": 450, "pulseMs": "long", "later": 5 } },
				{ "type": "test.tempo", "values": { "waitMs": 12, "how": "soft", "twice": true, "sound": "pop" } },
				{ "type": "zoneSettings", "package": "Other", "values": { "margin": 0.5 } }
			]
		}
		""";

	/// <summary>What is in the file counts also where it is the usual value. What can't be read, or is of somebody else, says nothing.</summary>
	[Fact]
	public void TheFileOfThisPc_IsRead()
	{
		var path = Path.Combine(Path.GetTempPath(), $"sharpsticks-{Guid.NewGuid():N}.json");
		try
		{
			File.WriteAllText(path, Stored);
			var pc = SharedSettings.ReadThisPc(path);

			var times = Assert.IsType<TapTimes>(pc.Find<TapTimes>());
			Assert.Equal((300.0, 450.0, 50.0), (times.LongestMs, times.HeldMs, times.PulseMs));
			Assert.Equal(["LongestMs", "HeldMs"], times.EvenIfUsual);
			Assert.Equal((TimeSpan.FromMilliseconds(12), Tempo.Kind.Soft, true, "pop"), pc.Find<Tempo>() is { } tempo ? (tempo.Wait, tempo.How, tempo.Twice, tempo.Sound) : default);
			Assert.Null(pc.Find<ZoneSettings>());

			File.WriteAllText(path, "{ nonsense");
			Assert.Throws<InvalidOperationException>(() => SharedSettings.ReadThisPc(path));
			File.WriteAllText(path, """{ "formatVersion": 99 }""");
			Assert.Contains("later version", Assert.Throws<InvalidOperationException>(() => SharedSettings.ReadThisPc(path)).Message);
		}
		finally
		{
			File.Delete(path);
		}

		Assert.Null(SharedSettings.ReadThisPc(path).Find<TapTimes>());
	}
}
