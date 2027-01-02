namespace SharpSticks.Tests;

/// <summary>
/// That a frame allocates nothing in what <see cref="AllocationTests"/> doesn't have. A frame that leaves garbage brings
/// on a collection, which stops the loop for milliseconds.
/// </summary>
public sealed class FrameGarbageTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeJoystickDevice _Throttle;
	private readonly FakeOutputDevice _Output;
	private readonly CountingSynthesizer _Synthesizer = new();

	public FrameGarbageTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Slider1).AddButtons(8).Build();
		_Throttle = _Fakes.AddInputDevice("Throttle").AddAxis(Axis.X).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Rx).AddAxis(Axis.Ry).AddButtons(12).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private IFakesOutputRuntimeContext Build(ImmutableArray<Layer> layers, params IConfigurableRoute[] routes) =>
		_Fakes.BuildRuntime(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, InputSynthesizer = _Synthesizer, Layers = layers, Routes = [..routes],
		});

	private IFakesOutputRuntimeContext Build(params IConfigurableRoute[] routes) => Build([], routes);

	/// <param name="runtime">What is measured.</param>
	/// <param name="act">Sets the inputs for the frame with this number. It may not allocate either.</param>
	private static void AssertNoGarbage(IFakesOutputRuntimeContext runtime, Action<int> act)
	{
		// Whatever the first use of anything costs is not what is asked here.
		Run();
		var start = AllocatedBytes.Start();
		Run();
		Assert.Equal(0, AllocatedBytes.Since(start));
		return;

		void Run()
		{
			for (var frame = 0; frame < 120; frame++)
			{
				act(frame);
				runtime.ProcessFrame(FromTicks(4 * TicksPerMillisecond));
			}
		}
	}

	/// <summary>
	/// For frames that hand something to the thread pool. Its queue is shared with all other tests, and grows once in a
	/// while on the thread that adds to it. What the frame itself allocates would be there every time.
	/// </summary>
	/// <param name="measure">The bytes of one round.</param>
	private static void AssertNoGarbageInOneOf(Func<long> measure)
	{
		measure();
		var allocated = new long[5];
		for (var round = 0; round < allocated.Length; round++)
		{
			allocated[round] = measure();
		}

		Assert.Contains(0L, allocated);
	}

	private static long Allocates(IFakesOutputRuntimeContext runtime, int frames = 3)
	{
		var start = AllocatedBytes.Start();
		for (var frame = 0; frame < frames; frame++)
		{
			runtime.ProcessFrame(FromTicks(4 * TicksPerMillisecond));
		}

		return AllocatedBytes.Since(start);
	}

	/// <summary>Points, a round deadzone, trim, an axis that stays, steps and zones with a side, all of them moving.</summary>
	[Fact]
	public void EverythingThatMovesAxes()
	{
		var (x, y, slider) = (_Stick.BindAxis(Axis.X), _Stick.BindAxis(Axis.Y), _Stick.BindAxis(Axis.Slider1));
		var (deadzone, other) = RoundDeadzone.ForBoth(x, y);
		using var runtime = _Fakes.BuildRuntime(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, InputSynthesizer = _Synthesizer, AtStart = [_Output.BindAxis(Axis.X).StartAt(-1)],
			Routes =
			[
				x.RouteTo(_Output.BindAxis(Axis.X), modifier: deadzone.Then(new PointsCurve { Points = [default, new(0.5, 0.2), new(1, 1)], Rounded = true, SameOnBothSides = true })),
				y.RouteTo(_Output.BindAxis(Axis.Y), modifier: other.Then(new Trim { Hold = _Stick.BindButton(1), More = _Stick.BindButton(2), BackToZero = _Stick.BindButton(3) })),
				new MovedAxis { MovedBy = slider, More = _Stick.BindButton(4) }.RouteTo(_Output.BindAxis(Axis.Rx)),
				x.MergeWith(y, new() { OutputBinding = _Output.BindAxis(Axis.Ry), Mode = MergeMode.FartherFromCenter }),
				slider.RouteSteps(new() { More = _Output.BindButton(1), Less = _Output.BindButton(2), PulseDuration = FromTicks(4 * TicksPerMillisecond) }),
				slider.RouteWhenInRange(0.2, 0.6, _Output.BindButton(3), new() { Entry = ZoneEntry.FromBelow, Mode = AxisZoneTriggerMode.Pulse }),
				slider.InZone(0.2, 0.6, entry: ZoneEntry.FromAbove).RouteTo(_Output.BindButton(4)),
				slider.InZone(0.2, 0.6).RouteTo(_Output.BindButton(5)),
			],
		});
		AssertNoGarbage(runtime, frame =>
		{
			_Stick.SetAxisValue(Axis.X, frame % 20 / 10.0 - 1.0);
			_Stick.SetAxisValue(Axis.Y, frame % 14 / 7.0 - 1.0);
			_Stick.SetAxisValue(Axis.Slider1, frame % 40 / 20.0 - 1.0);
			for (var button = 1; button <= 4; button++)
			{
				if (frame % (7 * button) < 3)
				{
					_Stick.PressButton(button);
				}
				else
				{
					_Stick.ReleaseButton(button);
				}
			}
		});
	}

	/// <summary>Ways to press, hats, what moves axes, macros that repeat and times that are set once, all in one setup.</summary>
	[Fact]
	public void EverythingOfFormat15_InOneSetup()
	{
		var hats = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(12).AddHats(2).Build();
		var (x, y, slider) = (_Stick.BindAxis(Axis.X), _Stick.BindAxis(Axis.Y), _Stick.BindAxis(Axis.Slider1));
		var (deadzone, other) = RoundDeadzone.ForBoth(x, y);
		IButtonSource Button(int button) => _Stick.BindButton(button);
		var wait = Macros.WaitFor(FromTicks(6 * TicksPerMillisecond));
		var alone = new Layer("alone") { TakesOverNothing = true }.Defaults(new TapTimes { LongestMs = 20 });
		using var runtime = _Fakes.BuildRuntime(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, InputSynthesizer = _Synthesizer, Layers = [alone], AtStart = [hats.BindAxis(Axis.Z).StartAt(-1)],
			Defaults = [new TapTimes { LongestMs = 30, HeldMs = 10, SecondPressMs = 30, PulseMs = 8 }, new MacroTimes { PauseMs = 5 }, new ZoneSettings { PulseMs = 8 }],
			Routes =
			[
				x.RouteTo(_Output.BindAxis(Axis.X), modifier: deadzone.Then(new PointsCurve { Points = [default, new(0.5, 0.2), new(1, 1)], Rounded = true, SameOnBothSides = true })),
				y.RouteTo(_Output.BindAxis(Axis.Y), modifier: other.Then(new Trim { Hold = Button(1), More = Button(2), Less = Button(3) })),
				new MovedAxis { MovedBy = slider, More = Button(4) }.RouteTo(_Output.BindAxis(Axis.Rx)),
				x.MergeWith(y, new() { OutputBinding = _Output.BindAxis(Axis.Ry), Mode = MergeMode.CloserToCenter }),
				slider.RouteSteps(new() { More = hats.BindButton(1), Less = hats.BindHat(2, HatDirection.Down) }),
				slider.RouteWhenInRange(0.2, 0.6, hats.BindButton(2), new() { Entry = ZoneEntry.FromBelow, Mode = AxisZoneTriggerMode.Pulse }),
				Button(1).Tapped().RouteTo(hats.BindHat(1, HatDirection.Up)),
				Button(1).HeldFor().RouteTo(hats.BindHat(1, HatDirection.Right)),
				Button(2).PressedTwice().RouteTo(hats.BindButton(3)),
				Button(2).PressedOnce().RouteTo(hats.BindButton(4)),
				Button(3).Toggled().RouteTo(hats.BindButton(5)),
				Button(3).ToggledOrHeld().RouteTo(hats.BindButton(6)),
				Button(4).PressedWhile(Button(1)).RouteTo(hats.BindButton(7)),
				Button(4).RouteToMouseMove(MouseMoveDirection.Right),
				new ButtonMacroRoute
				{
					Binding = Button(5), Repeat = MacroRepeat.WhileHeld(),
					OnPress = [hats.BindHat(2, HatDirection.Left).Press(), wait, hats.BindHat(2, HatDirection.Left).Release(), hats.BindAxis(Axis.X).MoveTo(0.5, FromTicks(8 * TicksPerMillisecond))],
				},
				new ButtonMacroRoute { Binding = Button(6), Repeat = MacroRepeat.Times(3), OthersWait = true, OnPress = [hats.BindButton(8).Press(), wait, hats.BindButton(8).Release()] },
				new ButtonMacroRoute { Binding = Button(7), OnPress = [hats.BindButton(9).Press(), Macros.WaitForRelease(), hats.BindButton(9).Release(), Macros.WaitForNextPress(FromTicks(200 * TicksPerMillisecond)), Macros.WaitWhileHolding()] },
				x.RouteTo(hats.BindAxis(Axis.Y)).In(alone),
				Button(8).UseLayer(alone),
			],
		});
		var (pushed, pressed) = (0, 0);
		AssertNoGarbage(runtime, frame =>
		{
			pushed |= (hats.GetHat(1) is { } first ? 1 << (int)first : 0) | (hats.GetHat(2) is { } second ? 1 << (int)second : 0);
			for (var button = 1; button <= 9; button++)
			{
				pressed |= hats.GetButtonState(button) ? 1 << button : 0;
			}

			_Stick.SetAxisValue(Axis.X, frame % 20 / 10.0 - 1.0);
			_Stick.SetAxisValue(Axis.Y, frame % 14 / 7.0 - 1.0);
			_Stick.SetAxisValue(Axis.Slider1, frame % 40 / 20.0 - 1.0);
			_Stick.SetButtonState(1, frame % 23 is < 2 or (> 9 and < 16));
			_Stick.SetButtonState(2, frame % 30 is < 2 or 4 or 5 or 18);
			_Stick.SetButtonState(3, frame % 11 < 4);
			_Stick.SetButtonState(4, frame % 13 < 8);
			_Stick.SetButtonState(5, frame % 40 < 20);
			_Stick.SetButtonState(6, frame % 40 == 25);
			_Stick.SetButtonState(7, frame % 9 < 4);
			_Stick.SetButtonState(8, frame % 60 > 52);
		});

		// Each of them did something, or nothing was measured.
		Assert.Equal((1 << 10) - 2, pressed);
		foreach (var direction in (HatDirection[])[HatDirection.Up, HatDirection.Right, HatDirection.Down, HatDirection.Left])
		{
			Assert.NotEqual(0, pushed & (1 << (int)direction));
		}
	}

	[Fact]
	public void LayerChanges_AndWhatTheyDo()
	{
		var wait = Macros.WaitFor(FromTicks(6 * TicksPerMillisecond));
		var flight = new Layer("flight")
		{
			OnActivated = [_Output.BindButton(4).Press(), wait, Macros.PressKey(NamedKey.F1), Macros.ReleaseKey(NamedKey.F1)],
			OnDeactivated = [_Output.BindButton(4).Release(), wait, Macros.Scroll(ScrollDirection.Up)],
		};
		// The one in between does nothing itself.
		var landing = new Layer("landing");
		var docking = new Layer("docking", "landing") { OnActivated = [_Output.BindButton(5).Press()], OnDeactivated = [_Output.BindButton(5).Release()] };
		using var runtime = Build([flight, landing, docking],
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), scale: 0.5).In(flight),
			_Stick.BindButton(1).UseLayer(flight),
			_Stick.BindButton(2).CycleLayers([landing, docking]),
			_Stick.BindButton(3).ComplexRoute(new() { OnPress = [Macros.ActivateLayer(docking)], OnRelease = [Macros.DeactivateLayer("docking")] }));

		var (pressed, keys) = (0, _Synthesizer.Calls);
		AssertNoGarbage(runtime, frame =>
		{
			_Stick.SetAxisValue(Axis.X, frame % 3 * 0.3);
			_Stick.SetButtonState(1, frame % 24 is >= 2 and < 8);
			_Stick.SetButtonState(2, frame % 24 is 10 or 14);
			_Stick.SetButtonState(3, frame % 24 is >= 17 and < 21);
			pressed += _Output.GetButtonState(4) ? 1 : 0;
			pressed += _Output.GetButtonState(5) ? 1000 : 0;
		});
		Assert.True(pressed % 1000 > 0 && pressed > 1000);
		Assert.True(_Synthesizer.Calls > keys);
	}

	[Fact]
	public void MacrosWithWaits_KeysAndMouse()
	{
		var wait = Macros.WaitFor(FromTicks(6 * TicksPerMillisecond));
		ButtonMacroRoute Macro(int button, MacroReentry reentry) => new()
		{
			Binding = _Stick.BindButton(button),
			Reentry = reentry,
			OnPress =
			[
				_Output.BindButton(button).Press(), Macros.PressKey(NamedKey.A), wait, Macros.PressMouseButton(OutputMouseButton.Left),
				Macros.MoveMouse(3, -2), Macros.CenterMouse(), wait, Macros.Scroll(ScrollDirection.Down),
				Macros.ReleaseMouseButton(OutputMouseButton.Left), Macros.ReleaseKey(NamedKey.A), _Output.BindButton(button).Release(),
			],
			OnRelease = [_Output.BindButton(button + 4).Press(), wait, _Output.BindButton(button + 4).Release()],
		};

		using var runtime = Build(Macro(1, MacroReentry.QueueUntilDone), Macro(2, MacroReentry.CancelAndRestart), Macro(3, MacroReentry.DropIfBusy));
		AssertNoGarbage(runtime, frame =>
		{
			_Stick.SetButtonState(1, frame % 12 < 5);
			_Stick.SetButtonState(2, frame % 6 < 3);
			_Stick.SetButtonState(3, frame % 4 < 2);
		});
		Assert.True(_Synthesizer.Calls > 100);
	}

	[Fact]
	public void AStepOfTheUsersOwn_ThatNamesWhatItPresses()
	{
		using var runtime = Build(new ButtonMacroRoute
		{
			Binding = _Stick.BindButton(1),
			OnPress = [new CustomTypeTests.Burst { Button = _Output.BindButton(1), Times = 3, Hold = FromTicks(5 * TicksPerMillisecond), Along = NamedKey.B }],
		});
		AssertNoGarbage(runtime, frame => _Stick.SetButtonState(1, frame % 20 < 2));
		Assert.True(_Synthesizer.Calls > 10);
	}

	[Fact]
	public void KeyboardAndMouse()
	{
		var (mouse, keyboard) = (_Fakes.HostInput.Mouse, _Fakes.HostInput.Keyboard);
		using var runtime = Build(
			Keyboard.Key(NamedKey.W).RouteTo(_Output.BindButton(1)),
			Keyboard.Key(NamedKey.Q).RouteToKey(NamedKey.E),
			Mouse.Left.RouteTo(_Output.BindButton(2)),
			Mouse.X.AsVirtualStick(100, Mouse.Right).RouteTo(_Output.BindAxis(Axis.X)),
			Mouse.Y.RouteTo(_Output.BindAxis(Axis.Y)));
		AssertNoGarbage(runtime, frame =>
		{
			keyboard.SetKey(NamedKey.W, frame % 4 < 2);
			keyboard.SetKey(NamedKey.Q, frame % 6 < 3);
			mouse.SetButton(NamedMouseButton.Left, frame % 5 < 2);
			mouse.SetButton(NamedMouseButton.Right, frame % 30 == 0);
			mouse.Move(frame % 7, 3 - frame % 7);
			mouse.Scroll(120);
		});
		Assert.NotEqual(0.0, _Output.GetAxisValue(Axis.X));
	}

	[Fact]
	public void MouseMovementAndScroll()
	{
		using var runtime = Build(
			_Stick.BindAxis(Axis.X).RouteToMouse(MouseDirection.X, modifier: new AxisCurve { Max = 0.8, Exponent = 2 }),
			_Stick.BindAxis(Axis.Y).RouteToMouse(MouseDirection.Y),
			_Stick.BindAxis(Axis.X).RouteToScroll(ScrollAxis.Vertical, sensitivity: 100),
			_Stick.BindAxis(Axis.Y).RouteToScroll(ScrollAxis.Horizontal, MouseScrollUnit.HighResolution),
			_Stick.BindButton(1).RouteToScroll(ScrollDirection.Up),
			_Stick.BindButton(2).RouteToMouse(OutputMouseButton.Right));
		AssertNoGarbage(runtime, frame =>
		{
			_Stick.SetAxisValue(Axis.X, 0.5 + frame % 5 * 0.1);
			_Stick.SetAxisValue(Axis.Y, -0.9 + frame % 5 * 0.1);
			_Stick.SetButtonState(1, frame % 4 < 2);
			_Stick.SetButtonState(2, frame % 6 < 3);
		});
		Assert.True(_Synthesizer.Calls > 200);
	}

	/// <summary>Both halves stand still, or only one of them, and what their blend holds fades meanwhile.</summary>
	[Fact]
	public void LayerChanges_WithAFineAxis_AndMergedAxes()
	{
		var lever = _Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned };
		var blend = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.2 }, ModifierAxes = [lever], Stateful = true, OffsetDecayTime = TimeSpan.FromSeconds(1),
		};
		var (both, coarse) = (new Layer("both"), new Layer("coarse"));
		using var runtime = Build([both, coarse],
			_Stick.BindAxis(Axis.X).RouteWithFineAxis(new()
			{
				CoarseAxis = _Output.BindAxis(Axis.X), FineAxis = _Output.BindAxis(Axis.Y), FineAxisScale = 0.5, Modifier = blend, SwitchAxes = [lever],
			}),
			_Stick.BindAxis(Axis.X).MergeWith(_Stick.BindAxis(Axis.Y), new() { OutputBinding = _Output.BindAxis(Axis.Rx), First = new() { Modifier = blend }, Second = new() { Modifier = blend }, Modifier = blend }),
			_Throttle.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)).In(both),
			_Throttle.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y)).In(both),
			_Throttle.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Rx)).In(both),
			_Throttle.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)).In(coarse),
			_Stick.BindButton(1).UseLayer(both), _Stick.BindButton(2).UseLayer(coarse));
		_Throttle.SetAxisValue(Axis.X, 0.75);
		var inLayer = 0;
		AssertNoGarbage(runtime, frame =>
		{
			_Stick.SetAxisValue(Axis.X, frame % 7 * 0.1);
			_Stick.SetAxisValue(Axis.Slider1, frame % 11 * 0.1);
			_Stick.SetButtonState(1, frame % 12 is >= 2 and < 5);
			_Stick.SetButtonState(2, frame % 12 is >= 7 and < 10);
			inLayer += _Output.GetAxisValue(Axis.X) == 0.75 ? 1 : 0;
		});
		Assert.True(inLayer > 50);
	}

	[Fact]
	public void ASplitAxis_WithASmoothedHalf()
	{
		using var runtime = Build(_Stick.BindAxis(Axis.X).SplitIntoHalves(new()
		{
			Lower = new() { OutputBinding = _Output.BindAxis(Axis.X), Modifier = new AxisCurve { Exponent = 2.0 }.Smoothed(TimeSpan.FromMilliseconds(50)) },
			Upper = new() { OutputBinding = _Output.BindAxis(Axis.Y) },
			Gap = 0.05,
		}));
		var (lower, upper) = (0, 0);
		AssertNoGarbage(runtime, frame =>
		{
			lower += _Output.GetAxisValue(Axis.X) > -1.0 ? 1 : 0;
			upper += _Output.GetAxisValue(Axis.Y) > -1.0 ? 1 : 0;
			_Stick.SetAxisValue(Axis.X, frame % 21 / 10.0 - 1.0);
		});
		Assert.True(lower > 0 && upper > 0);
	}

	[Theory]
	[InlineData(FineAxisOverflow.CoarseTakesOver)]
	[InlineData(FineAxisOverflow.StopAtEnd)]
	public void TheFineAxis_OnBothSidesOfItsLever(FineAxisOverflow overflow)
	{
		ImmutableArray<IAxisModifier> levers = [_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned }];
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0, Exponent = 1.8 },
			PrecisionCurve = new AxisCurve { Max = 0.2 },
			ModifierAxes = levers,
			Stateful = true,
		};
		using var runtime = Build(_Stick.BindAxis(Axis.Y).RouteWithFineAxis(new()
		{
			CoarseAxis = _Output.BindAxis(Axis.Y),
			FineAxis = _Output.BindAxis(Axis.Ry),
			FineAxisScale = 0.1,
			SwitchAxes = levers,
			SwitchThreshold = 0.9,
			Overflow = overflow,
			Modifier = blended,
		}));
		var (coarse, fine) = (0, 0);
		AssertNoGarbage(runtime, frame =>
		{
			coarse += _Output.GetAxisValue(Axis.Y) != 0 ? 1 : 0;
			fine += _Output.GetAxisValue(Axis.Ry) != 0 ? 1 : 0;
			_Stick.SetAxisValue(Axis.Slider1, frame % 40 < 20 ? 0.95 : 0.1);
			_Stick.SetAxisValue(Axis.Y, frame % 9 * 0.02);
		});
		Assert.True(coarse > 0 && fine > 0);
	}

	[Fact]
	public void SeveralModifiersOneAfterTheOther()
	{
		var blend = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Exponent = 1.8 }, PrecisionCurve = new AxisCurve { Max = 0.2 }.Then(new AxisCurve { Exponent = 1.2 }), Stateful = true,
			ModifierAxes = [_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned }], LeverSmoothingTimeConstant = FromTicks(20 * TicksPerMillisecond),
		};
		using var runtime = Build(_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), modifier: blend.Then(new AxisCurve { Max = 0.9 }).Then(blend)));
		var moved = 0;
		AssertNoGarbage(runtime, frame =>
		{
			moved += _Output.GetAxisValue(Axis.X) != 0 ? 1 : 0;
			_Stick.SetAxisValue(Axis.Slider1, frame % 40 / 40.0);
			_Stick.SetAxisValue(Axis.X, frame % 9 * 0.1);
		});
		Assert.True(moved > 0);
	}

	[Fact]
	public void ASmoothedLever_ThatArrivesAndMovesAgain()
	{
		using var runtime = Build(_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), modifier: new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.2 },
			ModifierAxes = [_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned }], LeverSmoothingTimeConstant = FromTicks(2 * TicksPerMillisecond),
		}));
		_Stick.SetAxisValue(Axis.X, 0.5);
		var (waiting, ticking) = (0, 0);
		AssertNoGarbage(runtime, frame =>
		{
			_Stick.SetAxisValue(Axis.Slider1, frame % 60 < 30 ? 1.0 : 0.0);
			_ = runtime.ComputeWaitTimeoutMs() == Timeout.Infinite ? waiting++ : ticking++;
		});
		Assert.True(waiting > 20 && ticking > 20);
	}

	[Fact]
	public void PausingAndGoingOn()
	{
		var flight = new Layer("flight") { OnActivated = [_Output.BindButton(4).Press()] };
		using var runtime = Build([flight],
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(2).RouteToKey(NamedKey.A),
			_Stick.BindAxis(Axis.Y).RouteToMouse(MouseDirection.Y),
			_Stick.BindButton(4).UseLayer(flight),
			_Stick.BindButton(3).ComplexRoute(new()
			{
				OnPress = [_Output.BindButton(3).Press(), Macros.WaitFor(FromSeconds(1)), _Output.BindButton(3).Release()],
			}));
		_Stick.SetAxisValue(Axis.X, 0.4);
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Stick.PressButton(4);
		AssertNoGarbage(runtime, frame =>
		{
			_Stick.SetButtonState(3, frame % 4 < 2);
			if (frame % 6 == 5)
			{
				runtime.Pause();
				runtime.Resume();
			}
		});
		Assert.True(_Output.GetButtonState(1));
	}

	[Fact]
	public void AProgramThatComesToTheFront()
	{
		var game = ProcessEvents.For("Game.exe");
		var flight = new Layer("flight") { OnActivated = [Macros.PressKey(NamedKey.F1), Macros.ReleaseKey(NamedKey.F1)] };
		using var runtime = Build([flight],
			game.Focused.UseLayer(flight),
			game.Running.RouteTo(_Output.BindButton(1)),
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)).In(flight));

		// The fake programs allocate when they change, so only the frames after that count.
		for (var round = 0; round < 6; round++)
		{
			_Fakes.HostInput.SetProcess("Game", running: round % 2 == 0, focused: round % 2 == 0);
			var allocated = Allocates(runtime);
			Assert.Equal(round % 2 == 0, _Output.GetButtonState(1));
			if (round >= 2)
			{
				Assert.Equal(0, allocated);
			}
		}

		Assert.Equal(6, _Synthesizer.Calls);
	}

	[Fact]
	public void ALostDevice_AndItsReturn()
	{
		using var runtime = Build(
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Throttle.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y)),
			_Throttle.BindButton(1).RouteTo(_Output.BindButton(1)),
			// The one that comes back lacks it, so the frame also has something to put in its place.
			_Throttle.BindButton(8).RouteTo(_Output.BindButton(8)));
		runtime.DeviceStatusChanged += static (_, _) => { };
		runtime.ProcessWithDefaultFrameTime();

		var id = 40;
		AssertNoGarbageInOneOf(() =>
		{
			// The thread that sets the device prepares everything, and may allocate for it.
			var back = _Fakes.AddInputDevice("Throttle", id++).AddAxis(Axis.X).AddButtons(4).Build();
			back.SetAxisValue(Axis.X, 0.5);
			runtime.SetDevice(_Throttle.DeviceId, null);
			var allocated = Allocates(runtime);
			Assert.Equal(0.0, _Output.GetAxisValue(Axis.Y));

			runtime.SetDevice(_Throttle.DeviceId, back);
			allocated += Allocates(runtime);
			Assert.Equal(0.5, _Output.GetAxisValue(Axis.Y), 3);
			return allocated;
		});
	}

	[Fact]
	public void ADeviceThatCanNotBeRead()
	{
		using var runtime = Build(
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Throttle.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y)),
			Keyboard.Key(NamedKey.W).RouteTo(_Output.BindButton(1)),
			Mouse.Left.RouteTo(_Output.BindButton(2)));
		var failures = 0;
		runtime.DeviceStatusChanged += (_, status) => failures += status == InputDeviceStatus.ReadFailed ? 1 : 0;
		runtime.ProcessWithDefaultFrameTime();

		AssertNoGarbageInOneOf(() =>
		{
			Fail("It can't be read.");
			var allocated = Allocates(runtime);
			Fail(null);
			return allocated + Allocates(runtime);
		});
		Assert.Equal(6, failures);
		return;

		void Fail(string? error) =>
			_Throttle.ReadError = _Fakes.HostInput.Keyboard.FailWith = _Fakes.HostInput.Mouse.FailWith = error;
	}

	/// <summary>The fake one keeps a list of its events.</summary>
	private sealed class CountingSynthesizer : IInputSynthesizer
	{
		public int Calls { get; private set; }

		public void KeyDown(Key key) => Calls++;
		public void KeyUp(Key key) => Calls++;
		public void MouseButtonDown(OutputMouseButton button) => Calls++;
		public void MouseButtonUp(OutputMouseButton button) => Calls++;
		public void MoveMouseRelative(int dx, int dy) => Calls++;
		public void MoveMouseAbsolute(double x, double y) => Calls++;
		public void Scroll(int vertical, int horizontal, MouseScrollUnit unit = MouseScrollUnit.Notch) => Calls++;
		public void Flush() { }
	}
}
