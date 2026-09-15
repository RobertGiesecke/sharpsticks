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
		// Mirrors the pitch route of examples/InTheBlack-zoom-hack.cs: a stateful blend
		// between an exponent-1.8 normal curve and a 1 % precision curve, driven by the
		// larger of two unsigned levers, split onto a 5 % fine axis once the reach is
		// down to 10 %.
		const double precisionMax = 0.01;
		const double scale = 0.05;
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0, Exponent = 1.8 },
			PrecisionCurve = new AxisCurve { Max = precisionMax },
			ModifierAxes =
			[
				_Stick.BindAxis(Axis.Slider2) with { Mode = AxisMode.Unsigned },
				_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned },
			],
			Stateful = true,
		};
		using var runtime = BuildRuntime(NewOptions(modifier: blended, hysteresis: 0.1) with
		{
			FineAxisScale = scale,
			SwitchReach = 0.1,
		});
		static double Blended(double x, double t) => (1.0 - t) * Math.Pow(x, 1.8) + t * precisionMax * x;

		// Levers at rest: the normal curve applies and its reach (±1) is far above the
		// switch reach, so even a small deflection stays on the coarse axis.
		_Stick.SetAxisValue(Axis.X, 0.05);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(Math.Pow(0.05, 1.8), Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);

		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(Math.Pow(0.5, 1.8), Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);

		_Stick.SetAxisValue(Axis.X, 0.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);

		// Lever at 95 % with the stick centered: the reach is 1 − 0.99 · 0.95 ≈ 6 %, so
		// the gate is open, and small deflections — 12 % up, 8 % left in the field —
		// travel on the fine axis at value / 5 % while the coarse axis sits at center.
		_Stick.SetAxisValue(Axis.Slider1, 0.95);
		runtime.ProcessWithDefaultFrameTime();
		foreach (var x in new[] { 0.12, 0.08, -0.12 })
		{
			_Stick.SetAxisValue(Axis.X, x);
			runtime.ProcessWithDefaultFrameTime();
			Assert.Equal(Blended(Math.Abs(x), 0.95) * Math.Sign(x) / scale, Fine, Precision);
			Assert.Equal(0.0, Coarse, Precision);
		}

		// Releasing the lever resets the latch; fully zoomed with the stick centered
		// every stick delta then integrates through the 1 % curve — the fine axis
		// follows at 1 % / 5 %.
		_Stick.SetAxisValue(Axis.Slider1, 0.0);
		_Stick.SetAxisValue(Axis.X, 0.0);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		foreach (var x in new[] { 0.5, 1.0, -1.0, -0.25, 0.0 })
		{
			_Stick.SetAxisValue(Axis.X, x);
			runtime.ProcessWithDefaultFrameTime();
			Assert.Equal(x * precisionMax / scale, Fine, 1e-6);
			Assert.Equal(0.0, Coarse, Precision);
		}
	}

	[Fact]
	public void Gate_KeepsEverythingOnTheCoarseAxis_UntilTheReachableOutputFitsTheFineAxis()
	{
		// Linear blend between an identity curve and a 5 % curve: at lever t the
		// reachable output is 1 − 0.95·t and the value is x times that.
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0 },
			PrecisionCurve = new AxisCurve { Max = 0.05 },
			ModifierAxes = [_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned }],
		};
		using var runtime = BuildRuntime(NewOptions(modifier: blended, hysteresis: 0.1) with { SwitchReach = 0.2 });
		static double Reach(double t) => 1.0 - 0.95 * t;
		const double x = 0.05;
		_Stick.SetAxisValue(Axis.X, x);

		// Lever at rest: the value is inside the fine band, but the stick could reach
		// ±1, so it stays coarse.
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(x, Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);

		// Reach 0.2115 > 0.2: still closed.
		_Stick.SetAxisValue(Axis.Slider1, 0.83);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(x * Reach(0.83), Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);

		// Reach 0.1925 ≤ 0.2: the gate opens and the fine axis takes value / scale.
		_Stick.SetAxisValue(Axis.Slider1, 0.85);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(x * Reach(0.85) / FineScale, Fine, Precision);

		// Hysteresis: reach 0.2115 is still within 0.2 · 1.1, so it stays open ...
		_Stick.SetAxisValue(Axis.Slider1, 0.83);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(x * Reach(0.83) / FineScale, Fine, Precision);

		// ... and reach 0.278 closes it again.
		_Stick.SetAxisValue(Axis.Slider1, 0.76);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(x * Reach(0.76), Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);
	}

	[Fact]
	public void Gate_StaysClosed_WhileALatchedOffsetKeepsTheReachOutsideTheFineAxis()
	{
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0 },
			PrecisionCurve = new AxisCurve { Max = 0.05 },
			ModifierAxes = [_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned }],
			Stateful = true,
		};
		using var runtime = BuildRuntime(NewOptions(modifier: blended));

		// Engage fully with the stick held at 0.5: the output latches at 0.5, and even
		// centering the stick only walks it back by 5 % · 0.5. Nothing the stick can do
		// fits the fine axis, so the coarse axis keeps carrying the value.
		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.5, Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);

		_Stick.SetAxisValue(Axis.X, 0.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.5 - 0.05 * 0.5, Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);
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
	public void InnerModifier_IsUpdatedOncePerFrame_AndProbedAtBothExtremes()
	{
		var counting = new CountingScaledModifier();
		using var runtime = BuildRuntime(NewOptions(modifier: counting));

		for (var i = 0; i < 5; i++)
		{
			_Stick.SetAxisValue(Axis.X, 0.1);
			runtime.ProcessWithDefaultFrameTime();
		}

		// One Update per frame shared by both halves; two side-effect-free peeks per
		// frame measure the reachable output at ±1.
		Assert.Equal(5, counting.Updates);
		Assert.Equal(10, counting.Peeks);
		// Reach 0.05 fits the 0.1 fine axis; 0.1 · 0.05 = 0.005 → fine axis at 0.05.
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(0.05, Fine, Precision);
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

	[Theory]
	[InlineData(0.0)]
	[InlineData(1.5)]
	public void Build_Rejects_SwitchReachOutsideUnitRange(double reach)
	{
		var options = NewOptions() with { SwitchReach = reach };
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

	private sealed class CountingScaledModifier : IAxisModifier
	{
		public int Updates { get; private set; }
		public int Peeks { get; private set; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice =>
			new Runtime(this);

		private sealed class Runtime(CountingScaledModifier owner) : IRuntimeAxisModifier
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

				return input * 0.05;
			}
		}
	}
}
