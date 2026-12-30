namespace SharpSticks.Tests;

/// <summary>
/// While a continuous integrator (relative mouse/scroll or an absolute-relative axis) is
/// live, the run loop floors its wait to <c>UpdateInterval</c> so <c>ProcessFrame</c> keeps
/// ticking during input gaps; otherwise it waits indefinitely for a device event.
/// <see cref="IOutputRuntimeContext{TInputDevice,TOutputDevice}.ComputeWaitTimeoutMs"/> is
/// exposed so this is assertable without driving the real wait loop.
/// </summary>
public sealed class ContinuousTickTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public ContinuousTickTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Slider1).AddButtons(1).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	[Fact]
	public void NoContinuousRoute_WaitsForDeviceEvent()
	{
		using var runtime = Build(_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)));
		Assert.Equal(System.Threading.Timeout.Infinite, runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void AbsoluteRelativeRoute_FloorsWaitToDefaultInterval()
	{
		using var runtime = Build(Zoom());
		Assert.Equal(4, runtime.ComputeWaitTimeoutMs()); // default ~250 Hz
	}

	[Fact]
	public void UpdateInterval_OverridesTheDefaultFloor()
	{
		using var runtime = FakesRuntime.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			UpdateInterval = TimeSpan.FromMilliseconds(10),
			Routes = [Zoom()],
		});

		Assert.Equal(10, runtime.ComputeWaitTimeoutMs());
	}

	// A bidirectional absolute-relative zoom (both directions on one output axis) — the
	// modifier integrates over time, so its runtime modifier is a continuous integrator.
	private AbsoluteRelativeAxisRoute Zoom() => _Stick.BindAxis(Axis.X).RouteAbsoluteRelative(new()
	{
		IncreaseAxis = _Output.BindAxis(Axis.X),
		DecreaseAxis = _Output.BindAxis(Axis.X),
		SourceInputMinimum = -1.0,
		SourceInputMaximum = 1.0,
		Gain = 6.0,
		IncreaseTimeToFull = TimeSpan.FromSeconds(1),
		DecreaseTimeToFull = TimeSpan.FromSeconds(1),
	});

	private IFakesOutputRuntimeContext Build(params IConfigurableRoute[] routes) =>
		FakesRuntime.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			Routes = [..routes],
		});

	public enum Place
	{
		FirstOfMergedAxes,
		SecondOfMergedAxes,
		ValueOfAnotherAxis,
		SideOfABlend,
		LeverOfABlend,
		OnlyWhile,
		OnlyWhileNot,
		FineAxis,
		LeverOfAFineAxis,
	}

	public static TheoryData<Place> Places => [..Enum.GetValues<Place>()];

	/// <summary>What fades or is smoothed inside of another modifier needs the tick as much as it does alone, and nothing else gets one.</summary>
	[Theory]
	[MemberData(nameof(Places))]
	public void AModifierInsideOfAnotherOne_KeepsTheTick(Place place)
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Slider1).AddButtons(1).Build();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).Build();
		var (x, y, to) = (stick.BindAxis(Axis.X), stick.BindAxis(Axis.Y), output.BindAxis(Axis.X));
		var lever = stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned };
		BlendedAxisCurve Blend(IAxisModifier? lever2 = null, TimeSpan smoothing = default, TimeSpan decay = default) => new()
		{
			NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.2 }, ModifierAxes = [lever2 ?? lever],
			Stateful = true, LeverSmoothingTimeConstant = smoothing, OffsetDecayTime = decay,
		};

		IConfigurableRoute Route(IAxisModifier inner) => place switch
		{
			Place.FirstOfMergedAxes => x.MergeWith(y, new() { OutputBinding = to, First = new() { Modifier = inner } }),
			Place.SecondOfMergedAxes => x.MergeWith(y, new() { OutputBinding = to, Second = new() { Modifier = inner } }),
			Place.ValueOfAnotherAxis => x.RouteTo(to, modifier: new AxisBindingWithModifier { SourceAxis = y, Modifier = inner }),
			Place.SideOfABlend => x.RouteTo(to, modifier: Blend() with { PrecisionCurve = inner }),
			Place.LeverOfABlend => x.RouteTo(to, modifier: Blend(new AxisBindingWithModifier { SourceAxis = lever, Modifier = inner })),
			Place.OnlyWhile => x.RouteTo(to, modifier: new WhenButtonPressedAxisModifier { Buttons = [stick.BindButton(1)], WhenPressed = inner }),
			Place.OnlyWhileNot => x.RouteTo(to, modifier: new WhenButtonPressedAxisModifier { Buttons = [stick.BindButton(1)], WhenNotPressed = inner }),
			Place.FineAxis => x.RouteWithFineAxis(new() { CoarseAxis = to, FineAxis = output.BindAxis(Axis.Y), FineAxisScale = 0.5, Modifier = inner }),
			_ => x.RouteWithFineAxis(new() { CoarseAxis = to, FineAxis = output.BindAxis(Axis.Y), FineAxisScale = 0.5, SwitchAxes = [new AxisBindingWithModifier { SourceAxis = lever, Modifier = inner }] }),
		};

		int Timeout(IAxisModifier inner)
		{
			using var runtime = fakes.BuildRuntime(new() { Name = "test", ConnectedDevices = fakes.InputDevices, Routes = [Route(inner)] });
			return runtime.ComputeWaitTimeoutMs();
		}

		var time = TimeSpan.FromSeconds(1);
		Assert.Equal(4, Timeout(Blend(decay: time)));
		Assert.Equal(4, Timeout(new AxisCurve().Then(Blend(smoothing: time))));
		// Two levels further in.
		Assert.Equal(4, Timeout(new AxisBindingWithModifier { SourceAxis = y, Modifier = new WhenButtonPressedAxisModifier { Buttons = [stick.BindButton(1)], WhenPressed = Blend(decay: time) } }));
		Assert.Equal(System.Threading.Timeout.Infinite, Timeout(Blend()));
		Assert.Equal(System.Threading.Timeout.Infinite, Timeout(new AxisCurve().Then(Blend())));
	}

	private static readonly TimeSpan _Tick = TimeSpan.FromMilliseconds(4);

	/// <summary>A blend that holds nothing and smooths its lever: only while that moves, the output moves without an event.</summary>
	[Theory]
	[MemberData(nameof(Places))]
	public void ASmoothedLever_TicksUntilItHasArrived_AndNoLonger(Place place)
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Slider1).AddAxis(Axis.Slider2).AddButtons(1).Build();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).Build();
		var (x, y, to) = (stick.BindAxis(Axis.X), stick.BindAxis(Axis.Y), output.BindAxis(Axis.X));
		var lever = stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned };
		var other = stick.BindAxis(Axis.Slider2) with { Mode = AxisMode.Unsigned };
		var smoothed = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.2 }, ModifierAxes = [lever], LeverSmoothingTimeConstant = TimeSpan.FromMilliseconds(50),
		};
		var plain = new BlendedAxisCurve { NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.5 }, ModifierAxes = [other], Stateful = true };
		IConfigurableRoute route = place switch
		{
			Place.FirstOfMergedAxes => x.MergeWith(y, new() { OutputBinding = to, First = new() { Modifier = smoothed } }),
			Place.SecondOfMergedAxes => x.MergeWith(y, new() { OutputBinding = to, Second = new() { Modifier = smoothed } }),
			Place.ValueOfAnotherAxis => x.RouteTo(to, modifier: new AxisBindingWithModifier { SourceAxis = y, Modifier = smoothed }),
			Place.SideOfABlend => x.RouteTo(to, modifier: plain with { NormalCurve = smoothed }),
			Place.LeverOfABlend => x.RouteTo(to, modifier: plain with { ModifierAxes = [new AxisBindingWithModifier { SourceAxis = other, Modifier = smoothed }] }),
			Place.OnlyWhile => x.RouteTo(to, modifier: new WhenButtonPressedAxisModifier { Buttons = [stick.BindButton(1)], WhenPressed = smoothed }),
			Place.OnlyWhileNot => x.RouteTo(to, modifier: new AxisCurve().Then(new WhenButtonPressedAxisModifier { Buttons = [stick.BindButton(1)], WhenNotPressed = smoothed })),
			Place.FineAxis => x.RouteWithFineAxis(new() { CoarseAxis = to, FineAxis = output.BindAxis(Axis.Y), FineAxisScale = 0.05, Modifier = smoothed }),
			_ => x.RouteWithFineAxis(new()
			{
				CoarseAxis = to, FineAxis = output.BindAxis(Axis.Y), FineAxisScale = 0.05, SwitchThreshold = 0.5,
				SwitchAxes = [new AxisBindingWithModifier { SourceAxis = other, Modifier = smoothed }],
			}),
		};
		using var runtime = fakes.BuildRuntime(new() { Name = "test", ConnectedDevices = fakes.InputDevices, Routes = [route] });
		stick.SetAxisValue(Axis.X, 0.4);
		stick.SetAxisValue(Axis.Y, 0.3);
		stick.SetAxisValue(Axis.Slider2, 0.8);
		stick.SetButtonState(1, place == Place.OnlyWhile);
		runtime.ProcessFrame(_Tick);
		Assert.Equal(System.Threading.Timeout.Infinite, runtime.ComputeWaitTimeoutMs());

		stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessFrame(_Tick);
		var ticks = TicksOf(runtime);
		// At least until less than what an output axis can show is left.
		Assert.InRange(ticks, 130, 500);

		// What still comes changes nothing.
		var (coarse, fine) = (output.GetAxisValue(Axis.X), output.GetAxisValue(Axis.Y));
		runtime.ProcessFrame(TimeSpan.FromSeconds(5));
		Assert.Equal((coarse, fine), (output.GetAxisValue(Axis.X), output.GetAxisValue(Axis.Y)));
		Assert.Equal(System.Threading.Timeout.Infinite, runtime.ComputeWaitTimeoutMs());
	}

	/// <summary>Runs the frames that the runtime asks for.</summary>
	private static int TicksOf(IFakesOutputRuntimeContext runtime)
	{
		var ticks = 0;
		while (runtime.ComputeWaitTimeoutMs() is var wait and not System.Threading.Timeout.Infinite)
		{
			Assert.Equal(4, wait);
			Assert.True(++ticks < 2000, "It never arrives.");
			runtime.ProcessFrame(_Tick);
		}

		return ticks;
	}

	private AxisRoute Smoothed() => _Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), modifier: new BlendedAxisCurve
	{
		NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.5 }, LeverSmoothingTimeConstant = TimeSpan.FromMilliseconds(50),
		ModifierAxes = [_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned }],
	});

	/// <summary>The time in which nothing moved isn't time in which the lever was on its way.</summary>
	[Fact]
	public void ASmoothedLever_StillMovesSmoothly_AfterALongRest()
	{
		using var runtime = Build(Smoothed());
		_Stick.SetAxisValue(Axis.X, 1.0);
		runtime.ProcessFrame(_Tick);
		foreach (var lever in (double[])[1.0, 0.0, 0.6])
		{
			var before = _Output.GetAxisValue(Axis.X);
			_Stick.SetAxisValue(Axis.Slider1, lever);
			var end = 1.0 - 0.5 * lever;
			runtime.ProcessFrame(TimeSpan.FromSeconds(10));
			Assert.Equal(before, _Output.GetAxisValue(Axis.X), 1e-12);
			runtime.ProcessFrame(_Tick);
			Assert.Equal(end + (before - end) * Math.Exp(-4.0 / 50.0), _Output.GetAxisValue(Axis.X), 1e-9);
			TicksOf(runtime);
			Assert.Equal(end, _Output.GetAxisValue(Axis.X), 1e-12);
		}
	}

	/// <summary>In a layer without the route, nothing of it is worth a frame.</summary>
	[Fact]
	public void ASmoothedLever_DoesNotTick_InAnotherLayer()
	{
		var flight = new Layer("flight");
		using var runtime = FakesRuntime.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, Layers = [flight],
			Routes = [Smoothed(), _Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)).In(flight), _Stick.BindButton(1).UseLayer(flight)],
		});
		_Stick.SetAxisValue(Axis.X, 1.0);
		runtime.ProcessFrame(_Tick);
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessFrame(_Tick);
		Assert.Equal(4, runtime.ComputeWaitTimeoutMs());

		_Stick.SetButtonState(1, true);
		runtime.ProcessFrame(_Tick);
		Assert.Equal(System.Threading.Timeout.Infinite, runtime.ComputeWaitTimeoutMs());

		_Stick.SetButtonState(1, false);
		runtime.ProcessFrame(_Tick);
		Assert.InRange(TicksOf(runtime), 130, 500);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X), 1e-12);
	}
}