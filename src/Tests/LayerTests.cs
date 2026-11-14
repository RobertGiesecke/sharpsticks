namespace SharpSticks.Tests;

public sealed class LayerTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public LayerTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(6).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(6).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	[Fact]
	public void NamedLayer_InheritsUnmatchedRoutes_AndShadowsSameSource()
	{
		var flight = new Layer("flight");
		using var runtime = Build([flight],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(2).RouteTo(_Output.BindButton(2)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(3)).In("flight"),
			_Stick.BindButton(5).CycleLayers(flight));

		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(3));

		_Stick.PressButton(2);
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));
		Assert.True(_Output.GetButtonState(2));
		Assert.True(_Output.GetButtonState(3));
	}

	[Fact]
	public void TargetShadowing_IsOptional()
	{
		var flight = new Layer("flight") { HideSameTarget = true };
		using var runtime = Build([flight],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(2).RouteTo(_Output.BindButton(1)).In(flight),
			_Stick.BindButton(5).UseLayer(flight));
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));
		_Stick.PressButton(2);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
		_Stick.ReleaseButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
	}

	[Fact]
	public void Cycle_IsEdgeTriggered_AndHoldTemporarilyOverridesIt()
	{
		var first = new Layer("first");
		var second = new Layer("second");
		using var runtime = Build([first, second],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(first),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(3)).In(second),
			_Stick.BindButton(5).CycleLayers([first, second]),
			_Stick.BindButton(6).UseLayer(second));
		_Stick.PressButton(1);
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(2));
		Assert.True(_Output.GetButtonState(3));
		_Stick.ReleaseButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
		_Stick.ReleaseButton(5);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(3));
	}

	[Fact]
	public void MacroActions_CanActivateAndDeactivateLayer()
	{
		var mode = new Layer("mode");
		using var runtime = Build([mode],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(mode),
			new ButtonMacroRoute
			{
				Binding = _Stick.BindButton(5),
				OnPress = [Macros.ActivateLayer(mode)],
				OnRelease = [Macros.DeactivateLayer("MODE")],
			});

		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(2));

		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));
		Assert.True(_Output.GetButtonState(2));

		_Stick.ReleaseButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(2));
	}

	[Fact]
	public void MacroCycleLayers_AdvancesFromPersistentSelectionAndWraps()
	{
		var first = new Layer("first");
		var second = new Layer("second");
		using var runtime = Build([first, second],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(first),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(3)).In(second),
			new ButtonMacroRoute
			{
				Binding = _Stick.BindButton(5),
				OnPress = [Macros.CycleLayers(["FIRST", second])],
			});

		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));

		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
		_Stick.ReleaseButton(5);
		runtime.ProcessWithDefaultFrameTime();

		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(3));
		_Stick.ReleaseButton(5);
		runtime.ProcessWithDefaultFrameTime();

		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void ButtonAndMacroCycles_SharePersistentSelection()
	{
		var first = new Layer("first");
		var second = new Layer("second");
		using var runtime = Build([first, second],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(first),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(3)).In(second),
			_Stick.BindButton(5).CycleLayers([first, second]),
			new ButtonMacroRoute
			{
				Binding = _Stick.BindButton(6),
				OnPress = [Macros.ActivateLayer(second)],
			});

		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
		_Stick.ReleaseButton(5);
		runtime.ProcessWithDefaultFrameTime();

		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(3));
		_Stick.ReleaseButton(6);
		runtime.ProcessWithDefaultFrameTime();

		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void MacroLayerSelection_TemporaryHoldOverridesAndRestoresPersistentLayer()
	{
		var persistent = new Layer("persistent");
		var temporary = new Layer("temporary");
		using var runtime = Build([persistent, temporary],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(persistent),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(3)).In(temporary),
			new ButtonMacroRoute
			{
				Binding = _Stick.BindButton(5),
				OnPress = [Macros.ActivateLayer(persistent)],
			},
			_Stick.BindButton(6).UseLayer(temporary));

		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));

		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(3));
		_Stick.ReleaseButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void MixedLayerReferences_ResolveRoutesBasesCyclesAndHolds()
	{
		var parent = new Layer("parent");
		var byName = new Layer("by-name", "parent");
		var byObject = new Layer("by-object", parent);
		using var runtime = Build([parent, byName, byObject],
			_Stick.BindButton(2).RouteTo(_Output.BindButton(4)).In(parent),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In("by-name"),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(3)).In(byObject),
			_Stick.BindButton(5).CycleLayers(["by-name", byObject]),
			_Stick.BindButton(6).UseLayer("by-object"));

		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
		Assert.False(_Output.GetButtonState(3));
		Assert.True(_Output.GetButtonState(4));

		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(2));
		Assert.True(_Output.GetButtonState(3));
		Assert.True(_Output.GetButtonState(4));

		_Stick.ReleaseButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
		_Stick.ReleaseButton(5);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(3));
	}

	[Fact]
	public void LayerReferences_CompareNamesWithoutCaseSensitivity()
	{
		var parent = new Layer("parent");
		var child = new Layer("child", new Layer("PARENT"));
		var grandchild = new Layer("grandchild", "CHILD");
		using var runtime = Build([parent, child, grandchild],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(3)).In("PARENT"),
			_Stick.BindButton(2).RouteTo(_Output.BindButton(2)).In("CHILD"),
			_Stick.BindButton(3).RouteTo(_Output.BindButton(4)).In(parent),
			_Stick.BindButton(4).RouteTo(_Output.BindButton(5)).In("GRANDCHILD"),
			_Stick.BindButton(5).CycleLayers(["PARENT", "cHiLd", "GRANDCHILD"]),
			_Stick.BindButton(6).UseLayer(new Layer("CHILD")));

		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Stick.PressButton(3);
		_Stick.PressButton(4);
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));
		Assert.True(_Output.GetButtonState(3));
		Assert.False(_Output.GetButtonState(2));
		Assert.True(_Output.GetButtonState(4));
		Assert.False(_Output.GetButtonState(5));

		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(3));
		Assert.True(_Output.GetButtonState(2));
		Assert.True(_Output.GetButtonState(4));

		_Stick.ReleaseButton(6);
		_Stick.ReleaseButton(5);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
		_Stick.ReleaseButton(5);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(5));
	}

	[Fact]
	public void InvertedHold_UsesLayerUntilButtonIsPressed()
	{
		var mode = new Layer("mode");
		using var runtime = Build([mode],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(mode),
			_Stick.BindButton(6).UseLayer(mode, inverted: true));
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(2));
	}

	[Fact]
	public void SourceShadowing_CanBeDisabled()
	{
		var mode = new Layer("mode") { HideSameSource = false };
		using var runtime = Build([mode],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(mode),
			_Stick.BindButton(6).UseLayer(mode));
		_Stick.PressButton(1);
		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void LeavingLayer_CancelsHeldMacro_AndReenteringCanTriggerAgain()
	{
		var mode = new Layer("mode");
		using var runtime = Build([mode],
			new ButtonMacroRoute
			{
				Binding = _Stick.BindButton(1),
				OnPress = [Macros.Press(_Output.BindButton(3))],
			}.In(mode),
			_Stick.BindButton(6).UseLayer(mode));
		_Stick.PressButton(1);
		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(3));
		_Stick.ReleaseButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(3));
		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(3));
	}

	[Fact]
	public void AxisOverridesSameOutput_AndSleepsOverriddenModifier()
	{
		var modifier = new CountingModifier();
		var mode = new Layer("mode");
		using var runtime = Build([mode],
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)) with { Modifier = modifier },
			_Stick.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.X)).In(mode),
			_Stick.BindButton(6).UseLayer(mode));
		_Stick.SetAxisValue(Axis.X, 0.4);
		_Stick.SetAxisValue(Axis.Y, 0.8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(1, modifier.Updates);
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 5);
		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(1, modifier.Updates);
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), 5);
		_Stick.ReleaseButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(2, modifier.Updates);
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 5);
	}

	[Fact]
	public void ReactivatedModifier_ExcludesTimeWhileOverridden()
	{
		var clock = new FakeTimeSource();
		var modifier = new SuspensionModifier();
		var mode = new Layer("mode");
		using var runtime = FakesRuntime.Build(new RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>
		{
			Name = "suspension",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			TimeSource = clock,
			Layers = [mode],
			Routes =
			[
				_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)) with { Modifier = modifier },
				_Stick.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.X)).In(mode),
				_Stick.BindButton(6).UseLayer(mode),
			],
		});
		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));
		var before = modifier.ActiveTicks;
		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessFrame(TimeSpan.FromSeconds(5));
		_Stick.ReleaseButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.InRange(modifier.ActiveTicks - before, 0, TimeSpan.FromMilliseconds(10).Ticks);
	}

	[Fact]
	public void ReactivatedMouseAndScroll_ExcludeTimeWhileHidden()
	{
		var synth = new FakeInputSynthesizer();
		var mode = new Layer("mode");
		using var runtime = FakesRuntime.Build(new RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>
		{
			Name = "movement",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			InputSynthesizer = synth,
			Layers = [mode],
			Routes =
			[
				_Stick.BindAxis(Axis.X).RouteToMouse(MouseDirection.X, MouseMovement.Relative, sensitivity: 10),
				_Stick.BindAxis(Axis.X).RouteToScroll(ScrollAxis.Vertical, sensitivity: 10),
				_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)).In(mode),
				_Stick.BindButton(6).UseLayer(mode),
			],
		});
		_Stick.SetAxisValue(Axis.X, 1);
		runtime.ProcessFrame(TimeSpan.FromSeconds(1));
		runtime.ProcessFrame(TimeSpan.FromSeconds(1));
		var previousCount = synth.Events.Count;
		Assert.Equal(2, previousCount);

		_Stick.PressButton(6);
		runtime.ProcessFrame(TimeSpan.Zero);
		_Stick.ReleaseButton(6);
		runtime.ProcessFrame(TimeSpan.FromSeconds(5));
		Assert.Equal(previousCount, synth.Events.Count);

		runtime.ProcessFrame(TimeSpan.FromSeconds(1));
		var movement = synth.Events.Skip(previousCount).ToArray();
		Assert.Equal(2, movement.Length);
		Assert.Contains(movement, e => e is { Kind: FakeInputSynthesizer.EventKind.MouseMove, Dx: 10 });
		Assert.Contains(movement, e => e is { Kind: FakeInputSynthesizer.EventKind.Scroll, Dy: 10 });
	}

	[Fact]
	public void NestedLayer_KeepsInheritedRoutesActive()
	{
		var intermediate = new Layer("intermediate");
		var leaf = new Layer("leaf", intermediate);
		using var runtime = Build([intermediate, leaf],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(2).RouteTo(_Output.BindButton(2)).In(intermediate),
			_Stick.BindButton(3).RouteTo(_Output.BindButton(3)).In(leaf),
			_Stick.BindButton(5).UseLayer(leaf));
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Stick.PressButton(3);
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
		Assert.True(_Output.GetButtonState(2));
		Assert.True(_Output.GetButtonState(3));
	}

	[Fact]
	public void LayerHooks_RunForInitiallySelectedLayer_AndOnDeactivation()
	{
		var mode = new Layer("mode")
		{
			OnActivated = [Macros.Press(_Output.BindButton(4))],
			OnDeactivated = [Macros.Release(_Output.BindButton(4))],
		};
		using var runtime = Build([mode], _Stick.BindButton(6).UseLayer(mode, inverted: true));

		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(4));
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(4));

		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(4));
	}

	[Fact]
	public void LayerHooks_RunWhenCycleChangesTheSelectedLayer()
	{
		var first = new Layer("first")
		{
			OnActivated = [Macros.Press(_Output.BindButton(3))],
			OnDeactivated = [Macros.Release(_Output.BindButton(3))],
		};
		var second = new Layer("second")
		{
			OnActivated = [Macros.Press(_Output.BindButton(4))],
			OnDeactivated = [Macros.Release(_Output.BindButton(4))],
		};
		using var runtime = Build([first, second], _Stick.BindButton(5).CycleLayers([first, second]));

		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(3));
		Assert.False(_Output.GetButtonState(4));

		_Stick.ReleaseButton(5);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(3));
		Assert.True(_Output.GetButtonState(4));
	}

	[Fact]
	public void LayerHooks_KeepSharedBaseActive_AndRunInAncestryOrder()
	{
		var synth = new FakeInputSynthesizer();
		var parent = new Layer("parent")
		{
			OnActivated = [Macros.Scroll(ScrollDirection.Up)],
			OnDeactivated = [Macros.Scroll(ScrollDirection.Up)],
		};
		var first = new Layer("first", parent)
		{
			OnActivated = [Macros.Scroll(ScrollDirection.Right)],
			OnDeactivated = [Macros.Scroll(ScrollDirection.Down)],
		};
		var second = new Layer("second", parent)
		{
			OnActivated = [Macros.Scroll(ScrollDirection.Left)],
			OnDeactivated = [Macros.Scroll(ScrollDirection.Right)],
		};
		using var runtime = FakesRuntime.Build(new RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>
		{
			Name = "layer hooks",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			InputSynthesizer = synth,
			Layers = [parent, first, second],
			Routes = [_Stick.BindButton(5).UseLayer(first), _Stick.BindButton(6).UseLayer(second)],
		});

		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Collection(synth.Events,
			e => Assert.Equal(1, e.Dy),
			e => Assert.Equal(1, e.Dx));

		_Stick.ReleaseButton(5);
		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Collection(synth.Events,
			e => Assert.Equal(1, e.Dy),
			e => Assert.Equal(1, e.Dx),
			e => Assert.Equal(-1, e.Dy),
			e => Assert.Equal(-1, e.Dx));

		_Stick.ReleaseButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Collection(synth.Events,
			e => Assert.Equal(1, e.Dy),
			e => Assert.Equal(1, e.Dx),
			e => Assert.Equal(-1, e.Dy),
			e => Assert.Equal(-1, e.Dx),
			e => Assert.Equal(1, e.Dx),
			e => Assert.Equal(1, e.Dy));
	}

	[Fact]
	public void LayerHook_WaitContinuesAfterLayerIsDeactivated()
	{
		var clock = new FakeTimeSource();
		var mode = new Layer("mode")
		{
			OnActivated =
			[
				Macros.Press(_Output.BindButton(3)),
				Macros.WaitFor(TimeSpan.FromMilliseconds(20)),
				Macros.Press(_Output.BindButton(4)),
			],
			OnDeactivated = [Macros.Release(_Output.BindButton(3))],
		};
		using var runtime = FakesRuntime.Build(new RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>
		{
			Name = "timed layer hook",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			TimeSource = clock,
			Layers = [mode],
			Routes = [_Stick.BindButton(6).UseLayer(mode)],
		});

		_Stick.PressButton(6);
		runtime.ProcessFrame(TimeSpan.Zero);
		Assert.True(_Output.GetButtonState(3));

		_Stick.ReleaseButton(6);
		runtime.ProcessFrame(TimeSpan.Zero);
		Assert.True(_Output.GetButtonState(3));
		Assert.Equal(20, runtime.ComputeWaitTimeoutMs());
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(20));
		Assert.False(_Output.GetButtonState(3));
		Assert.True(_Output.GetButtonState(4));
	}

	[Fact]
	public void MacroLayerActivation_CanBeDelayed()
	{
		var clock = new FakeTimeSource();
		var mode = new Layer("mode");
		using var runtime = FakesRuntime.Build(new RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>
		{
			Name = "delayed layer activation",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			TimeSource = clock,
			Layers = [mode],
			Routes =
			[
				_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
				_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(mode),
				new ButtonMacroRoute
				{
					Binding = _Stick.BindButton(5),
					OnPress = [Macros.WaitFor(TimeSpan.FromMilliseconds(50)), Macros.ActivateLayer(mode)],
				},
			],
		});

		_Stick.PressButton(1);
		runtime.ProcessFrame(TimeSpan.Zero);
		_Stick.PressButton(5);
		runtime.ProcessFrame(TimeSpan.Zero);
		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(2));

		runtime.ProcessFrame(TimeSpan.FromMilliseconds(20));
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(20));
		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(2));

		runtime.ProcessFrame(TimeSpan.FromMilliseconds(20));
		Assert.False(_Output.GetButtonState(1));
		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void LayerActivationHook_CanSelectAnotherLayer()
	{
		var redirect = new Layer("redirect");
		var initial = new Layer("initial")
		{
			OnActivated = [Macros.ActivateLayer(redirect)],
		};
		using var runtime = Build([initial, redirect],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(initial),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(3)).In(redirect),
			new ButtonMacroRoute
			{
				Binding = _Stick.BindButton(5),
				OnPress = [Macros.ActivateLayer(initial)],
			});

		_Stick.PressButton(1);
		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));

		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(3));
	}

	[Fact]
	public void InvalidLayerReferencesAndCycles_AreRejectedAtBuild()
	{
		Assert.Throws<InvalidOperationException>(() => Build([], _Stick.BindButton(1).RouteTo(_Output.BindButton(1)).In("missing")));
		Assert.Throws<InvalidOperationException>(() => Build([], _Stick.BindButton(5).CycleLayers("missing")));
		Assert.Throws<InvalidOperationException>(() => Build([], new ButtonMacroRoute
		{
			Binding = _Stick.BindButton(5),
			OnPress = [Macros.ActivateLayer("missing")],
		}));
		Assert.Throws<InvalidOperationException>(() => Build([new Layer("a", "b"), new Layer("b", "a")],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1))));
		Assert.Throws<InvalidOperationException>(() => Build([new Layer("known"), new Layer("KNOWN")],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1))));
	}

	private IFakesOutputRuntimeContext Build(ImmutableArray<Layer> layers, params IConfigurableRoute[] routes) =>
		FakesRuntime.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			Layers = layers,
			Routes = [..routes],
		});

	private sealed class CountingModifier : IAxisModifier
	{
		public int Updates;
		public void FillDevices(ICollection<int> deviceIds) { }
		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Counter(this);

		private sealed class Counter(CountingModifier owner) : IRuntimeAxisModifier
		{
			public double Apply(double input, JoystickState?[] states, ApplyMode applyMode = ApplyMode.Update)
			{
				if (applyMode == ApplyMode.Update) owner.Updates++;
				return input;
			}
		}
	}

	private sealed class SuspensionModifier : IAxisModifier
	{
		public long ActiveTicks;
		public void FillDevices(ICollection<int> deviceIds) { }
		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Counter(this, context.TimeSource);

		private sealed class Counter(SuspensionModifier owner, ITimeSource clock) : IRuntimeAxisModifier, ISuspendableRuntimeModifier
		{
			private long _Last;
			private bool _Started;
			public double Apply(double input, JoystickState?[] states, ApplyMode applyMode = ApplyMode.Update)
			{
				if (applyMode != ApplyMode.Update) return input;
				var now = clock.GetTimestamp();
				if (_Started) owner.ActiveTicks += now - _Last;
				_Started = true;
				_Last = now;
				return input;
			}
			public void SkipInactiveTime(long elapsedTicks)
			{
				if (_Started) _Last += elapsedTicks;
			}
		}
	}
}