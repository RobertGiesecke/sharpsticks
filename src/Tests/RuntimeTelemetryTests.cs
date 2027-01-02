namespace SharpSticks.Tests;

/// <summary>What a watched runtime records has to be what it did, and watching must not change what it does.</summary>
public sealed class RuntimeTelemetryTests
{
	private sealed class Rig : IDisposable
	{
		private readonly FakeDeviceManager _Fakes = new();
		private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>? _Runtime;
		private RuntimeTraceFrame? _Frame;

		public Rig()
		{
			Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
			Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddAxis(Axis.Rx).AddAxis(Axis.Ry).AddAxis(Axis.Rz)
				.AddAxis(Axis.Slider1).AddButtons(8).Build();
		}

		public FakeJoystickDevice Stick { get; }
		public FakeOutputDevice Output { get; }
		public FakeInputSynthesizer Synthesizer { get; } = new();

		/// <summary>Without the list of what was pressed, which grows.</summary>
		public bool IsSilent { get; init; }
		public FakeMouse Mouse => _Fakes.HostInput.Mouse;
		public FakeTimeSource Time => _Fakes.TimeSource;
		public RuntimeTrace? Trace { get; private set; }
		public ITraceableRuntime Runtime => (ITraceableRuntime)_Runtime!;

		public Rig Build(ImmutableArray<Layer> layers, params IConfigurableRoute[] routes)
		{
			_Runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
			{
				Name = "test",
				ConnectedDevices = _Fakes.InputDevices,
				OutputDeviceFactory = _Fakes.OutputDeviceFactory,
				TimeSource = _Fakes.TimeSource,
				HostInput = _Fakes.HostInput,
				InputSynthesizer = IsSilent ? new NoKeys() : Synthesizer,
				Layers = layers,
				Routes = [..routes],
			});
			return this;
		}

		public Rig WatchAll()
		{
			Trace = Runtime.EnableTrace();
			_Frame = Trace.CreateFrame();
			Trace.Watch([..Enumerable.Range(0, Runtime.Routes.Length)]);
			return this;
		}

		public void Step()
		{
			Time.Advance(DefaultFrameTime);
			_Runtime!.ProcessFrame();
		}

		public RuntimeTraceFrame StepAndRead()
		{
			Step();
			Assert.True(Trace!.TryRead(_Frame!));
			return _Frame!;
		}

		/// <summary>The sample of the only route of a kind in a layer.</summary>
		public RouteSample Sample(RuntimeRouteKind kind, string layer = "main") =>
			_Frame!.Samples[Runtime.Routes.Index().Single(route => route.Item.Kind == kind && route.Item.Layer == layer).Index];

		public void Dispose()
		{
			_Runtime?.Dispose();
			_Fakes.Dispose();
		}
	}

	private sealed class NoKeys : IInputSynthesizer
	{
		public void KeyDown(Key key) { }
		public void KeyUp(Key key) { }
		public void MouseButtonDown(OutputMouseButton button) { }
		public void MouseButtonUp(OutputMouseButton button) { }
		public void MoveMouseRelative(int dx, int dy) { }
		public void MoveMouseAbsolute(double x, double y) { }
		public void Scroll(int vertical, int horizontal, MouseScrollUnit unit = MouseScrollUnit.Notch) { }
		public void Flush() { }
	}

	/// <summary>Z is the lever. At rest it still asks for a fifth of the precision curve.</summary>
	private static BlendedAxisCurve Blend(Rig rig, bool isStateful) => new()
	{
		NormalCurve = new AxisCurve(),
		PrecisionCurve = new AxisCurve { Max = 0.25 },
		ModifierAxes = [rig.Stick.BindAxis(Axis.Z)],
		FactorLow = 0.2,
		FactorHigh = 0.9,
		Stateful = isStateful,
	};

	private static IConfigurableRoute[] AllKinds(Rig rig) =>
	[
		new AxisRoute
		{
			Source = rig.Stick.BindAxis(Axis.X),
			OutputBinding = rig.Output.BindAxis(Axis.X),
			Scale = 1.5,
			Offset = 0.1,
			Modifier = new AxisCurve { Exponent = 2 },
		},
		// Remembers its last frames, so evaluating it twice would show.
		new AxisRoute
		{
			Source = rig.Stick.BindAxis(Axis.Y),
			OutputBinding = rig.Output.BindAxis(Axis.Y),
			Modifier = new BlendedAxisCurve
			{
				NormalCurve = new AxisCurve(),
				PrecisionCurve = new AxisCurve { Max = 0.3 },
				ModifierAxes = [rig.Stick.BindAxis(Axis.Z) with { Mode = AxisMode.Unsigned }],
				Stateful = true,
			},
		},
		rig.Stick.BindAxis(Axis.X).RouteTo(rig.Output.BindAxis(Axis.Y)).In("mode"),
		rig.Stick.BindAxis(Axis.Y).MergeWith(rig.Stick.BindAxis(Axis.Z), new()
		{
			OutputBinding = rig.Output.BindAxis(Axis.Z),
			First = new() { Modifier = Blend(rig, isStateful: false) },
			Second = new() { Scale = 0.5 },
			Mode = MergeMode.Average,
		}),
		// Both outputs share one evaluation of the curve.
		rig.Stick.BindAxis(Axis.Y).RouteWithFineAxis(new()
		{
			CoarseAxis = rig.Output.BindAxis(Axis.Rx),
			FineAxis = rig.Output.BindAxis(Axis.Ry),
			FineAxisScale = 0.4,
			Modifier = Blend(rig, isStateful: true),
		}),
		rig.Stick.BindAxis(Axis.Z).RouteAbsoluteRelative(new()
		{
			IncreaseAxis = rig.Output.BindAxis(Axis.Rz),
			DecreaseAxis = rig.Output.BindAxis(Axis.Slider1),
		}),
		rig.Stick.BindAxis(Axis.Z).RouteToMouse(MouseDirection.X, MouseMovement.Relative, sensitivity: 800),
		rig.Stick.BindAxis(Axis.Z).RouteToMouse(MouseDirection.Y, MouseMovement.Relative, sensitivity: -300),
		rig.Stick.BindAxis(Axis.Y).RouteToScroll(ScrollAxis.Vertical, sensitivity: 100),
		rig.Stick.BindAxis(Axis.X).RouteToScroll(ScrollAxis.Horizontal, sensitivity: 40) with { Unit = MouseScrollUnit.HighResolution },
		rig.Stick.BindAxis(Axis.X).RouteWhenInRange(0.2, 0.8, rig.Output.BindButton(1)),
		rig.Stick.BindButton(1).RouteTo(rig.Output.BindButton(2)),
		new ButtonMacroRoute { Binding = rig.Stick.BindButton(2), OnPress = [rig.Output.BindButton(3).Press()], OnRelease = [rig.Output.BindButton(3).Release()] },
		rig.Stick.BindButton(3).UseLayer("mode"),
	];

	[Fact]
	public void Watching_ChangesNothing_AndRecordsWhatTheOutputsGot()
	{
		using var plain = new Rig();
		using var watched = new Rig();
		plain.Build([new Layer("mode")], AllKinds(plain));
		watched.Build([new Layer("mode")], AllKinds(watched)).WatchAll();

		var random = new Random(1);
		var compared = new HashSet<int>();
		for (var frame = 0; frame < 1000; frame++)
		{
			var axis = (Axis[])[Axis.X, Axis.Y, Axis.Z];
			var moved = axis[random.Next(3)];
			var value = random.NextDouble() * 2 - 1;
			var button = random.Next(1, 4);
			var pressed = random.Next(2) == 0;
			foreach (var rig in (ReadOnlySpan<Rig>)[plain, watched])
			{
				rig.Stick.SetAxisValue(moved, value);
				rig.Stick.SetButtonState(button, pressed);
			}

			plain.Step();
			var values = watched.StepAndRead();

			foreach (var output in (ReadOnlySpan<Axis>)[Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz, Axis.Slider1])
			{
				Assert.Equal(plain.Output.GetAxisValue(output), watched.Output.GetAxisValue(output));
			}

			foreach (var (number, route) in watched.Runtime.Routes.Index())
			{
				var sample = values.Samples[number];
				Assert.True(sample.Available);
				if (!sample.Active)
				{
					Assert.Null(sample.Output);
					Assert.Null(sample.Blend);
					continue;
				}

				switch (route.Route)
				{
					case AxisRoute axisRoute:
						Assert.Equal(watched.Output.GetAxisValue(axisRoute.OutputBinding.Axis), sample.Output);
						compared.Add(number);
						break;
					case AxisZoneRoute { Target: OutputButtonBinding target }:
						Assert.Equal(watched.Output.GetButtonState(target.ButtonNumber) ? 1 : 0, sample.Output);
						compared.Add(number);
						break;
					case ButtonToTargetRoute { Target: OutputButtonBinding target }:
						Assert.Equal(watched.Output.GetButtonState(target.ButtonNumber) ? 1 : 0, sample.Output);
						compared.Add(number);
						break;
				}
			}
		}

		// Two silent runtimes would be equal as well. Eight axis routes, one zone and one button have to be in there.
		Assert.Equal(10, compared.Count);
		Assert.True(plain.Synthesizer.Events.Count > 100);
		Assert.Equal(plain.Synthesizer.Events, watched.Synthesizer.Events);
	}

	[Fact]
	public void AxisRoute_RecordsEveryStage()
	{
		using var rig = new Rig();
		rig.Build([], new AxisRoute
		{
			Source = rig.Stick.BindAxis(Axis.X),
			OutputBinding = rig.Output.BindAxis(Axis.X),
			Scale = 0.5,
			Offset = 0.1,
			Modifier = new AxisCurve { Exponent = 2 },
		}).WatchAll();

		rig.Stick.SetAxisValue(Axis.X, 0.8);
		rig.StepAndRead();

		var sample = rig.Sample(RuntimeRouteKind.Axis);
		Assert.True(sample is { Active: true, Available: true, RawMin: -32767, RawMax: 32767 });
		Assert.Equal((int)Math.Round(0.8 * 32767), sample.Raw);
		Assert.Equal(0.8, sample.Normalized!.Value, 10);
		Assert.Equal(0.5, sample.Scaled!.Value, 10);
		Assert.Equal(0.25, sample.Modified!.Value, 10);
		Assert.Equal(rig.Output.GetAxisValue(Axis.X), sample.Output!.Value, 10);
	}

	[Fact]
	public void Blend_IsTheShareThatMadeTheValue()
	{
		using var rig = new Rig();
		rig.Build([], new AxisRoute
		{
			Source = rig.Stick.BindAxis(Axis.X), OutputBinding = rig.Output.BindAxis(Axis.X), Modifier = Blend(rig, isStateful: false),
		}).WatchAll();
		rig.Stick.SetAxisValue(Axis.X, 0.8);

		foreach (var lever in (ReadOnlySpan<double>)[0, 0.25, 0.5, 1, 0.1])
		{
			rig.Stick.SetAxisValue(Axis.Z, lever);
			rig.StepAndRead();

			var sample = rig.Sample(RuntimeRouteKind.Axis);
			Assert.Equal(0.2 + 0.7 * lever, sample.Blend!.Value, 10);
			Assert.Equal(0.8 * (1 - sample.Blend.Value) + 0.2 * sample.Blend.Value, sample.Modified!.Value, 10);
		}
	}

	[Fact]
	public void Blend_OfAHeldOutput_IsTheOneOfTheFrame()
	{
		using var rig = new Rig();
		rig.Build([], new AxisRoute
		{
			Source = rig.Stick.BindAxis(Axis.X), OutputBinding = rig.Output.BindAxis(Axis.X), Modifier = Blend(rig, isStateful: true),
		}).WatchAll();
		rig.Stick.SetAxisValue(Axis.X, 0.8);

		// At rest the normal curve applies alone, whatever FactorLow says.
		rig.StepAndRead();
		Assert.True(rig.Sample(RuntimeRouteKind.Axis) is { Blend: 0.0, Output: 0.8 });

		rig.Stick.SetAxisValue(Axis.Z, 0.5);
		rig.StepAndRead();
		var held = rig.Sample(RuntimeRouteKind.Axis);
		Assert.Equal(0.55, held.Blend!.Value, 10);
		Assert.Equal(0.8, held.Output!.Value, 10);

		// The held offset stays, and what moves on is the mix with this share.
		rig.Stick.SetAxisValue(Axis.X, 0.6);
		rig.StepAndRead();
		var moved = rig.Sample(RuntimeRouteKind.Axis);
		Assert.Equal(0.55, moved.Blend!.Value, 10);
		Assert.Equal(0.8 - 0.2 * (0.45 + 0.25 * 0.55), moved.Output!.Value, 10);

		rig.Stick.SetAxisValue(Axis.Z, 0);
		rig.StepAndRead();
		Assert.Equal(0.0, rig.Sample(RuntimeRouteKind.Axis).Blend);
	}

	/// <summary>It has no share, so the same place has its center.</summary>
	[Fact]
	public void TheCenterOfATrim_IsThere()
	{
		using var rig = new Rig();
		rig.Build([], new AxisRoute
		{
			Source = rig.Stick.BindAxis(Axis.X), OutputBinding = rig.Output.BindAxis(Axis.X), Modifier = new Trim { More = rig.Stick.BindButton(1), Step = 0.1, Over = TimeSpan.Zero },
		}).WatchAll();
		rig.StepAndRead();
		Assert.Equal(0.0, rig.Sample(RuntimeRouteKind.Axis).Blend);
		rig.Stick.PressButton(1);
		rig.StepAndRead();
		Assert.Equal(0.1, rig.Sample(RuntimeRouteKind.Axis).Blend!.Value, 10);
	}

	[Fact]
	public void Blend_IsFoundInsideOtherModifiers()
	{
		using var rig = new Rig();
		rig.Build([],
			new AxisRoute
			{
				Source = rig.Stick.BindAxis(Axis.X),
				OutputBinding = rig.Output.BindAxis(Axis.X),
				Modifier = new WhenButtonPressedAxisModifier
				{
					Buttons = [rig.Stick.BindButton(1)], WhenPressed = Blend(rig, isStateful: true), WhenNotPressed = new AxisCurve { Exponent = 2 },
				},
			},
			rig.Stick.BindAxis(Axis.Y).RouteToMouse(MouseDirection.X, MouseMovement.Relative) with { Modifier = Blend(rig, isStateful: false) }).WatchAll();
		rig.Stick.SetAxisValue(Axis.Z, 1);

		rig.StepAndRead();
		Assert.Null(rig.Sample(RuntimeRouteKind.Axis).Blend);
		Assert.Equal(0.9, rig.Sample(RuntimeRouteKind.Mouse).Blend!.Value, 10);

		rig.Stick.PressButton(1);
		rig.StepAndRead();
		Assert.Equal(0.9, rig.Sample(RuntimeRouteKind.Axis).Blend!.Value, 10);
	}

	[Fact]
	public void Output_IsClamped_ModifiedIsNot()
	{
		using var rig = new Rig();
		rig.Build([], new AxisRoute
		{
			Source = rig.Stick.BindAxis(Axis.X), OutputBinding = rig.Output.BindAxis(Axis.X), Scale = 3, Modifier = null,
		}).WatchAll();

		rig.Stick.SetAxisValue(Axis.X, -0.5);
		rig.StepAndRead();

		var sample = rig.Sample(RuntimeRouteKind.Axis);
		Assert.Equal(-1.5, sample.Modified);
		Assert.Equal(-1, sample.Output);
	}

	[Fact]
	public void HiddenRoute_HasItsInputOnly()
	{
		using var rig = new Rig();
		rig.Build([new Layer("mode")],
			rig.Stick.BindAxis(Axis.X).RouteTo(rig.Output.BindAxis(Axis.X)),
			rig.Stick.BindAxis(Axis.Y).RouteTo(rig.Output.BindAxis(Axis.X)).In("mode"),
			rig.Stick.BindButton(1).UseLayer("mode")).WatchAll();
		rig.Stick.SetAxisValue(Axis.X, 0.5);
		rig.Stick.SetAxisValue(Axis.Y, -0.5);

		rig.StepAndRead();
		Assert.True(rig.Sample(RuntimeRouteKind.Axis).Active);
		Assert.False(rig.Sample(RuntimeRouteKind.Axis, "mode").Active);

		rig.Stick.PressButton(1);
		var frame = rig.StepAndRead();

		Assert.Equal("mode", rig.Runtime.LayerNames[frame.Layer]);
		var hidden = rig.Sample(RuntimeRouteKind.Axis);
		Assert.True(hidden is { Active: false, Available: true, Normalized: 0.5, Raw: not null, Scaled: null, Modified: null, Output: null });
		Assert.Equal(-0.5, rig.Sample(RuntimeRouteKind.Axis, "mode").Output);
	}

	[Fact]
	public void UnavailableSource_HasNoValues_AndMouseAxesHaveNoRaw()
	{
		using var rig = new Rig();
		rig.Build([], Mouse.X.AsVirtualStick(100).RouteTo(rig.Output.BindAxis(Axis.X))).WatchAll();
		rig.StepAndRead();
		rig.Mouse.Move(50, 0);
		rig.StepAndRead();
		Assert.True(rig.Sample(RuntimeRouteKind.Axis) is { Available: true, Raw: null, RawMin: null, RawMax: null, Output: 0.5 });

		rig.Mouse.FailWith = "unplugged";
		rig.StepAndRead();

		Assert.Equal(new() { Active = true }, rig.Sample(RuntimeRouteKind.Axis));
		Assert.Equal(0.5, rig.Output.GetAxisValue(Axis.X));
	}

	/// <summary>One that a state recenters is worked out in another place, which nobody should see here.</summary>
	[Fact]
	public void AMouseStickThatAStateRecenters_IsAMouseAxisToAWatcher()
	{
		using var rig = new Rig();
		var toggle = rig.Stick.BindButton(1).Toggled();
		rig.Build([], Mouse.X.AsVirtualStick(100, toggle).RouteTo(rig.Output.BindAxis(Axis.X))).WatchAll();
		rig.StepAndRead();
		rig.Mouse.Move(50, 0);
		rig.StepAndRead();

		Assert.True(rig.Sample(RuntimeRouteKind.Axis) is { Available: true, Raw: null, Output: 0.5 });
		Assert.Equal([new(RuntimeControlKind.MouseAxis, 0, (int)MouseAxis.X), new(RuntimeControlKind.ComputedButton, 0, 0)],
			rig.Runtime.Controls.Where(static control => control.DeviceId == 0 && control.Kind is not (RuntimeControlKind.Axis or RuntimeControlKind.Button)));
		Assert.Equal([toggle, null], rig.Runtime.ComputedSources);

		rig.Mouse.FailWith = "unplugged";
		rig.StepAndRead();
		Assert.Equal(new() { Active = true }, rig.Sample(RuntimeRouteKind.Axis));
	}

	[Fact]
	public void LayerChanges_SayWhy()
	{
		using var rig = new Rig();
		rig.Build([new Layer("held"), new Layer("cycled"), new Layer("chosen")],
			rig.Stick.BindButton(1).UseLayer("held"),
			rig.Stick.BindButton(2).CycleLayers("cycled", "main"),
			new ButtonMacroRoute { Binding = rig.Stick.BindButton(3), OnPress = [Macros.ActivateLayer("chosen")], OnRelease = [Macros.DeactivateLayer("chosen")] })
			.WatchAll();
		rig.Step();

		Assert.Equal(["main>held Hold"], After(1, pressed: true));
		Assert.Equal(["held>main Hold"], After(1, pressed: false));
		Assert.Equal(["main>cycled Cycle"], After(2, pressed: true));
		Assert.Empty(After(2, pressed: false));
		// The hold ends, and the layer below it is the cycled one.
		Assert.Equal(["cycled>held Hold"], After(1, pressed: true));
		Assert.Equal(["held>cycled Hold"], After(1, pressed: false));
		Assert.Equal(["cycled>chosen Macro"], After(3, pressed: true));
		Assert.Equal(["chosen>main Macro"], After(3, pressed: false));
		return;

		string[] After(int button, bool pressed)
		{
			rig.Stick.SetButtonState(button, pressed);
			rig.Step();
			var changes = new List<string>();
			while (rig.Trace!.TryReadLayerChange(out var change))
			{
				changes.Add($"{rig.Runtime.LayerNames[change.Previous]}>{rig.Runtime.LayerNames[change.Layer]} {change.Cause}");
			}

			return [..changes];
		}
	}

	[Fact]
	public void UnreadLayerChanges_DontStopTheLoop()
	{
		using var rig = new Rig();
		rig.Build([new Layer("held")],
			rig.Stick.BindAxis(Axis.X).RouteTo(rig.Output.BindAxis(Axis.X)),
			rig.Stick.BindButton(1).UseLayer("held")).WatchAll();

		for (var frame = 0; frame < 1000; frame++)
		{
			rig.Stick.SetButtonState(1, frame % 2 == 0);
			rig.Step();
		}

		var count = 0;
		while (rig.Trace!.TryReadLayerChange(out _))
		{
			count++;
		}

		Assert.InRange(count, 1, 999);
	}

	[Fact]
	public void WithoutWatchedRoutes_NothingIsRecorded()
	{
		using var rig = new Rig();
		rig.Build([], rig.Stick.BindAxis(Axis.X).RouteTo(rig.Output.BindAxis(Axis.X))).WatchAll();
		var frame = rig.StepAndRead();

		rig.Trace!.Watch([]);
		rig.Step();
		Assert.False(rig.Trace.TryRead(frame));

		var number = rig.Trace.Watch([0]);
		Assert.Equal(number, rig.StepAndRead().Watch);
	}

	[Fact]
	public void WatchedFrame_DoesNotAllocate()
	{
		using var rig = new Rig();
		rig.Build([new Layer("mode")], AllKinds(rig)).WatchAll();
		Frames(200);

		var before = AllocatedBytes.Start();
		// The fake synthesizer keeps a list of its events, so nothing here may move the mouse or scroll.
		rig.Stick.SetAxisValue(Axis.X, 0);
		rig.Stick.SetAxisValue(Axis.Y, 0);
		rig.Stick.SetAxisValue(Axis.Z, 0);
		for (var frame = 0; frame < 500; frame++)
		{
			rig.Stick.SetButtonState(1 + frame % 3, frame % 2 == 0);
			rig.Step();
		}

		Assert.Equal(0, AllocatedBytes.Since(before));
		return;

		void Frames(int count)
		{
			for (var frame = 0; frame < count; frame++)
			{
				rig.Stick.SetAxisValue(Axis.X, frame % 7 / 7.0);
				rig.Stick.SetAxisValue(Axis.Y, frame % 5 / 5.0);
				rig.Stick.SetButtonState(1 + frame % 3, frame % 2 == 0);
				rig.Step();
			}
		}
	}

	/// <summary>With moving axes, which the test above can't have.</summary>
	[Fact]
	public void WatchedFrame_WithMovingCurves_DoesNotAllocate()
	{
		using var rig = new Rig();
		rig.Build([new Layer("mode")], [..AllKinds(rig).Where(static route => route is not (AxisToMouseRoute or AxisToScrollRoute))]).WatchAll();
		Frames(200);

		var before = AllocatedBytes.Start();
		Frames(500);

		Assert.Equal(0, AllocatedBytes.Since(before));
		return;

		void Frames(int count)
		{
			for (var frame = 0; frame < count; frame++)
			{
				rig.Stick.SetAxisValue(Axis.X, frame % 7 / 7.0);
				rig.Stick.SetAxisValue(Axis.Y, frame % 5 / 5.0);
				rig.Stick.SetAxisValue(Axis.Z, frame % 11 / 11.0);
				rig.Stick.SetButtonState(1 + frame % 3, frame % 2 == 0);
				rig.Step();
			}
		}
	}

	/// <summary>What each of several modifiers does, also while another mode takes one output of the fine axis and only the other half works.</summary>
	[Fact]
	public void SeveralModifiers_AreRecorded_WithoutAllocating()
	{
		using var rig = new Rig();
		var blend = new BlendedAxisCurve { NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.5 }, ModifierAxes = [rig.Stick.BindAxis(Axis.Z)], Stateful = true };
		var (noCoarse, noFine) = (new Layer("noCoarse"), new Layer("noFine"));
		rig.Build([noCoarse, noFine],
			rig.Stick.BindAxis(Axis.X).RouteWithFineAxis(new()
			{
				CoarseAxis = rig.Output.BindAxis(Axis.X), FineAxis = rig.Output.BindAxis(Axis.Y), FineAxisScale = 0.5,
				Modifier = blend.Then(new AxisCurve { Max = 0.5 }).Then(new AxisCurve { Exponent = 2 }),
			}),
			rig.Stick.BindAxis(Axis.Y).RouteTo(rig.Output.BindAxis(Axis.X)).In(noCoarse), rig.Stick.BindAxis(Axis.Y).RouteTo(rig.Output.BindAxis(Axis.Y)).In(noFine),
			rig.Stick.BindButton(1).UseLayer(noCoarse), rig.Stick.BindButton(2).UseLayer(noFine)).WatchAll();
		var halves = rig.Runtime.Routes.Index().Where(static route => route.Item is { Kind: RuntimeRouteKind.Axis, Layer: "main" }).Select(static route => route.Index).ToArray();
		Assert.Equal(2, halves.Length);
		Frames(100);

		var before = AllocatedBytes.Start();
		var works = Frames(300);
		Assert.Equal(0, AllocatedBytes.Since(before));
		Assert.Equal((300, 200), works);
		return;

		// How often what one of the halves says is right, and how often each of them did.
		(int Any, int Coarse) Frames(int count)
		{
			var (any, coarse) = (0, 0);
			for (var number = 0; number < count; number++)
			{
				rig.Stick.SetAxisValue(Axis.X, number % 7 / 7.0);
				rig.Stick.SetAxisValue(Axis.Z, number % 5 / 5.0);
				rig.Stick.SetButtonState(1, number % 3 == 1);
				rig.Stick.SetButtonState(2, number % 3 == 2);
				var frame = rig.StepAndRead();
				var isRight = false;
				foreach (var half in halves)
				{
					var sample = frame.Samples[half];
					var steps = frame.StepsOf(half);
					var works = sample.Active && steps.Length == 3 && steps[0].Input == sample.Scaled && steps[0].Blend == sample.Blend && steps[1].Input == steps[0].Output
						&& steps[1].Output == steps[1].Input * 0.5 && Math.Abs(steps[2].Output - steps[1].Output * steps[1].Output) < 1e-9 && steps[1].Blend is null;
					isRight |= works;
					coarse += works && half == halves[0] ? 1 : 0;
				}

				any += isRight ? 1 : 0;
			}

			return (any, coarse);
		}
	}

	/// <summary>Macros that hold buttons down, press and let go while they are watched, and a frame is read each time.</summary>
	[Fact]
	public void WatchedFrame_WithMacrosThatHoldButtons_DoesNotAllocate()
	{
		using var rig = new Rig { IsSilent = true };
		rig.Build([],
			new ButtonMacroRoute { Binding = rig.Stick.BindButton(1), OnPress = [rig.Output.BindButton(3).Press(), rig.Output.BindButton(4).Press(), Macros.PressKey(NamedKey.A)], OnRelease = [rig.Output.BindButton(4).Release(), Macros.ReleaseKey(NamedKey.A)] },
			new ButtonMacroRoute { Binding = rig.Stick.BindButton(2), OnPress = [rig.Output.BindButton(3).Release(), rig.Output.BindButton(5).Press(), Macros.PressMouseButton(OutputMouseButton.X1)], OnRelease = [rig.Output.BindButton(5).Release(), Macros.ReleaseMouseButton(OutputMouseButton.X1)] }).WatchAll();

		// The very first frames, with the first press, are measured too: nothing may wait for a first use.
		var before = AllocatedBytes.Start();
		var held = 0;
		for (var frame = 0; frame < 500; frame++)
		{
			rig.Stick.SetButtonState(1, frame % 4 < 2);
			rig.Stick.SetButtonState(2, frame % 6 < 3);
			held = Math.Max(held, rig.StepAndRead().Held.Length);
		}

		Assert.Equal(0, AllocatedBytes.Since(before));
		Assert.Equal(5, held);
	}

	[Fact]
	public async Task ReadingWhileTheLoopWrites_NeverMixesTwoFrames()
	{
		using var rig = new Rig();
		rig.Build([],
			rig.Stick.BindAxis(Axis.X).RouteTo(rig.Output.BindAxis(Axis.X)),
			rig.Stick.BindAxis(Axis.X).RouteTo(rig.Output.BindAxis(Axis.Y)),
			rig.Stick.BindAxis(Axis.X).RouteTo(rig.Output.BindAxis(Axis.Z))).WatchAll();

		var isDone = false;
		var loop = Task.Factory.StartNew(() =>
		{
			for (var frame = 1; frame <= 50_000; frame++)
			{
				rig.Stick.SetAxisValue(Axis.X, frame / 50_000.0);
				rig.Step();
			}

			Volatile.Write(ref isDone, true);
		}, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);

		var values = rig.Trace!.CreateFrame();
		var read = 0;
		while (!Volatile.Read(ref isDone))
		{
			if (rig.Trace.TryRead(values))
			{
				read++;
				Assert.Equal(values.Samples[0], values.Samples[1]);
				Assert.Equal(values.Samples[0], values.Samples[2]);
				Assert.Equal(values.Timestamp / DefaultFrameTime.Ticks / 50_000.0, values.Samples[0].Output!.Value, 9);
			}
		}

		await loop;
		Assert.True(read > 0);
	}

	private static IConfigurableRoute Cycle(Rig rig, bool byMacro, params ReadOnlySpan<LayerReference> layers) => byMacro
		? new ButtonMacroRoute { Binding = rig.Stick.BindButton(5), OnPress = [Macros.CycleLayers(layers)] }
		: rig.Stick.BindButton(5).CycleLayers(layers);

	/// <summary>Without a route there is nothing to watch, and no frame says its layer.</summary>
	private static IConfigurableRoute Any(Rig rig) => rig.Stick.BindAxis(Axis.X).RouteTo(rig.Output.BindAxis(Axis.X));

	private static string LayerOf(Rig rig) => rig.Runtime.LayerNames[rig.StepAndRead().Layer];

	/// <summary>The button that has chosen the layer can still be down. That is no second press, but the next one is.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ContinueFrom_KeepsTheChosenLayer(bool byMacro)
	{
		using var old = new Rig();
		old.Build([new("one"), new("two")], Any(old), Cycle(old, byMacro, "one", "two")).WatchAll();
		old.Stick.PressButton(5);
		old.StepAndRead();
		Assert.Equal("one", LayerOf(old));

		using var next = new Rig();
		// It has another number here.
		next.Build([new("two"), new("new"), new("one")], Any(next), Cycle(next, byMacro, "one", "two"));
		next.Stick.PressButton(5);
		next.Runtime.ContinueFrom(old.Runtime);
		next.WatchAll();

		Assert.Equal("one", LayerOf(next));
		Assert.Equal("one", LayerOf(next));
		next.Stick.ReleaseButton(5);
		Assert.Equal("one", LayerOf(next));
		next.Stick.PressButton(5);
		next.StepAndRead();
		Assert.Equal("two", LayerOf(next));
	}

	[Fact]
	public void ContinueFrom_LayerThatIsGone_StartsInMain()
	{
		using var old = new Rig();
		old.Build([new("one")], Any(old), Cycle(old, false, "one")).WatchAll();
		old.Stick.PressButton(5);
		Assert.Equal("one", LayerOf(old));

		using var next = new Rig();
		next.Build([new("two")], Any(next), Cycle(next, false, "two"));
		next.Runtime.ContinueFrom(old.Runtime);
		next.WatchAll();

		Assert.Equal("main", LayerOf(next));
	}

	[Fact]
	public void ContinueFrom_LayerThatIsGone_StartsInTheNearestOneBelowIt()
	{
		using var old = new Rig();
		old.Build([new("one"), new("inner", "one"), new("innermost", "inner")], Any(old), Cycle(old, false, "innermost")).WatchAll();
		old.Stick.PressButton(5);
		Assert.Equal("innermost", LayerOf(old));

		using var next = new Rig();
		next.Build([new("one"), new("other", "one")], Any(next), Cycle(next, false, "other"));
		next.Runtime.ContinueFrom(old.Runtime);
		next.WatchAll();

		Assert.Equal("one", LayerOf(next));
	}

	/// <summary>The hold covers the chosen layer, which has to be there when it ends.</summary>
	[Fact]
	public void ContinueFrom_WhileALayerIsHeld_KeepsTheOneBelow_AndRunsNoHooks()
	{
		var hook = new Layer("held") { OnActivated = [Macros.ActivateLayer("other")] };
		using var old = new Rig();
		old.Build([new("one"), new("held"), new("other")], Any(old), Cycle(old, false, "one"), old.Stick.BindButton(6).UseLayer("held")).WatchAll();
		old.Stick.PressButton(5);
		old.StepAndRead();
		old.Stick.PressButton(6);
		Assert.Equal("held", LayerOf(old));

		using var next = new Rig();
		next.Build([new("one"), hook, new("other")], Any(next), Cycle(next, false, "one"), next.Stick.BindButton(6).UseLayer("held"));
		next.Stick.PressButton(6);
		next.Runtime.ContinueFrom(old.Runtime);
		next.WatchAll();

		Assert.Equal("held", LayerOf(next));
		next.StepAndRead();
		next.Stick.ReleaseButton(6);
		Assert.Equal("one", LayerOf(next));
	}

	[Fact]
	public void EnablingTwice_IsRefused()
	{
		using var rig = new Rig();
		rig.Build([], rig.Stick.BindAxis(Axis.X).RouteTo(rig.Output.BindAxis(Axis.X))).WatchAll();

		Assert.Throws<InvalidOperationException>(rig.Runtime.EnableTrace);
	}
}
