using SharpSticks.InputSynthesis;

namespace SharpSticks.Tests;

/// <summary>One runtime takes the place of another one on the same output devices, without the outputs letting go.</summary>
public sealed class HandoverTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private readonly FakeInputSynthesizer _Synthesizer = new();
	private readonly HeldInputSynthesizer _Held;
	private readonly List<IDisposable> _Runtimes = [];

	public HandoverTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(4).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Slider1).AddButtons(4).Build();
		_Held = new(_Synthesizer);
	}

	public void Dispose()
	{
		foreach (var runtime in _Runtimes)
		{
			runtime.Dispose();
		}

		_Fakes.Dispose();
	}

	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> Build(DeviceOwnership ownership, params IConfigurableRoute[] routes)
	{
		var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			InputSynthesizer = _Held,
			TimeSource = _Fakes.TimeSource,
			HostInput = _Fakes.HostInput,
			DeviceOwnership = ownership,
			Routes = [..routes],
		});
		_Runtimes.Add(runtime);
		return runtime;
	}

	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> Build(params IConfigurableRoute[] routes) =>
		Build(DeviceOwnership.Caller, routes);

	private void Step(IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> runtime)
	{
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(4));
		runtime.ProcessFrame();
	}

	private static void TakeOver(IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> next, IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> old) =>
		((IHandoverRuntime)next).TakeOverFrom((IHandoverRuntime)old);

	private IEnumerable<string> KeyEvents(int from = 0) => _Synthesizer.Events.Skip(from)
		.Where(static e => e.Kind is FakeInputSynthesizer.EventKind.KeyDown or FakeInputSynthesizer.EventKind.KeyUp
			or FakeInputSynthesizer.EventKind.MouseButtonDown or FakeInputSynthesizer.EventKind.MouseButtonUp)
		.Select(static e => e.Kind switch
		{
			FakeInputSynthesizer.EventKind.KeyDown => $"down {e.Key}",
			FakeInputSynthesizer.EventKind.KeyUp => $"up {e.Key}",
			FakeInputSynthesizer.EventKind.MouseButtonDown => $"down {e.MouseButton}",
			_ => $"up {e.MouseButton}",
		});

	[Fact]
	public void OutputButtons_StayDown_AndOnlyWhatTheNewOneDoesNotHoldIsReleased()
	{
		var old = Build(_Stick.BindButton(1).RouteTo(_Output.BindButton(1)), _Stick.BindButton(2).RouteTo(_Output.BindButton(2)),
			_Stick.BindButton(3).RouteTo(_Output.BindButton(3)));
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		Step(old);
		Assert.Equal(2, _Output.ButtonChanges);

		// Button 2 has no route anymore, and button 3 goes where button 1 went.
		var next = Build(_Stick.BindButton(1).RouteTo(_Output.BindButton(1)), _Stick.BindButton(3).RouteTo(_Output.BindButton(2)));
		TakeOver(next, old);

		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(2));
		// One release, and button 1 was never let go.
		Assert.Equal(3, _Output.ButtonChanges);

		_Stick.ReleaseButton(1);
		Step(next);
		Assert.False(_Output.GetButtonState(1));
	}

	[Fact]
	public void KeysAndMouseButtons_StayDown_AndOnlyWhatTheNewOneDoesNotPressIsReleased()
	{
		var old = Build(_Stick.BindButton(1).RouteToKey(NamedKey.A), _Stick.BindButton(2).RouteToKey(NamedKey.B),
			_Stick.BindButton(3).RouteTo(new MouseButtonTarget { Button = OutputMouseButton.Left }));
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Stick.PressButton(3);
		Step(old);
		Assert.Equal(["down A", "down B", "down Left"], KeyEvents());
		var before = _Synthesizer.Events.Count;

		var next = Build(_Stick.BindButton(1).RouteToKey(NamedKey.A), _Stick.BindButton(3).RouteTo(new MouseButtonTarget { Button = OutputMouseButton.Left }));
		TakeOver(next, old);

		Assert.Equal(["up B"], KeyEvents(before));
		Assert.True(_Held.IsHeld(NamedKey.A));

		_Stick.ReleaseButton(1);
		Step(next);
		Assert.Equal(["up B", "up A"], KeyEvents(before));
	}

	[Fact]
	public void AnAxisThatTheNewOneDoesNotDrive_KeepsItsValue()
	{
		var old = Build(_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)), _Stick.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.Y)));
		_Stick.SetAxisValue(Axis.X, 0.4);
		_Stick.SetAxisValue(Axis.Y, -0.6);
		Step(old);

		var next = Build(_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), scale: 0.5));
		TakeOver(next, old);

		Assert.Equal(0.2, _Output.GetAxisValue(Axis.X), 1e-9);
		Assert.Equal(-0.6, _Output.GetAxisValue(Axis.Y), 1e-9);
	}

	/// <summary>Somebody tries both choices while the lever is pulled. The other axes don't notice.</summary>
	[Fact]
	public void WhatAFineAxisDoesWithLargerValues_CanBeSwitched_WhileTheLeverIsPulled()
	{
		IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> With(FineAxisOverflow overflow) => Build(
			_Stick.BindAxis(Axis.X).RouteWithFineAxis(new()
			{
				CoarseAxis = _Output.BindAxis(Axis.X), FineAxis = _Output.BindAxis(Axis.Y), FineAxisScale = 0.1,
				SwitchAxes = [_Stick.BindAxis(Axis.Y) with { Mode = AxisMode.Unsigned }], Overflow = overflow,
			}),
			_Stick.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.Slider1)));

		(double Coarse, double Fine, double Other) Outputs() => (_Output.GetAxisValue(Axis.X), _Output.GetAxisValue(Axis.Y), _Output.GetAxisValue(Axis.Slider1));

		_Stick.SetAxisValue(Axis.X, 0.5);
		_Stick.SetAxisValue(Axis.Y, 0.9);
		var runtime = With(FineAxisOverflow.StopAtEnd);
		Step(runtime);
		Assert.Equal((0.0, 1.0, 0.9), Outputs());

		foreach (var (overflow, expected) in new[] { (FineAxisOverflow.CoarseTakesOver, (0.5, 0.0, 0.9)), (FineAxisOverflow.StopAtEnd, (0.0, 1.0, 0.9)) })
		{
			var next = With(overflow);
			TakeOver(next, runtime);
			// In its first frame already.
			Assert.Equal(expected, Outputs());
			Step(next);
			Assert.Equal(expected, Outputs());
			runtime = next;
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void AVirtualStickOfTheMouse_StaysWhereItWas(bool isRecenteredByAState)
	{
		var recenter = isRecenteredByAState ? _Stick.BindButton(4).Toggled() : null;
		var old = Build(Mouse.X.AsVirtualStick(100, recenter).RouteTo(_Output.BindAxis(Axis.X)));
		Step(old);
		_Fakes.HostInput.Mouse.Move(40, 0);
		Step(old);
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 1e-9);

		// Another route for it, and one that reads the mouse in another way.
		var next = Build(Mouse.X.AsVirtualStick(100, recenter).RouteTo(_Output.BindAxis(Axis.Y)), Mouse.X.AsVirtualStick(50, recenter).RouteTo(_Output.BindAxis(Axis.Slider1)));
		TakeOver(next, old);

		Assert.Equal(0.4, _Output.GetAxisValue(Axis.Y), 1e-9);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), 1e-9);
	}

	[Theory]
	[InlineData("zoom", "zoom", true)]
	[InlineData("zoom", "other", false)]
	[InlineData(null, null, false)]
	public void TheTrackedPositionOfAnAbsoluteFromRelativeRoute_GoesAlongByItsId(string? oldId, string? newId, bool goesAlong)
	{
		AbsoluteRelativeAxisOptions options = new()
		{
			IncreaseAxis = _Output.BindAxis(Axis.Slider1),
			DecreaseAxis = _Output.BindAxis(Axis.Slider1),
			InitialValue = 0.0,
			Minimum = 0.0,
			Maximum = 1.0,
			SourceInputMinimum = 0.0,
			SourceInputMaximum = 1.0,
		};
		var old = Build(_Stick.BindAxis(Axis.X).RouteAbsoluteRelative(options with { Id = oldId }));
		_Stick.SetAxisValue(Axis.X, 0.8);
		for (var frame = 0; frame < 5000; frame++)
		{
			Step(old);
		}

		// The position is where the stick asks for it, so nothing is sent anymore.
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), 1e-6);

		var next = Build(_Stick.BindAxis(Axis.X).RouteAbsoluteRelative(options with { Id = newId }));
		TakeOver(next, old);
		Step(next);
		Step(next);

		// One that starts over thinks that the game is at the initial value, and pushes all the way again.
		Assert.Equal(goesAlong, Math.Abs(_Output.GetAxisValue(Axis.Slider1)) < 1e-6);
	}

	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> BuildLayered(params IConfigurableRoute[] routes) => BuildLayered(null, routes);

	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> BuildLayered(PauseSwitch? pause, IConfigurableRoute[] routes)
	{
		var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			InputSynthesizer = _Held,
			TimeSource = _Fakes.TimeSource,
			HostInput = _Fakes.HostInput,
			DeviceOwnership = DeviceOwnership.Caller,
			KeepOutputValues = true,
			PauseWhen = pause,
			Layers = [new("one"), new("inner", "one")],
			Routes = [..routes, _Stick.BindButton(4).CycleLayers("inner")],
		});
		_Runtimes.Add(runtime);
		return runtime;
	}

	/// <summary>Between two processes there is no other runtime to ask, only what it wrote down.</summary>
	[Fact]
	public void TakeOver_FromAnotherProcess_GoesOnInItsLayer_AndReleasesOnlyWhatIsNotHeldAnymore()
	{
		IConfigurableRoute[] routes =
		[
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)), _Stick.BindButton(2).RouteTo(_Output.BindButton(2)),
			_Stick.BindButton(3).RouteTo(_Output.BindButton(3)), _Stick.BindButton(1).RouteToKey(NamedKey.A),
		];
		var old = BuildLayered(routes);
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Stick.PressButton(3);
		_Stick.PressButton(4);
		Step(old);

		var handover = ((IHandoverRuntime)old).CaptureHandover();
		((IHandoverRuntime)old).ReleaseOutputs();

		Assert.Equal(["main", "one", "inner"], handover.Layers);
		Assert.Equal([1, 2, 3], handover.HeldButtons.Select(static held => held.Button).Order());
		// Keys are released, not handed over. The buttons of the device stay as they are.
		Assert.False(_Held.IsHeld(NamedKey.A));
		Assert.True(_Output.GetButtonState(2));

		// The other process opens the device as it is. Button 2 was let go in the meantime, and button 3 has no route there.
		_Output.Reclaim();
		_Stick.ReleaseButton(2);
		var changes = _Output.ButtonChanges;
		var next = BuildLayered(routes[0], routes[1], routes[3]);
		((IHandoverRuntime)next).TakeOver(handover);

		Assert.Equal((true, false, false), (_Output.GetButtonState(1), _Output.GetButtonState(2), _Output.GetButtonState(3)));
		Assert.Equal(changes + 2, _Output.ButtonChanges);
		Assert.True(_Held.IsHeld(NamedKey.A));
		// The button that chose the layer is still down, which is no second press.
		Step(next);
		Assert.Equal(["main", "one", "inner"], ((IHandoverRuntime)next).CaptureHandover().Layers);
	}

	/// <summary>The other one ran until the end, and this one is to be paused by now. Not a single frame presses anything.</summary>
	[Fact]
	public void TakeOver_OfARunningOne_WhilePaused_LetsEverythingGo_AndPressesNothing()
	{
		IConfigurableRoute[] routes = [_Stick.BindButton(1).RouteTo(_Output.BindButton(1)), _Stick.BindButton(1).RouteToKey(NamedKey.A)];
		var old = BuildLayered(routes);
		_Stick.PressButton(1);
		Step(old);
		var handover = ((IHandoverRuntime)old).CaptureHandover();
		((IHandoverRuntime)old).ReleaseOutputs();
		_Output.Reclaim();
		var events = _Synthesizer.Events.Count;
		Assert.False(handover.IsPaused);

		using var pause = new PauseSwitch { IsOn = true };
		var next = BuildLayered(pause, routes);
		((IHandoverRuntime)next).TakeOver(handover);

		Assert.True(next.IsPaused);
		Assert.False(_Output.GetButtonState(1));
		Assert.Equal(events, _Synthesizer.Events.Count);
	}

	/// <summary>For whoever watches a paused profile: everything works, and no button, hold or macro leaves the layer.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ARuntimeThatKeepsItsLayer_StaysThere_WhateverIsPressed(bool isNextState)
	{
		IConfigurableRoute[] routes =
		[
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)), _Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In("inner"),
			_Stick.BindButton(2).UseLayer("one"),
			new ButtonMacroRoute
			{
				Binding = _Stick.BindButton(3),
				OnPress = [Macros.ActivateLayer("one"), Macros.CycleLayers(["one", "inner"]), Macros.DeactivateLayer("inner")],
			},
		];
		var runtime = BuildLayered(routes);
		((IHandoverRuntime)runtime).KeepLayer();
		((IHandoverRuntime)runtime).TakeOver(new() { Layers = ["main", "one", "inner"] });
		if (isNextState)
		{
			var next = BuildLayered(routes);
			((ITraceableRuntime)next).ContinueFrom((ITraceableRuntime)runtime);
			runtime = next;
		}

		foreach (var button in (int[])[1, 2, 3, 4])
		{
			_Stick.PressButton(button);
			Step(runtime);
			Assert.Equal((false, true), (_Output.GetButtonState(1), _Output.GetButtonState(2)));
			Assert.Equal(["main", "one", "inner"], ((IHandoverRuntime)runtime).CaptureHandover().Layers);
		}

		_Stick.ReleaseButton(1);
		Step(runtime);
		Assert.False(_Output.GetButtonState(2));
	}

	/// <summary>What is held or within a zone has done its part in the one before.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void WhatIsHeld_RunsNoMacroAgain_AndTapsNothingAgain(bool isOtherProcess)
	{
		IConfigurableRoute[] routes =
		[
			_Stick.BindButton(1).ComplexRoute(new() { OnPress = [Macros.PressKey(NamedKey.A), Macros.ReleaseKey(NamedKey.A)], OnRelease = [Macros.PressKey(NamedKey.B), Macros.ReleaseKey(NamedKey.B)] }),
			_Stick.BindAxis(Axis.X).RouteWhenInRange(0.4, 0.6, _Output.BindButton(2), new() { Mode = AxisZoneTriggerMode.Pulse, PulseDuration = TimeSpan.FromMilliseconds(4) }),
		];
		var old = Build(routes);
		Step(old);
		_Stick.PressButton(1);
		_Stick.SetAxisValue(Axis.X, 0.5);
		for (var frame = 0; frame < 100; frame++)
		{
			Step(old);
		}

		Assert.Equal(["down A", "up A"], KeyEvents());
		Assert.False(_Output.GetButtonState(2));
		var changes = _Output.ButtonChanges;

		var next = Build(routes);
		if (isOtherProcess)
		{
			var handover = ((IHandoverRuntime)old).CaptureHandover();
			((IHandoverRuntime)old).ReleaseOutputs();
			_Output.Reclaim();
			((IHandoverRuntime)next).TakeOver(handover);
		}
		else
		{
			TakeOver(next, old);
		}

		Step(next);
		Assert.Equal(["down A", "up A"], KeyEvents());
		Assert.Equal(changes, _Output.ButtonChanges);

		// Letting go is seen by the new one, and so is the next time.
		_Stick.ReleaseButton(1);
		_Stick.SetAxisValue(Axis.X, 0.0);
		for (var frame = 0; frame < 100; frame++)
		{
			Step(next);
		}

		Assert.Equal(["down A", "up A", "down B", "up B"], KeyEvents());
		_Stick.SetAxisValue(Axis.X, 0.5);
		Step(next);
		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void TakeOver_FromAnotherProcess_WithALayerThatIsGone_GoesOnBelowIt()
	{
		var handover = new RuntimeHandover { Layers = ["main", "one", "gone"] };
		var next = BuildLayered();

		((IHandoverRuntime)next).TakeOver(handover);

		Assert.Equal(["main", "one"], ((IHandoverRuntime)next).CaptureHandover().Layers);
	}

	[Fact]
	public void TheTrackedPosition_GoesToAnotherProcessByItsId()
	{
		AbsoluteRelativeAxisOptions options = new()
		{
			Id = "zoom",
			IncreaseAxis = _Output.BindAxis(Axis.Slider1),
			DecreaseAxis = _Output.BindAxis(Axis.Slider1),
			InitialValue = 0.0,
			Minimum = 0.0,
			Maximum = 1.0,
			SourceInputMinimum = 0.0,
			SourceInputMaximum = 1.0,
		};
		var old = Build(_Stick.BindAxis(Axis.X).RouteAbsoluteRelative(options));
		_Stick.SetAxisValue(Axis.X, 0.8);
		for (var frame = 0; frame < 5000; frame++)
		{
			Step(old);
		}

		var handover = ((IHandoverRuntime)old).CaptureHandover();
		Assert.Equal(0.8, handover.Positions["zoom"], 1e-3);

		var next = Build(_Stick.BindAxis(Axis.X).RouteAbsoluteRelative(options));
		((IHandoverRuntime)next).TakeOver(handover);
		Step(next);
		Step(next);

		// One that starts over thinks that the game is at the initial value, and pushes all the way again.
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), 1e-6);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void AToggleThatIsOn_GoesToAnotherProcessByItsName_AndPressesNothing(bool hasName)
	{
		var toggle = _Stick.BindButton(1).Toggled();
		HandoverNames? names = hasName ? new() { Toggles = ImmutableDictionary<string, ToggleState>.Empty.Add("gear", toggle) } : null;
		var old = Build(toggle.RouteTo(_Output.BindButton(1)));
		Step(old);
		_Stick.PressButton(1);
		Step(old);
		Assert.True(_Output.GetButtonState(1));

		// The button is still held while the processes change.
		var handover = ((IHandoverRuntime)old).CaptureHandover(names);
		((IHandoverRuntime)old).ReleaseOutputs();
		Assert.Equal(hasName, handover.Toggles.GetValueOrDefault("gear"));
		_Output.Reclaim();
		var changes = _Output.ButtonChanges;

		// Inverting it is no other toggle.
		var next = Build(toggle.Inverted().RouteTo(_Output.BindButton(2)), toggle.RouteTo(_Output.BindButton(1)));
		((IHandoverRuntime)next).TakeOver(handover, hasName ? names! with { Toggles = names.Toggles.SetItem("gear", (ToggleState)toggle.Inverted()) } : null);

		// Without a name it starts off, as it always has: the output is let go, and the inverted one comes on.
		Assert.Equal((hasName, !hasName), (_Output.GetButtonState(1), _Output.GetButtonState(2)));
		Assert.Equal(hasName ? changes : changes + 2, _Output.ButtonChanges);

		// The held button was no press. The next one is.
		Step(next);
		Assert.Equal(hasName, _Output.GetButtonState(1));
		_Stick.ReleaseButton(1);
		Step(next);
		_Stick.PressButton(1);
		Step(next);
		Assert.Equal(!hasName, _Output.GetButtonState(1));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void AVirtualStickOfTheMouse_GoesToAnotherProcessByItsName(bool isRecenteredByAState)
	{
		var recenter = isRecenteredByAState ? _Stick.BindButton(4).Toggled() : null;
		var stick = Mouse.X.AsVirtualStick(100, recenter);
		var old = Build(stick.RouteTo(_Output.BindAxis(Axis.X)), Mouse.Y.AsVirtualStick(100).RouteTo(_Output.BindAxis(Axis.Y)));
		Step(old);
		_Fakes.HostInput.Mouse.Move(40, 30);
		Step(old);
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 1e-9);

		var handover = ((IHandoverRuntime)old).CaptureHandover(new() { MouseSticks = ImmutableDictionary<string, MouseAxisBinding>.Empty.Add("aim", stick) });
		((IHandoverRuntime)old).ReleaseOutputs();
		Assert.Equal(0.4, Assert.Single(handover.MouseSticks).Value, 1e-9);
		_Output.Reclaim();

		// The route of that name reads the mouse in another way now. The other stick has no name, and starts in the middle.
		var finer = Mouse.X.AsVirtualStick(200, recenter);
		var next = Build(finer.RouteTo(_Output.BindAxis(Axis.X)), Mouse.Y.AsVirtualStick(100).RouteTo(_Output.BindAxis(Axis.Y)));
		((IHandoverRuntime)next).TakeOver(handover, new()
		{
			MouseSticks = ImmutableDictionary<string, MouseAxisBinding>.Empty.Add("aim", finer).Add("gone", Mouse.Wheel.AsVirtualStick(10)),
		});

		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 1e-9);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Y), 1e-9);
		_Fakes.HostInput.Mouse.Move(20, 0);
		Step(next);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X), 1e-9);
	}

	[Fact]
	public void AProfile_NamesItsToggles_AndTheMouseSticksOfItsRoutes()
	{
		var json = ProfileTestData.Json(
			"""
			{ "kind": "axis", "id": "aim", "layer": "main", "source": { "kind": "mouseAxis", "axis": "x" }, "target": { "output": "vjoy", "axis": "x" } },
			{ "kind": "axis", "id": "scroll", "layer": "main", "source": { "kind": "mouseAxis", "axis": "y", "mode": "delta" }, "target": { "output": "vjoy", "axis": "y" } },
			{ "kind": "button", "id": "gearOut", "layer": "main", "source": { "kind": "computed", "source": "gear" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 5 } },
			{ "kind": "button", "id": "heldOut", "layer": "main", "source": { "kind": "computed", "source": "held" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 6 } }
			""").Replace("\"curves\": {",
			"""
			"computed": {
			  "gear": { "type": "buttonState", "inverted": true, "settings": { "button": { "kind": "button", "device": "stick", "button": 2 }, "how": "toggle" } },
			  "held": { "type": "buttonState", "inverted": true, "settings": { "button": { "kind": "button", "device": "stick", "button": 3 }, "how": "held" } } },
			"curves": {
			""");
		var profile = ProfileTestData.Load(json);

		var names = ProfileCompiler.Compile(profile, DeviceMatching.AssignIds(profile.Devices, DeviceMatching.Windows)).HandoverNames;

		Assert.Equal(new ButtonBinding(0, 2), Assert.Single(names.Toggles, static toggle => toggle.Key == "gear").Value.Button);
		Assert.Single(names.Toggles);
		var stick = Assert.Single(names.MouseSticks);
		Assert.Equal(("route:aim/X", MouseAxis.X), (stick.Key, stick.Value.Axis));
	}

	[Fact]
	public void WithCallerOwnership_NothingIsClosedOrReleased()
	{
		var runtime = Build(_Stick.BindButton(1).RouteToKey(NamedKey.A), _Stick.BindButton(1).RouteTo(_Output.BindButton(1)));
		_Stick.PressButton(1);
		using (var stop = new CancellationTokenSource())
		{
			stop.Cancel();
			Step(runtime);
			runtime.Run(stop.Token);
		}

		Assert.True(_Held.IsHeld(NamedKey.A));
		_Runtimes.Remove(runtime);
		runtime.Dispose();

		Assert.True(_Output.GetButtonState(1));
		_Output.SetButtonState(1, false);
		_Stick.SetAxisValue(Axis.X, 0.1);
		Assert.True(_Held.IsHeld(NamedKey.A));
	}

	[Fact]
	public void WhenRunEnds_HeldKeysAreReleased()
	{
		var runtime = Build(DeviceOwnership.Runtime, _Stick.BindButton(1).RouteToKey(NamedKey.A),
			_Stick.BindButton(2).RouteTo(new MouseButtonTarget { Button = OutputMouseButton.Right }));
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		Step(runtime);
		var before = _Synthesizer.Events.Count;

		using var stop = new CancellationTokenSource();
		stop.Cancel();
		runtime.Run(stop.Token);

		Assert.Equal(["up A", "up Right"], KeyEvents(before).Order());
		Assert.False(_Held.HoldsAnything);
	}

	[Fact]
	public void ASynthesizerOfItsOwn_IsWrappedAndReleasedToo()
	{
		var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			InputSynthesizer = _Synthesizer,
			TimeSource = _Fakes.TimeSource,
			Routes = [_Stick.BindButton(1).RouteToKey(NamedKey.A)],
		});
		_Runtimes.Add(runtime);
		_Stick.PressButton(1);
		Step(runtime);

		using var stop = new CancellationTokenSource();
		stop.Cancel();
		runtime.Run(stop.Token);

		Assert.Equal(["down A", "up A"], KeyEvents());
	}

	[Fact]
	public void ReleaseOutputs_GivesTheDevicesUp_AndReclaimWritesEverythingAgain()
	{
		var runtime = Build(_Stick.BindButton(1).RouteTo(_Output.BindButton(1)), _Stick.BindButton(2).RouteToKey(NamedKey.A),
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)));
		var handover = (IHandoverRuntime)runtime;
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Stick.SetAxisValue(Axis.X, 0.3);
		Step(runtime);
		var before = _Synthesizer.Events.Count;

		handover.ReleaseOutputs();

		Assert.True(_Output.IsReleased);
		Assert.Equal(["up A"], KeyEvents(before));
		// The device itself is left as it is: whoever takes it finds the button down.
		Assert.True(_Output.GetButtonState(1));

		handover.ReclaimOutputs();
		Assert.False(_Output.IsReleased);
		var changes = _Output.ButtonWrites;
		Step(runtime);

		Assert.Equal(changes + 1, _Output.ButtonWrites);
		Assert.True(_Output.GetButtonState(1));
		Assert.Equal(["up A", "down A"], KeyEvents(before));
	}

	[Fact]
	public void ReclaimOutputs_TakesAllOrNone()
	{
		var second = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(1).Build();
		var runtime = Build(_Stick.BindButton(1).RouteTo(_Output.BindButton(1)), _Stick.BindButton(1).RouteTo(second.BindButton(1)));
		var handover = (IHandoverRuntime)runtime;
		handover.ReleaseOutputs();
		second.FailReclaimWith = "taken";

		Assert.Equal("taken", Assert.Throws<InvalidOperationException>(handover.ReclaimOutputs).Message);
		Assert.True(_Output.IsReleased);
		Assert.True(second.IsReleased);

		second.FailReclaimWith = null;
		handover.ReclaimOutputs();
		Assert.False(_Output.IsReleased || second.IsReleased);
	}

	private (FakeOutputDevice Second, PauseSwitch Pause, RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> Options) TwoOutputs(double whilePaused = -1)
	{
		var second = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(2).Build();
		var pause = new PauseSwitch();
		_Runtimes.Add(pause);
		return (second, pause, new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			InputSynthesizer = _Held,
			TimeSource = _Fakes.TimeSource,
			HostInput = _Fakes.HostInput,
			DeviceOwnership = DeviceOwnership.Caller,
			PauseWhen = pause,
			PauseDelay = TimeSpan.Zero,
			WhilePaused = [new() { Output = _Output.BindAxis(Axis.X), Position = BlockedAxisOutput.At(whilePaused) }, new() { Output = second.BindAxis(Axis.X), Position = BlockedAxisOutput.At(whilePaused) }],
			Routes =
			[
				_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)), _Stick.BindAxis(Axis.X).RouteTo(second.BindAxis(Axis.X)),
				_Stick.BindAxis(Axis.Y).RouteTo(second.BindAxis(Axis.Y)),
				_Stick.BindButton(1).RouteTo(_Output.BindButton(1)), _Stick.BindButton(1).RouteTo(second.BindButton(1)),
				_Stick.BindButton(2).RouteToKey(NamedKey.A),
			],
		});
	}

	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> BuildItself(RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options)
	{
		var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);
		_Runtimes.Add(runtime);
		return runtime;
	}

	/// <summary>Another profile needs one of the two outputs of a paused one.</summary>
	[Fact]
	public void APausedRuntime_GivesOneOutputUp_AndHasItAgainAsItWas()
	{
		var (second, _, options) = TwoOutputs();
		var runtime = BuildItself(options);
		var handover = (IHandoverRuntime)runtime;
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Stick.SetAxisValue(Axis.X, 0.4);
		_Stick.SetAxisValue(Axis.Y, 0.6);
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(4));
		runtime.ProcessFrame();
		HashSet<uint> ids = [second.DeviceId, 77];
		Assert.Throws<InvalidOperationException>(() => handover.ReleaseOutputs(ids));
		Assert.False(second.IsReleased);

		runtime.Pause();
		handover.ReleaseOutputs(ids);
		Assert.Equal((false, true), (_Output.IsReleased, second.IsReleased));
		Assert.Equal(["down A", "up A"], KeyEvents());
		Assert.Equal((-1, false, false), (_Output.GetAxisValue(Axis.X), _Output.GetButtonState(1), second.GetButtonState(1)));

		// The other profile has it now, and leaves its own values there.
		second.WriteAsAnother(Axis.X, 0.9);
		second.WriteAsAnother(Axis.Y, 0.9);
		handover.ReclaimOutputs(ids);
		Assert.False(second.IsReleased);
		Assert.Equal((-1, 0), (second.GetAxisValue(Axis.X), second.GetAxisValue(Axis.Y)));
		Assert.True(runtime.IsPaused);

		runtime.Resume();
		Assert.Equal((0.4, 0.6, true), (second.GetAxisValue(Axis.X), second.GetAxisValue(Axis.Y), second.GetButtonState(1)));
		Assert.Equal((0.4, true), (_Output.GetAxisValue(Axis.X), _Output.GetButtonState(1)));
	}

	/// <summary>What it kept stays its own, and it can try again.</summary>
	[Fact]
	public void APausedRuntime_ThatCantHaveAnOutputBack_StaysPaused_WithWhatItKept()
	{
		var (second, _, options) = TwoOutputs();
		var third = _Fakes.AddOutputDevice().AddButtons(1).Build();
		var runtime = BuildItself(options with { Routes = [..options.Routes, _Stick.BindButton(1).RouteTo(third.BindButton(1))] });
		var handover = (IHandoverRuntime)runtime;
		runtime.ProcessFrame();
		runtime.Pause();
		HashSet<uint> ids = [second.DeviceId, third.DeviceId];
		handover.ReleaseOutputs(ids);
		third.FailReclaimWith = "taken";

		Assert.Equal("taken", Assert.Throws<InvalidOperationException>(() => handover.ReclaimOutputs(ids)).Message);
		Assert.Equal((false, true, true, true), (_Output.IsReleased, second.IsReleased, third.IsReleased, runtime.IsPaused));

		third.FailReclaimWith = null;
		handover.ReclaimOutputs(ids);
		runtime.Resume();
		Assert.False(second.IsReleased || third.IsReleased);
	}

	/// <summary>An Apply while another profile has an output: the next state writes nothing there, and its own values count once the output is back.</summary>
	[Fact]
	public void TheNextState_OfOneThatGaveAnOutputUp_WritesNothingThere()
	{
		var (second, pause, options) = TwoOutputs();
		var old = BuildItself(options);
		old.ProcessFrame();
		pause.IsOn = true;
		old.Pause();
		HashSet<uint> ids = [second.DeviceId];
		((IHandoverRuntime)old).ReleaseOutputs(ids);
		second.WriteAsAnother(Axis.X, 0.9);

		var next = BuildItself(options with
		{
			WhilePaused = [new() { Output = _Output.BindAxis(Axis.X), Position = BlockedAxisOutput.At(0.25) }, new() { Output = second.BindAxis(Axis.X), Position = BlockedAxisOutput.At(0.25) }],
		});
		TakeOver(next, old);
		Assert.True(next.IsPaused);
		Assert.Equal((0.25, 0.9), (_Output.GetAxisValue(Axis.X), second.GetAxisValue(Axis.X)));

		((IHandoverRuntime)next).ReclaimOutputs(ids);
		Assert.Equal(0.25, second.GetAxisValue(Axis.X));
	}

	/// <summary>A layer that keeps an axis where it was has no other place to get that value from.</summary>
	[Theory]
	[InlineData(true, 0.7)]
	[InlineData(false, 0.3)]
	public void AnAxisThatNoRouteDrives_IsBackWhereItsLayerWantsIt(bool isKept, double expected)
	{
		var pause = new PauseSwitch();
		_Runtimes.Add(pause);
		var roll = _Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X));
		var layer = new Layer("hold") { Blocks = [LayerBlock.Of(roll, isKept ? BlockedAxisOutput.Keep : BlockedAxisOutput.At(0.3))] };
		var runtime = BuildItself(TwoOutputs().Options with
		{
			PauseWhen = pause,
			WhilePaused = [],
			Layers = [layer],
			Routes = [roll, _Stick.BindButton(1).UseLayer(layer)],
		});
		_Stick.SetAxisValue(Axis.X, 0.7);
		runtime.ProcessFrame();
		_Stick.PressButton(1);
		runtime.ProcessFrame();
		Assert.Equal(expected, _Output.GetAxisValue(Axis.X), 6);
		runtime.Pause();
		HashSet<uint> ids = [_Output.DeviceId];
		((IHandoverRuntime)runtime).ReleaseOutputs(ids);
		_Output.WriteAsAnother(Axis.X, -0.9);

		((IHandoverRuntime)runtime).ReclaimOutputs(ids);
		runtime.Resume();
		Assert.Equal(expected, _Output.GetAxisValue(Axis.X), 6);
	}

	[Fact]
	public void KeptOutputDevices_HandsTheSameDeviceOutAgain_AndClosesItAtTheEnd()
	{
		using var kept = new KeptOutputDevices<FakeOutputDevice>(_Fakes.OutputDeviceFactory);
		OutputDeviceRequest[] requests = [new(_Output.DeviceId, [], [], [])];

		using var first = kept.EnumerateConnectedOutputDevices(requests, []);
		using var again = kept.EnumerateConnectedOutputDevices(requests, []);

		Assert.Same(first[0], again[0]);
		Assert.Same(_Output, Assert.Single(kept.Devices));
	}

	[Fact]
	public void HeldInputSynthesizer_Handover()
	{
		_Held.KeyDown(NamedKey.A);
		_Held.KeyDown(NamedKey.B);
		_Held.MouseButtonDown(OutputMouseButton.Left);
		var before = _Synthesizer.Events.Count;

		_Held.BeginHandover();
		_Held.KeyDown(NamedKey.A);
		_Held.KeyDown(NamedKey.C);
		_Held.EndHandover();

		Assert.Equal(["down C", "up B", "up Left"], KeyEvents(before));
		Assert.True(_Held.IsHeld(NamedKey.A) && _Held.IsHeld(NamedKey.C));
		Assert.False(_Held.IsHeld(NamedKey.B) || _Held.IsHeld(OutputMouseButton.Left));

		// Outside of a handover, a second press goes through as before.
		_Held.KeyDown(NamedKey.A);
		Assert.Equal("down A", KeyEvents(before).Last());
	}
}
