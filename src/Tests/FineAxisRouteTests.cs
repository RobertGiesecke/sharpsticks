namespace SharpSticks.Tests;

/// <summary>
/// Behavioral coverage for the coarse/fine output split
/// (`BindingExtensions.RouteWithFineAxis`): small values travel on the fine
/// axis scaled up by <c>1 / FineAxisScale</c>, large ones on the coarse axis,
/// the inactive axis rests at center, and the in-game sum
/// <c>coarse + fine · FineAxisScale</c> equals the value at every step.
/// </summary>
public sealed class FineAxisRouteTests : IDisposable
{
	private const double Precision = 1e-9;
	private const double FineScale = 0.1;

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public FineAxisRouteTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick")
			.AddAxis(Axis.X)
			.AddAxis(Axis.Slider1)
			.AddAxis(Axis.Slider2)
			.Build();
		_Output = _Fakes.AddOutputDevice()
			.AddAxis(Axis.X)  // coarse
			.AddAxis(Axis.Rx) // fine
			.Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private double Coarse => _Output.GetAxisValue(Axis.X);
	private double Fine => _Output.GetAxisValue(Axis.Rx);
	private double InGame => Coarse + Fine * FineScale;

	[Fact]
	public void ZoomExampleConfiguration_FineAxisFollowsTheStick_WhenFullyZoomed()
	{
		// Mirrors the roll route of examples/InTheBlack-zoom-hack.cs: a stateful blend
		// between an exponent-1.8 normal curve and a 1 % precision curve, driven by the
		// larger of two unsigned levers, split at the precision curve's Max.
		const double scale = 0.01;
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0, Exponent = 1.8 },
			PrecisionCurve = new AxisCurve { Max = scale },
			ModifierAxes =
			[
				_Stick.BindAxis(Axis.Slider2) with { Mode = AxisMode.Unsigned },
				_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned },
			],
			Stateful = true,
		};
		using var runtime = BuildRuntime(NewOptions(modifier: blended, hysteresis: 0.1) with { FineAxisScale = scale });

		// Levers at rest: the normal curve applies. A small deflection lands inside the
		// fine band, a large one on the coarse axis.
		_Stick.SetAxisValue(Axis.X, 0.05);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(Math.Pow(0.05, 1.8) / scale, Fine, Precision);
		Assert.Equal(0.0, Coarse, Precision);

		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(Math.Pow(0.5, 1.8), Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);

		_Stick.SetAxisValue(Axis.X, 0.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);

		// Fully zoomed with the stick centered: the latched value starts at 0 and every
		// stick delta integrates through the 1 % curve, so the fine axis follows 1:1.
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		foreach (var x in new[] { 0.5, 1.0, -1.0, -0.25, 0.0 })
		{
			_Stick.SetAxisValue(Axis.X, x);
			runtime.ProcessWithDefaultFrameTime();
			Assert.Equal(x, Fine, 1e-6);
			Assert.Equal(0.0, Coarse, Precision);
		}
	}

	[Fact]
	public void SmallValue_TravelsOnFineAxis_CoarseRestsAtCenter()
	{
		using var runtime = BuildRuntime(NewOptions());

		_Stick.SetAxisValue(Axis.X, 0.05);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(0.5, Fine, Precision);

		_Stick.SetAxisValue(Axis.X, -0.05);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(-0.5, Fine, Precision);
	}

	[Fact]
	public void LargeValue_TravelsOnCoarseAxis_FineRestsAtCenter()
	{
		using var runtime = BuildRuntime(NewOptions());

		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.5, Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);
	}

	[Fact]
	public void HandOff_KeepsInGameValueContinuous_AcrossTheBoundary()
	{
		using var runtime = BuildRuntime(NewOptions());

		for (var i = 0; i <= 30; i++)
		{
			var value = i * 0.01;
			_Stick.SetAxisValue(Axis.X, value);
			runtime.ProcessWithDefaultFrameTime();
			Assert.Equal(value, InGame, Precision);
			Assert.True(Coarse == 0.0 || Fine == 0.0, $"both axes active at {value}");
		}

		// Exactly at the boundary the fine axis is saturated, one step beyond
		// the coarse axis carries the value.
		_Stick.SetAxisValue(Axis.X, FineScale);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(1.0, Fine, Precision);
		Assert.Equal(0.0, Coarse, Precision);

		_Stick.SetAxisValue(Axis.X, FineScale + 0.01);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Fine, Precision);
		Assert.Equal(FineScale + 0.01, Coarse, Precision);
	}

	[Fact]
	public void Hysteresis_ReentersFineAxis_OnlyBelowTheReducedThreshold()
	{
		// Enter fine below 0.1 · (1 − 0.2) = 0.08, leave above 0.1.
		using var runtime = BuildRuntime(NewOptions(hysteresis: 0.2));

		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.5, Coarse, Precision);

		_Stick.SetAxisValue(Axis.X, 0.09);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.09, Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);

		_Stick.SetAxisValue(Axis.X, 0.08);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(0.8, Fine, Precision);

		_Stick.SetAxisValue(Axis.X, 0.095);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(0.95, Fine, Precision);

		_Stick.SetAxisValue(Axis.X, 0.1001);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.1001, Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);
	}

	[Fact]
	public void InnerModifier_IsAppliedOncePerFrame_AndFeedsBothAxes()
	{
		var counting = new CountingHalfModifier();
		using var runtime = BuildRuntime(NewOptions(modifier: counting));

		for (var i = 0; i < 5; i++)
		{
			_Stick.SetAxisValue(Axis.X, 0.1);
			runtime.ProcessWithDefaultFrameTime();
		}

		Assert.Equal(5, counting.Updates);
		Assert.Equal(0, counting.Peeks);
		// 0.1 halved = 0.05 → fine axis at 0.5.
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(0.5, Fine, Precision);
	}

	[Fact]
	public void BlendedCurve_FullyEngaged_MovesTheFineAxis_ReleasedMovesTheCoarseAxis()
	{
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0 },
			PrecisionCurve = new AxisCurve { Max = 0.01 },
			ModifierAxes = [_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned }],
		};
		using var runtime = BuildRuntime(NewOptions(modifier: blended));

		// Fully engaged: stick 0.5 → 0.005 in-game, carried as 0.05 on the fine axis.
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(0.05, Fine, Precision);

		// Released: identity curve → 0.5 on the coarse axis.
		_Stick.SetAxisValue(Axis.Slider1, 0.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.5, Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);
	}

	[Fact]
	public void Build_Rejects_SameAxisForBothOutputs()
	{
		var options = NewOptions() with { FineAxis = _Output.BindAxis(Axis.X) };
		Assert.Throws<InvalidOperationException>(() => BuildRuntime(options).Dispose());
	}

	[Theory]
	[InlineData(0.0)]
	[InlineData(-0.1)]
	[InlineData(1.5)]
	public void Build_Rejects_FineAxisScaleOutsideUnitRange(double scale)
	{
		var options = NewOptions() with { FineAxisScale = scale };
		Assert.Throws<InvalidOperationException>(() => BuildRuntime(options).Dispose());
	}

	private FineAxisOptions NewOptions(IAxisModifier? modifier = null, double hysteresis = 0.0) => new()
	{
		CoarseAxis = _Output.BindAxis(Axis.X),
		FineAxis = _Output.BindAxis(Axis.Rx),
		FineAxisScale = FineScale,
		Hysteresis = hysteresis,
		Modifier = modifier,
	};

	private IFakesOutputRuntimeContext BuildRuntime(FineAxisOptions options) =>
		FakesRuntime.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			Routes = [_Stick.BindAxis(Axis.X).RouteWithFineAxis(options)],
		});

	private sealed class CountingHalfModifier : IAxisModifier
	{
		public int Updates { get; private set; }
		public int Peeks { get; private set; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice =>
			new Runtime(this);

		private sealed class Runtime(CountingHalfModifier owner) : IRuntimeAxisModifier
		{
			public double Apply(double input, JoystickState?[] states, ApplyMode applyMode = ApplyMode.Update)
			{
				if (applyMode == ApplyMode.Update)
				{
					owner.Updates++;
				}
				else
				{
					owner.Peeks++;
				}

				return input * 0.5;
			}
		}
	}
}
