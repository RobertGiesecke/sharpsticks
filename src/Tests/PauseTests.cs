namespace SharpSticks.Tests;

using SharpSticks.InputSynthesis.Keyboard;
using static FakeInputSynthesizer;

/// <summary>Library design, section 6c "Paused": letting go must not do anything.</summary>
public sealed class PauseTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private readonly FakeInputSynthesizer _Synth = new();

	public PauseTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(6).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(6).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	[Fact]
	public void Pause_ReleasesButtonsAndKeys_AndAHeldOneIsDownAgainAfterwards()
	{
		using var runtime = Build(Options(
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(2).RouteToKey(NamedKey.A)));
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));

		runtime.Pause();
		Assert.True(runtime.IsPaused);
		Assert.False(_Output.GetButtonState(1));
		Assert.Equal([EventKind.KeyDown, EventKind.KeyUp], _Synth.Events.Select(static e => e.Kind));

		_Stick.ReleaseButton(2);
		runtime.Resume();
		Assert.False(runtime.IsPaused);
		Assert.True(_Output.GetButtonState(1));
		Assert.Equal(2, _Synth.Events.Count);
	}

	[Fact]
	public void Pause_PutsAxesWhereANeutralInputPutsThem_AndResumeReadsThemFresh()
	{
		using var runtime = Build(Options(
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Stick.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.Y), scale: 0.5, offset: 0.25)));
		_Stick.SetAxisValue(Axis.X, 0.8);
		_Stick.SetAxisValue(Axis.Y, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), 6);
		Assert.Equal(0.75, _Output.GetAxisValue(Axis.Y), 6);

		runtime.Pause();
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 6);
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.Y), 6);

		_Stick.SetAxisValue(Axis.X, -0.3);
		runtime.Resume();
		Assert.Equal(-0.3, _Output.GetAxisValue(Axis.X), 6);
		Assert.Equal(0.75, _Output.GetAxisValue(Axis.Y), 6);
	}

	[Fact]
	public void WhilePaused_KeepsOrPlacesAnAxis()
	{
		using var runtime = Build(Options(
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Stick.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.Y)),
			_Stick.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.Z))) with
		{
			WhilePaused =
			[
				new() { Output = _Output.BindAxis(Axis.X), Position = BlockedAxisOutput.Keep },
				new() { Output = _Output.BindAxis(Axis.Y), Position = BlockedAxisOutput.Min },
				new() { Output = _Output.BindAxis(Axis.Z), Position = BlockedAxisOutput.At(0.4) },
			],
		});
		_Stick.SetAxisValue(Axis.X, 0.8);
		_Stick.SetAxisValue(Axis.Y, 0.6);
		runtime.ProcessWithDefaultFrameTime();

		runtime.Pause();
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), 6);
		Assert.Equal(-1.0, _Output.GetAxisValue(Axis.Y), 6);
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.Z), 6);

		runtime.Resume();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.Y), 6);
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.Z), 6);
	}

	[Fact]
	public void Pause_CancelsAMacroWithoutItsReleasePart()
	{
		using var runtime = Build(Options(
			_Stick.BindButton(1).ComplexRoute(new()
			{
				OnPress = [Macros.Press(_Output.BindButton(1)), Macros.WaitFor(TimeSpan.FromSeconds(1)), Macros.Press(_Output.BindButton(2))],
				OnRelease = [Macros.Press(_Output.BindButton(3))],
			})));
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));

		runtime.Pause();
		Assert.False(_Output.GetButtonState(1));

		// Released while paused: that is no release for the macro.
		_Stick.ReleaseButton(1);
		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(5));
		runtime.Resume();
		runtime.ProcessFrame(TimeSpan.FromSeconds(2));
		Assert.False(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(2));
		Assert.False(_Output.GetButtonState(3));
	}

	[Fact]
	public void Resume_AButtonThatIsStillDown_FiresNoMacro_AndCyclesNoLayer()
	{
		var second = new Layer("second");
		using var runtime = Build(Options(
			_Stick.BindButton(1).ComplexRoute(new() { OnPress = [Macros.Press(_Output.BindButton(1))] }),
			_Stick.BindButton(2).CycleLayers(second),
			_Stick.BindButton(3).RouteTo(_Output.BindButton(3)).In(second)) with { Layers = [second] });
		runtime.ProcessWithDefaultFrameTime();
		runtime.Pause();

		// Pressed while paused.
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Stick.PressButton(3);
		runtime.Resume();
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(3));

		// The next press counts.
		_Stick.ReleaseButton(1);
		_Stick.ReleaseButton(2);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
		Assert.True(_Output.GetButtonState(3));
	}

	/// <summary>Whatever is on when the profile goes on has come on for nobody, whether a button, a hat, a zone or a state did it.</summary>
	[Fact]
	public void Resume_WhatCameOnWhilePaused_SwitchesNoToggle()
	{
		var stick = _Fakes.AddInputDevice("Hat").AddHats(1).Build();
		var inZone = _Stick.BindAxis(Axis.X).InZone(0.4, 0.6);
		IButtonSource[] toggles =
		[
			_Stick.BindButton(1).Toggled(), _Stick.BindButton(1).Toggled().Inverted(), stick.BindHat(1, HatDirection.Up).Toggled(),
			inZone.Toggled(), _Stick.BindButton(2).Inverted().Toggled(), _Stick.BindButton(1).Toggled().Inverted().Toggled(),
		];
		using var runtime = Build(Options([..toggles.Select((toggle, index) => toggle.RouteTo(_Output.BindButton(index + 1)))]));
		bool[] Shown() => [..toggles.Select((_, index) => _Output.GetButtonState(index + 1))];
		_Stick.PressButton(2);
		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessWithDefaultFrameTime();
		var before = Shown();
		Assert.Equal([false, true, false, false, false, false], before);

		runtime.Pause();
		_Stick.PressButton(1);
		_Stick.ReleaseButton(2);
		stick.SetHat(1, HatDirection.Up);
		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.Resume();
		Assert.Equal(before, Shown());
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(before, Shown());

		// The next press of each counts.
		_Stick.ReleaseButton(1);
		_Stick.PressButton(2);
		stick.SetHat(1, null);
		_Stick.SetAxisValue(Axis.X, 0.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(before, Shown());
		_Stick.PressButton(1);
		_Stick.ReleaseButton(2);
		stick.SetHat(1, HatDirection.Up);
		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal([true, false, true, true, true, false], Shown());
	}

	[Fact]
	public void Resume_AButtonThatWasLetGoWhilePaused_SwitchesItsToggleWithTheNextPress()
	{
		using var runtime = Build(Options(_Stick.BindButton(1).Toggled().RouteTo(_Output.BindButton(1))));
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));

		runtime.Pause();
		_Stick.ReleaseButton(1);
		runtime.Resume();
		Assert.True(_Output.GetButtonState(1));
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));
	}

	/// <summary>The same if the device was gone in between, or comes back only later.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Resume_AButtonThatIsHeldOnADeviceThatComesBack_SwitchesNoToggle(bool isBackBefore)
	{
		using var runtime = Build(Options(
			_Stick.BindButton(1).Toggled().RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).Inverted().Toggled().RouteTo(_Output.BindButton(2))));
		runtime.ProcessWithDefaultFrameTime();
		runtime.Pause();
		_Stick.FailWith = "gone";
		if (isBackBefore)
		{
			runtime.Resume();
			runtime.Pause();
		}

		_Stick.PressButton(1);
		_Stick.FailWith = isBackBefore ? null : "gone";
		runtime.Resume();
		runtime.ProcessWithDefaultFrameTime();
		_Stick.FailWith = null;
		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal((false, false), (_Output.GetButtonState(1), _Output.GetButtonState(2)));

		_Stick.ReleaseButton(1);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Resume_AnAxisThatCameIntoAZoneWhilePaused_TapsNothing(bool isLeaving)
	{
		using var runtime = Build(Options(_Stick.BindAxis(Axis.X).RouteWhenInRange(0.4, 0.6, _Output.BindButton(1),
			new() { Mode = AxisZoneTriggerMode.Pulse, PulseDuration = TimeSpan.FromMilliseconds(50), Inverted = isLeaving })));
		var (outside, inside) = isLeaving ? (0.5, 0.0) : (0.0, 0.5);
		_Stick.SetAxisValue(Axis.X, outside);
		runtime.ProcessWithDefaultFrameTime();
		runtime.Pause();
		_Stick.SetAxisValue(Axis.X, inside);
		runtime.Resume();
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));

		_Stick.SetAxisValue(Axis.X, outside);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.X, inside);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
	}

	[Fact]
	public void Pause_KeepsTheLayer_AndRunsNoHook_AndHoldsFollowTheButtonsOnResume()
	{
		var cycled = new Layer("cycled") { OnDeactivated = [Macros.Press(_Output.BindButton(5))] };
		var held = new Layer("held");
		using var runtime = Build(Options(
			_Stick.BindButton(1).CycleLayers(cycled),
			_Stick.BindButton(2).UseLayer(held),
			_Stick.BindButton(3).RouteTo(_Output.BindButton(1)).In(cycled),
			_Stick.BindButton(3).RouteTo(_Output.BindButton(2)).In(held)) with { Layers = [cycled, held] });
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.ReleaseButton(1);
		_Stick.PressButton(3);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));

		runtime.Pause();
		Assert.False(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(5));

		runtime.Resume();
		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(5));

		runtime.Pause();
		_Stick.PressButton(2);
		runtime.Resume();
		Assert.False(_Output.GetButtonState(1));
		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void PausedTime_DoesNotPassForAModifier()
	{
		var modifier = new CountingModifier();
		using var runtime = Build(Options( _Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), modifier: modifier)));
		runtime.ProcessWithDefaultFrameTime();
		runtime.Pause();
		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(3));
		runtime.Resume();
		Assert.Equal(TimeSpan.FromSeconds(3).Ticks, modifier.Runtime!.Skipped);
	}

	[Fact]
	public void PausedTime_DoesNotPassForAComputedAxis()
	{
		var axis = new ComputedSourceTests.ButtonAxis { Left = _Stick.BindButton(1), Right = _Stick.BindButton(2), Ramp = TimeSpan.FromSeconds(1) };
		// The second one has settings of a route, and reads the same runtime object.
		using var runtime = Build(Options(axis.RouteTo(_Output.BindAxis(Axis.X)), new ComputedAxisBinding { Source = axis, Invert = true }.RouteTo(_Output.BindAxis(Axis.Y))));
		runtime.ProcessFrame(TimeSpan.Zero);
		_Stick.PressButton(2);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(250));
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X), 6);

		runtime.Pause();
		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(3));
		runtime.Resume();
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X), 6);

		runtime.ProcessFrame(TimeSpan.FromMilliseconds(250));
		Assert.Equal((0.5, -0.5), (Math.Round(_Output.GetAxisValue(Axis.X), 6), Math.Round(_Output.GetAxisValue(Axis.Y), 6)));
	}

	/// <summary>Is pressed once another button has been held for a second.</summary>
	private sealed record HeldForASecond(IButtonSource Button) : IComputedButtonSource
	{
		public void FillDevices(ICollection<int> deviceIds) => Button.FillDevices(deviceIds);

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Runtime(context.RegisterButtonSource(Button), context.TimeSource);

		private sealed class Runtime(ButtonSourceSlot button, ITimeSource time) : IRuntimeButtonSource, ISuspendableRuntimeModifier
		{
			private long _Since = time.GetTimestamp();

			public bool IsPressed(InputFrame frame)
			{
				_Since = frame.IsButtonPressed(button) ? _Since : time.GetTimestamp();
				return time.GetTimestamp() - _Since >= time.Frequency;
			}

			public void SkipInactiveTime(long elapsedTicks) => _Since += elapsedTicks;
		}
	}

	[Fact]
	public void PausedTime_DoesNotPassForAComputedButton()
	{
		using var runtime = Build(Options(new HeldForASecond(_Stick.BindButton(1)).RouteTo(_Output.BindButton(1))));
		runtime.ProcessFrame(TimeSpan.Zero);
		_Stick.PressButton(1);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(400));

		runtime.Pause();
		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(3));
		runtime.Resume();
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(400));
		Assert.False(_Output.GetButtonState(1));

		runtime.ProcessFrame(TimeSpan.FromMilliseconds(400));
		Assert.True(_Output.GetButtonState(1));
	}

	[Fact]
	public void Run_PausesUnlessTheProgramIsInFront_AndGoesOnAtOnce()
	{
		_Fakes.HostInput.SetProcess("Game.exe", running: true, focused: true);
		using var runtime = Build(Options(_Stick.BindButton(1).RouteTo(_Output.BindButton(1))) with
		{
			PauseUnless = ProcessEvents.For("game").Focused,
			PauseDelay = TimeSpan.Zero,
		});
		_Stick.PressButton(1);
		using var stop = new CancellationTokenSource();
		var running = Task.Run(() => runtime.Run(stop.Token));
		try
		{
			_Stick.PressButton(1);
			WaitFor(() => _Output.GetButtonState(1));

			_Fakes.HostInput.SetProcess("Other.exe", running: true, focused: true);
			WaitFor(() => runtime.IsPaused && !_Output.GetButtonState(1));

			_Fakes.HostInput.SetProcess("Game.exe", running: true, focused: true);
			WaitFor(() => !runtime.IsPaused && _Output.GetButtonState(1));
		}
		finally
		{
			stop.Cancel();
			running.Wait(TimeSpan.FromSeconds(5));
		}
	}

	[Fact]
	public void Run_KeepsRunningOutOfFocus_WhereTheSystemDoesNotSayWhichWindowIsInFront()
	{
		_Fakes.HostInput.KnowsWindowInFront = false;
		_Fakes.HostInput.SetProcess("Game.exe", running: true);
		_Fakes.HostInput.SetProcess("Other.exe", running: true, focused: true);
		using var runtime = Build(Options(_Stick.BindButton(1).RouteTo(_Output.BindButton(1))) with
		{
			PauseUnless = ProcessEvents.For("game").Focused,
			PauseDelay = TimeSpan.Zero,
		});
		using var stop = new CancellationTokenSource();
		var running = Task.Run(() => runtime.Run(stop.Token));
		try
		{
			_Stick.PressButton(1);
			WaitFor(() => !runtime.IsPaused && _Output.GetButtonState(1));

			// Only a program that has ended pauses it there.
			_Fakes.HostInput.SetProcess("Game.exe", running: false);
			WaitFor(() => runtime.IsPaused && !_Output.GetButtonState(1));
		}
		finally
		{
			stop.Cancel();
			running.Wait(TimeSpan.FromSeconds(5));
		}
	}

	[Fact]
	public void Run_StartsPaused_WithASwitchThatIsOn()
	{
		using var pause = new PauseSwitch { IsOn = true };
		using var runtime = Build(Options(_Stick.BindButton(1).RouteTo(_Output.BindButton(1))) with
		{
			PauseWhen = pause,
			PauseDelay = TimeSpan.Zero,
		});
		_Stick.PressButton(1);
		using var stop = new CancellationTokenSource();
		var running = Task.Run(() => runtime.Run(stop.Token));
		try
		{
			WaitFor(() => runtime.IsPaused);
			Assert.False(_Output.GetButtonState(1));
			pause.IsOn = false;
			WaitFor(() => _Output.GetButtonState(1));
		}
		finally
		{
			stop.Cancel();
			running.Wait(TimeSpan.FromSeconds(5));
		}
	}

	[Fact]
	public void TheNextState_OfAPausedOne_StartsPaused_AndPressesNothingInBetween()
	{
		using var pause = new PauseSwitch();
		var options = Options(_Stick.BindButton(1).RouteTo(_Output.BindButton(1)), _Stick.BindButton(2).RouteToKey(NamedKey.A)) with
		{
			PauseWhen = pause,
			PauseDelay = TimeSpan.Zero,
			DeviceOwnership = DeviceOwnership.Caller,
		};
		// The runtime itself: the one for tests doesn't hand over.
		using var old = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(4));
		old.ProcessFrame();
		pause.IsOn = true;
		old.Pause();
		var changes = _Output.ButtonChanges;
		var events = _Synth.Events.Count;

		using var next = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);
		((IHandoverRuntime)next).TakeOverFrom((IHandoverRuntime)old);
		Assert.True(next.IsPaused);
		Assert.Equal(changes, _Output.ButtonChanges);
		Assert.Equal(events, _Synth.Events.Count);

		pause.IsOn = false;
		next.Resume();
		Assert.True(_Output.GetButtonState(1));
		Assert.Equal(EventKind.KeyDown, _Synth.Events[^1].Kind);
	}

	/// <summary>The setting was taken out while the profile was paused: the next one runs at once.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void TheNextState_OfAPausedOne_WithoutAPause_TakesNothingThatIsHeldForAPress(bool isOtherProcess)
	{
		using var pause = new PauseSwitch();
		var options = Options(
			_Stick.BindButton(1).Toggled().RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).ComplexRoute(new() { OnPress = [Macros.Press(_Output.BindButton(2))] }),
			_Stick.BindAxis(Axis.X).RouteWhenInRange(0.4, 0.6, _Output.BindButton(3), new() { Mode = AxisZoneTriggerMode.Pulse })) with
		{
			DeviceOwnership = DeviceOwnership.Caller,
			KeepOutputValues = true,
		};
		using var old = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options with { PauseWhen = pause, PauseDelay = TimeSpan.Zero });
		old.ProcessFrame();
		pause.IsOn = true;
		old.Pause();
		_Stick.PressButton(1);
		_Stick.SetAxisValue(Axis.X, 0.5);

		using var next = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);
		if (isOtherProcess)
		{
			((IHandoverRuntime)next).TakeOver(((IHandoverRuntime)old).CaptureHandover());
		}
		else
		{
			((IHandoverRuntime)next).TakeOverFrom((IHandoverRuntime)old);
		}

		next.ProcessFrame();
		Assert.False(next.IsPaused);
		Assert.Equal([false, false, false], Enumerable.Range(1, 3).Select(_Output.GetButtonState));
	}

	/// <summary>The same between two processes, where the next one only has what the old one wrote down.</summary>
	[Fact]
	public void TheNextProcess_OfAPausedOne_StartsPaused_AndPressesNothingInBetween()
	{
		using var pause = new PauseSwitch();
		var options = Options(_Stick.BindButton(1).RouteTo(_Output.BindButton(1)), _Stick.BindButton(2).RouteToKey(NamedKey.A)) with
		{
			PauseWhen = pause,
			PauseDelay = TimeSpan.Zero,
			DeviceOwnership = DeviceOwnership.Caller,
			KeepOutputValues = true,
		};
		using var old = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(4));
		old.ProcessFrame();
		pause.IsOn = true;
		old.Pause();
		var handover = ((IHandoverRuntime)old).CaptureHandover();
		var changes = _Output.ButtonChanges;
		var events = _Synth.Events.Count;

		Assert.True(handover.IsPaused);
		Assert.Empty(handover.HeldButtons);

		using var next = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);
		((IHandoverRuntime)next).TakeOver(handover);
		Assert.True(next.IsPaused);
		Assert.Equal(changes, _Output.ButtonChanges);
		Assert.Equal(events, _Synth.Events.Count);

		pause.IsOn = false;
		next.Resume();
		Assert.True(_Output.GetButtonState(1));
		Assert.Equal(EventKind.KeyDown, _Synth.Events[^1].Kind);
	}

	[Fact]
	public void TheNextProcess_OfAPausedOne_StaysPaused_WithItsTogglesAndMouseSticks()
	{
		using var pause = new PauseSwitch();
		var toggle = _Stick.BindButton(1).Toggled();
		var stick = Mouse.X.AsVirtualStick(100);
		HandoverNames names = new()
		{
			Toggles = ImmutableDictionary<string, ToggleState>.Empty.Add("gear", toggle),
			MouseSticks = ImmutableDictionary<string, MouseAxisBinding>.Empty.Add("aim", stick),
		};
		var options = Options(toggle.RouteTo(_Output.BindButton(1)), stick.RouteTo(_Output.BindAxis(Axis.X))) with
		{
			PauseWhen = pause,
			PauseDelay = TimeSpan.Zero,
			DeviceOwnership = DeviceOwnership.Caller,
			KeepOutputValues = true,
		};
		using var old = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);
		old.ProcessFrame();
		_Stick.PressButton(1);
		_Fakes.HostInput.Mouse.Move(40, 0);
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(4));
		old.ProcessFrame();
		_Stick.ReleaseButton(1);
		Assert.True(_Output.GetButtonState(1));
		pause.IsOn = true;
		old.Pause();
		var handover = ((IHandoverRuntime)old).CaptureHandover(names);
		var changes = _Output.ButtonChanges;

		Assert.True(handover.IsPaused);
		Assert.True(handover.Toggles["gear"]);
		Assert.Equal(0.4, handover.MouseSticks["aim"], 1e-9);

		using var next = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);
		((IHandoverRuntime)next).TakeOver(handover, names);
		Assert.True(next.IsPaused);
		Assert.Equal(changes, _Output.ButtonChanges);
		Assert.False(_Output.GetButtonState(1));

		// It goes on with what the other one had. What was pressed in between was for another program.
		pause.IsOn = false;
		_Stick.PressButton(1);
		next.Resume();
		Assert.True(_Output.GetButtonState(1));
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 1e-9);
	}

	[Fact]
	public void PauseCondition_WithoutHostInput_FailsAtBuild()
	{
		_Fakes.HostInput.Supported = false;
		Assert.Throws<NotSupportedException>(() => Build(Options() with { PauseUnless = ProcessEvents.For("game").Focused }));
	}

	private static void WaitFor(Func<bool> condition)
	{
		var until = DateTime.UtcNow.AddSeconds(10);
		while (!condition())
		{
			Assert.True(DateTime.UtcNow < until, "It didn't happen in time.");
			Thread.Sleep(5);
		}
	}

	private RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> Options(params IConfigurableRoute[] routes) => new()
	{
		Name = "test",
		ConnectedDevices = _Fakes.InputDevices,
		OutputDeviceFactory = _Fakes.OutputDeviceFactory,
		HostInput = _Fakes.HostInput,
		InputSynthesizer = _Synth,
		TimeSource = _Fakes.TimeSource,
		Routes = [..routes],
	};

	private static IFakesOutputRuntimeContext Build(RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options) =>
		FakesRuntime.Build(options);

	private sealed record CountingModifier : IAxisModifier
	{
		public Instance? Runtime { get; private set; }

		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => Runtime = new();

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public sealed class Instance : IRuntimeAxisModifier, ISuspendableRuntimeModifier
		{
			public long Skipped { get; private set; }
			public double Apply(double value, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) => value;
			public void SkipInactiveTime(long elapsedTicks) => Skipped += elapsedTicks;
		}
	}
}
