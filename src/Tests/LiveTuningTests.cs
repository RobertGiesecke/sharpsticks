namespace SharpSticks.Tests;

/// <summary>Curves of a runtime that is built for it take new numbers while it runs.</summary>
public sealed class LiveTuningTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>? _Runtime;

	public LiveTuningTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddAxis(Axis.Rx).AddAxis(Axis.Ry).AddAxis(Axis.Rz).AddAxis(Axis.Slider1).AddButtons(2).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddAxis(Axis.Rx).AddAxis(Axis.Ry).AddAxis(Axis.Rz).AddAxis(Axis.Slider1).AddButtons(2).Build();
	}

	public void Dispose()
	{
		_Runtime?.Dispose();
		_Fakes.Dispose();
	}

	private ITunableRuntime Build(bool enableLiveTuning, params IConfigurableRoute[] routes)
	{
		_Runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			TimeSource = _Fakes.TimeSource,
			HostInput = _Fakes.HostInput,
			EnableLiveTuning = enableLiveTuning,
			Routes = [..routes],
		});
		return (ITunableRuntime)_Runtime;
	}

	private AxisRoute Route(Axis axis, IAxisModifier modifier) => new()
	{
		Source = _Stick.BindAxis(axis),
		OutputBinding = _Output.BindAxis(axis),
		Modifier = modifier,
	};

	private void Step()
	{
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(4));
		_Runtime!.ProcessFrame();
	}

	[Fact]
	public void TryTune_ChangesEveryRouteOfTheCurve_AtTheNextFrame()
	{
		var curve = new AxisCurve { Id = "c-fine", Max = 0.5 };
		var runtime = Build(true, Route(Axis.X, curve), Route(Axis.Y, curve), Route(Axis.Z, new AxisCurve { Max = 0.5 }));
		foreach (var axis in (ReadOnlySpan<Axis>)[Axis.X, Axis.Y, Axis.Z])
		{
			_Stick.SetAxisValue(axis, 0.8);
		}

		Step();
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 12);

		Assert.True(runtime.TryTune("c-fine", curve with { Max = 0.25 }));
		// Queued until the frame.
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 12);

		Step();
		Assert.Equal(0.2, _Output.GetAxisValue(Axis.X), 12);
		Assert.Equal(0.2, _Output.GetAxisValue(Axis.Y), 12);
		// The same numbers without the id: not that curve.
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.Z), 12);
	}

	[Fact]
	public void SeveralChangesBeforeAFrame_TheLastOneCounts()
	{
		var curve = new AxisCurve { Id = "c", Max = 0.5 };
		var runtime = Build(true, Route(Axis.X, curve));
		_Stick.SetAxisValue(Axis.X, 1.0);

		Assert.True(runtime.TryTune("c", curve with { Max = 0.1 }));
		Assert.True(runtime.TryTune("c", curve with { Max = 0.2 }));
		Assert.True(runtime.TryTune("c", curve with { Max = 0.3 }));
		Step();

		Assert.Equal(0.3, _Output.GetAxisValue(Axis.X), 12);
	}

	private static readonly (double Max, double Exponent, double LinearShare, double Saturation)[] Kinds =
	[
		(1.0, 1.0, 0.0, 1.0),
		(0.0, 1.0, 0.0, 1.0),
		(0.6, 1.0, 0.0, 0.8),
		(0.7, 2.4, 0.0, 1.0),
		(-0.7, 2.4, 0.3, 0.75),
		(1.0, 0.4, 1.0, 1.0),
	];

	public static TheoryData<double, double, double, double> Curves => [..Kinds.Select(static kind => new TheoryDataRow<double, double, double, double>(kind.Max, kind.Exponent, kind.LinearShare, kind.Saturation))];

	/// <summary>Every kind of curve, reached by tuning from every other kind, gives what the curve built for those numbers gives.</summary>
	[Theory]
	[MemberData(nameof(Curves))]
	public void ATunedCurve_GivesWhatTheCurveBuiltWithThoseNumbersGives(double max, double exponent, double linearShare, double saturation)
	{
		var target = new AxisCurve { Max = max, Exponent = exponent, LinearShare = linearShare, Saturation = saturation };
		ReadOnlySpan<Axis> axes = [Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz];
		var routes = new List<IConfigurableRoute> { Route(Axis.Slider1, target) };
		for (var index = 0; index < Kinds.Length; index++)
		{
			var start = Kinds[index];
			routes.Add(Route(axes[index], new AxisCurve { Id = $"c{index}", Max = start.Max, Exponent = start.Exponent, LinearShare = start.LinearShare, Saturation = start.Saturation }));
		}

		var runtime = Build(true, [..routes]);
		for (var index = 0; index < Kinds.Length; index++)
		{
			Assert.True(runtime.TryTune($"c{index}", target));
		}

		for (var position = -1.0; position <= 1.0; position += 0.0625)
		{
			_Stick.SetAxisValue(Axis.Slider1, position);
			foreach (var axis in axes)
			{
				_Stick.SetAxisValue(axis, position);
			}

			Step();
			foreach (var axis in axes)
			{
				Assert.Equal(_Output.GetAxisValue(Axis.Slider1), _Output.GetAxisValue(axis));
			}
		}
	}

	[Fact]
	public void WithoutTheOption_NothingCanBeTuned_AndCurvesAreBuiltAsBefore()
	{
		var curve = new AxisCurve { Id = "c", Max = 0.5 };
		var runtime = Build(false, Route(Axis.X, curve));
		_Stick.SetAxisValue(Axis.X, 1.0);

		Assert.False(runtime.CanTune("c"));
		Assert.False(runtime.TryTune("c", curve with { Max = 0.25 }));
		Step();

		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X), 12);
		Assert.Null(((IRuntimeContext)_Runtime!).LiveTuning);
	}

	[Fact]
	public void WhatCanNotBeTuned_IsRefused_AndChangesNothing()
	{
		var curve = new AxisCurve { Id = "c", Max = 0.5 };
		var blend = new BlendedAxisCurve
		{
			Id = "b", NormalCurve = curve, PrecisionCurve = new AxisCurve { Max = 0.2 }, ModifierAxes = [_Stick.BindAxis(Axis.Z)], Stateful = true,
		};
		var runtime = Build(true, Route(Axis.X, blend));

		Assert.True(runtime.CanTune("c"));
		Assert.True(runtime.CanTune("b"));
		Assert.False(runtime.CanTune("other"));
		Assert.False(runtime.TryTune("other", curve));
		// Another kind of modifier.
		Assert.False(runtime.TryTune("c", blend));
		Assert.False(runtime.TryTune("b", curve));
		// Decides at build time whether the runtime keeps ticking.
		Assert.False(runtime.TryTune("b", blend with { OffsetDecayTime = TimeSpan.FromMilliseconds(300) }));
		Assert.False(runtime.TryTune("b", blend with { LeverSmoothingTimeConstant = TimeSpan.FromMilliseconds(30) }));
		Assert.False(runtime.TryTune("b", blend with { Stateful = false }));
	}

	[Fact]
	public void ABlend_TakesItsNumbers_AndTheCurvesInsideTheirOwn()
	{
		var normal = new AxisCurve { Id = "n" };
		var precision = new AxisCurve { Id = "p", Max = 0.2 };
		var blend = new BlendedAxisCurve { Id = "b", NormalCurve = normal, PrecisionCurve = precision, ModifierAxes = [_Stick.BindAxis(Axis.Z)] };
		var runtime = Build(true, Route(Axis.X, blend));
		_Stick.SetAxisValue(Axis.X, 1.0);
		_Stick.SetAxisValue(Axis.Z, 1.0);
		Step();
		Assert.Equal(0.2, _Output.GetAxisValue(Axis.X), 12);

		// At most half of the precision curve.
		Assert.True(runtime.TryTune("b", blend with { FactorHigh = 0.5 }));
		Step();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), 12);

		Assert.True(runtime.TryTune("p", precision with { Max = 0.4 }));
		Step();
		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), 12);
	}

	[Fact]
	public void ABlendWithDecay_TakesAnotherDecay()
	{
		var blend = new BlendedAxisCurve
		{
			Id = "b", NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.2 }, ModifierAxes = [_Stick.BindAxis(Axis.Z)],
			Stateful = true, OffsetDecayTime = TimeSpan.FromSeconds(100),
		};
		var runtime = Build(true, Route(Axis.X, blend));
		_Stick.SetAxisValue(Axis.X, 1.0);
		Step();
		_Stick.SetAxisValue(Axis.Z, 1.0);
		Step();
		// Held where it was.
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.X), 3);

		Assert.True(runtime.TryTune("b", blend with { OffsetDecayTime = TimeSpan.FromMilliseconds(1) }));
		Step();
		Step();

		Assert.Equal(0.2, _Output.GetAxisValue(Axis.X), 3);
	}

	[Fact]
	public void TryTune_WakesALoopThatWaitsForItsDevices()
	{
		var curve = new AxisCurve { Id = "c", Max = 0.5 };
		var runtime = Build(true, Route(Axis.X, curve));
		_Stick.SetAxisValue(Axis.X, 1.0);
		_Runtime!.ProcessFrame();
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X), 12);
		// Nothing moves: the loop would wait for ever.
		Assert.Equal(Timeout.Infinite, _Runtime.ComputeWaitTimeoutMs());

		using var cancel = new CancellationTokenSource();
		var loop = Task.Factory.StartNew(() => _Runtime.Run(cancel.Token), TaskCreationOptions.LongRunning);
		try
		{
			Assert.True(runtime.TryTune("c", curve with { Max = 0.25 }));
			Assert.True(SpinWait.SpinUntil(() => _Output.GetAxisValue(Axis.X) == 0.25, TimeSpan.FromSeconds(10)));
		}
		finally
		{
			cancel.Cancel();
			loop.Wait(TimeSpan.FromSeconds(10));
		}
	}

	[Fact]
	public void TuningAllocatesNothingInTheFrame()
	{
		var curve = new AxisCurve { Id = "c", Max = 0.5 };
		var blend = new BlendedAxisCurve { Id = "b", NormalCurve = curve, PrecisionCurve = new AxisCurve { Max = 0.2 }, ModifierAxes = [_Stick.BindAxis(Axis.Z)] };
		var runtime = Build(true, Route(Axis.X, blend), Route(Axis.Y, curve));
		_Stick.SetAxisValue(Axis.X, 1.0);
		for (var warm = 0; warm < 3; warm++)
		{
			runtime.TryTune("c", curve with { Max = 0.3 });
			runtime.TryTune("b", blend with { FactorHigh = 0.9 });
			_Runtime!.ProcessFrame();
		}

		runtime.TryTune("c", curve with { Max = 0.4 });
		runtime.TryTune("b", blend with { FactorHigh = 0.8 });
		var before = GC.GetAllocatedBytesForCurrentThread();
		_Runtime!.ProcessFrame();
		var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.Equal(0, allocated);
	}
}
