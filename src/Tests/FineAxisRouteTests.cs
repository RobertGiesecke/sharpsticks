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
			.AddAxis(Axis.Y)
			.AddAxis(Axis.Z)
			.AddAxis(Axis.Slider1)
			.AddAxis(Axis.Slider2)
			.Build();
		_Output = _Fakes.AddOutputDevice()
			.AddAxis(Axis.X)  // coarse
			.AddAxis(Axis.Rx) // fine
			.AddAxis(Axis.Y)
			.AddAxis(Axis.Ry)
			.AddAxis(Axis.Z)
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
		// larger of two unsigned levers, split onto a 5 % fine axis once a lever is
		// pulled at least 90 %.
		const double precisionMax = 0.01;
		const double scale = 0.05;
		ImmutableArray<IAxisModifier> levers =
		[
			_Stick.BindAxis(Axis.Slider2) with { Mode = AxisMode.Unsigned },
			_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned },
		];
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0, Exponent = 1.8 },
			PrecisionCurve = new AxisCurve { Max = precisionMax },
			ModifierAxes = levers,
			Stateful = true,
		};
		using var runtime = BuildRuntime(NewOptions(modifier: blended, hysteresis: 0.1) with
		{
			FineAxisScale = scale,
			SwitchAxes = levers,
			SwitchThreshold = 0.9,
		});
		static double Blended(double x, double t) => (1.0 - t) * Math.Pow(x, 1.8) + t * precisionMax * x;

		// Levers at rest: the normal curve applies and the gate is closed, so even a
		// small deflection stays on the coarse axis.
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

		// Lever at 95 % with the stick centered: the gate is open, and small
		// deflections — 12 % up, 8 % left in the field — travel on the fine axis at
		// value / 5 % while the coarse axis sits at center.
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
	public void ZoomExampleRouteSet_SplitsPitchAndYawIndependently_WithOneSharedCurveInstance()
	{
		// The whole example route set: roll plain, pitch and yaw each split, all three
		// handed the same BlendedAxisCurve instance. Each route must get its own latch.
		const double precisionMax = 0.01;
		const double scale = 0.05;
		ImmutableArray<IAxisModifier> levers =
		[
			_Stick.BindAxis(Axis.Slider2) with { Mode = AxisMode.Unsigned },
			_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned },
		];
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0, Exponent = 1.8 },
			PrecisionCurve = new AxisCurve { Max = precisionMax },
			ModifierAxes = levers,
			Stateful = true,
		};
		using var runtime = FakesRuntime.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			Routes =
			[
				_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), modifier: blended),
				_Stick.BindAxis(Axis.Y).RouteWithFineAxis(new()
				{
					CoarseAxis = _Output.BindAxis(Axis.Y),
					FineAxis = _Output.BindAxis(Axis.Ry),
					FineAxisScale = scale,
					SwitchAxes = levers,
					SwitchThreshold = 0.9,
					Modifier = blended,
				}),
				_Stick.BindAxis(Axis.Z).RouteWithFineAxis(new()
				{
					CoarseAxis = _Output.BindAxis(Axis.Z),
					FineAxis = _Output.BindAxis(Axis.Rx),
					FineAxisScale = scale,
					SwitchAxes = levers,
					SwitchThreshold = 0.9,
					Modifier = blended,
				}),
			],
		});
		static double Blended(double x, double t) => (1.0 - t) * Math.Pow(x, 1.8) + t * precisionMax * x;

		// Lever to 95 % with everything centered, then pitch 12 % up and yaw 8 % left.
		_Stick.SetAxisValue(Axis.Slider1, 0.95);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.Y, 0.12);
		_Stick.SetAxisValue(Axis.Z, -0.08);
		_Stick.SetAxisValue(Axis.X, 0.3);
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Y), Precision);
		Assert.Equal(Blended(0.12, 0.95) / scale, _Output.GetAxisValue(Axis.Ry), Precision);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Z), Precision);
		Assert.Equal(-Blended(0.08, 0.95) / scale, _Output.GetAxisValue(Axis.Rx), Precision);
		// Roll has no split and simply follows the blended curve.
		Assert.Equal(Blended(0.3, 0.95), _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Gate_KeepsEverythingOnTheCoarseAxis_UntilTheLeverReachesTheThreshold()
	{
		// Linear blend between an identity curve and a 5 % curve: at lever t the value
		// is x · (1 − 0.95·t). The same lever gates the split at 90 %.
		var lever = _Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned };
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0 },
			PrecisionCurve = new AxisCurve { Max = 0.05 },
			ModifierAxes = [lever],
		};
		using var runtime = BuildRuntime(NewOptions(modifier: blended, hysteresis: 0.1) with
		{
			SwitchAxes = [lever],
			SwitchThreshold = 0.9,
		});
		static double Blend(double t) => 1.0 - 0.95 * t;
		const double x = 0.05;
		_Stick.SetAxisValue(Axis.X, x);

		// Lever at rest: the value is inside the fine band, but the gate is closed.
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(x, Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);

		// Just below the threshold: still closed.
		_Stick.SetAxisValue(Axis.Slider1, 0.89);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(x * Blend(0.89), Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);

		// At the threshold the gate opens and the fine axis takes value / scale.
		_Stick.SetAxisValue(Axis.Slider1, 0.9);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(x * Blend(0.9) / FineScale, Fine, Precision);

		// Hysteresis: it stays open down to 0.9 · (1 − 0.1) = 0.81 ...
		_Stick.SetAxisValue(Axis.Slider1, 0.85);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(x * Blend(0.85) / FineScale, Fine, Precision);

		// ... and closes below that.
		_Stick.SetAxisValue(Axis.Slider1, 0.8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(x * Blend(0.8), Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);
	}

	[Fact]
	public void OffsetDecay_LetsTheFineAxisTakeOver_AfterEngagingWithADeflectedStick()
	{
		// Zoom engaged at 95 % while holding 30 % pitch: the latch (0.3^1.8 ≈ 11 %) is
		// far above the 5 % fine scale, so the coarse axis carries it. With a 0.5 s
		// offset decay the value relaxes onto the blended curve (well under 1 %) and
		// the fine axis takes over by itself.
		const double precisionMax = 0.01;
		const double scale = 0.05;
		var lever = _Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned };
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0, Exponent = 1.8 },
			PrecisionCurve = new AxisCurve { Max = precisionMax },
			ModifierAxes = [lever],
			Stateful = true,
			OffsetDecayTime = TimeSpan.FromMilliseconds(500),
		};
		using var runtime = BuildRuntime(NewOptions(modifier: blended, hysteresis: 0.1) with
		{
			FineAxisScale = scale,
			SwitchAxes = [lever],
			SwitchThreshold = 0.9,
			Overflow = FineAxisOverflow.CoarseTakesOver,
		});

		_Stick.SetAxisValue(Axis.X, 0.3);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.Slider1, 0.95);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(Math.Pow(0.3, 1.8), Coarse, Precision);
		Assert.Equal(0.0, Fine, Precision);

		for (var i = 0; i < 500; i++)
		{
			runtime.ProcessWithDefaultFrameTime();
		}

		var settled = 0.05 * Math.Pow(0.3, 1.8) + 0.95 * precisionMax * 0.3;
		Assert.Equal(0.0, Coarse, Precision);
		Assert.Equal(settled / scale, Fine, 1e-4);
	}

	[Fact]
	public void FineDeadzone_SnapsATinyFineOutputToExactCenter()
	{
		using var runtime = BuildRuntime(NewOptions() with { FineDeadzone = 0.02 });

		// 0.0015 / 0.1 = 0.015 of the fine axis: below the 2 % deadzone → exact 0.
		_Stick.SetAxisValue(Axis.X, 0.0015);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, Fine, Precision);
		Assert.Equal(0.0, Coarse, Precision);

		// 0.003 / 0.1 = 0.03: above it → passed through unchanged.
		_Stick.SetAxisValue(Axis.X, 0.003);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.03, Fine, Precision);
	}

	[Fact]
	public void LatchedOffsetBeyondTheFineScale_StaysOnTheCoarseAxis_EvenWithTheGateOpen_IfThatTakesOver()
	{
		var lever = _Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned };
		var blended = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0 },
			PrecisionCurve = new AxisCurve { Max = 0.05 },
			ModifierAxes = [lever],
			Stateful = true,
		};
		using var runtime = BuildRuntime(NewOptions(modifier: blended) with { SwitchAxes = [lever], Overflow = FineAxisOverflow.CoarseTakesOver });

		// Engage fully with the stick held at 0.5: the output latches at 0.5, and even
		// centering the stick only walks it back by 5 % · 0.5. The fine axis cannot
		// represent that, so the coarse axis keeps carrying the value although the
		// lever gate is open.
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
	public void InnerModifier_IsUpdatedOncePerFrame_ForBothAxes()
	{
		var counting = new CountingScaledModifier();
		using var runtime = BuildRuntime(NewOptions(modifier: counting));

		for (var i = 0; i < 5; i++)
		{
			_Stick.SetAxisValue(Axis.X, 0.1);
			runtime.ProcessWithDefaultFrameTime();
		}

		// One Update per frame shared by both halves, never a peek.
		Assert.Equal(5, counting.Updates);
		Assert.Equal(0, counting.Peeks);
		// 0.1 · 0.05 = 0.005 → fine axis at 0.05.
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
	public void WithALever_OnlyTheFineAxisMoves_WhileItIsPulled()
	{
		using var runtime = BuildRuntime(WithLever());

		foreach (var (x, fine) in new[] { (0.05, 0.5), (0.5, 1.0), (1.0, 1.0), (-0.05, -0.5), (-0.5, -1.0), (0.0, 0.0), (0.1, 1.0), (0.09, 0.9) })
		{
			Frame(runtime, x, lever: 1.0);
			Assert.Equal(fine, Fine, Precision);
			Assert.Equal(0.0, Coarse, Precision);
			// Not pulled, it is as if there were no fine axis, whatever the value.
			Frame(runtime, x, lever: 0.0);
			Assert.Equal(0.0, Fine, Precision);
			Assert.Equal(x, Coarse, Precision);
		}
	}

	[Fact]
	public void WithALever_ALargeValueJumpsToTheInput_WhenItIsLetGo()
	{
		using var runtime = BuildRuntime(WithLever());

		Frame(runtime, 0.5, lever: 0.0);
		Assert.Equal(0.5, InGame, Precision);
		Frame(runtime, 0.5, lever: 1.0);
		Assert.Equal(FineScale, InGame, Precision);
		Frame(runtime, 0.7, lever: 1.0);
		Assert.Equal(FineScale, InGame, Precision);
		Frame(runtime, 0.7, lever: 0.0);
		Assert.Equal((0.7, 0.0), (Coarse, Fine));

		// A small value is the same in the game on both sides.
		Frame(runtime, 0.04, lever: 0.0);
		Assert.Equal(0.04, InGame, Precision);
		Frame(runtime, 0.04, lever: 1.0);
		Assert.Equal(0.04, InGame, Precision);
	}

	[Fact]
	public void WithALever_NothingSwitchesBackAndForth_WhileItHoversAtItsBorder()
	{
		using var runtime = BuildRuntime(WithLever());

		// Pulled from 0.9 on, let go below 0.9 · (1 − 0.1) = 0.81.
		foreach (var (lever, isPulled) in new[]
		         {
			         (0.89, false), (0.9, true), (0.89, true), (0.9, true), (0.82, true), (0.8, false), (0.82, false), (0.89, false), (0.9, true),
		         })
		{
			Frame(runtime, 0.5, lever);
			Assert.Equal(isPulled ? (0.0, 1.0) : (0.5, 0.0), (Coarse, Fine));
		}
	}

	[Fact]
	public void WithALever_TheFineDeadzoneApplies()
	{
		using var runtime = BuildRuntime(WithLever() with { FineDeadzone = 0.02 });

		Frame(runtime, 0.0015, lever: 1.0);
		Assert.Equal((0.0, 0.0), (Coarse, Fine));
	}

	/// <summary>
	/// Against the rules as they were before there was a choice, written down once more: without a lever nothing may be
	/// different, and neither with one if the coarse axis takes over.
	/// </summary>
	[Theory]
	[InlineData(FineAxisOverflow.CoarseTakesOver, true)]
	[InlineData(null, false)]
	[InlineData(FineAxisOverflow.StopAtEnd, false)]
	[InlineData(FineAxisOverflow.CoarseTakesOver, false)]
	public void WhereTheCoarseAxisTakesOver_EverythingIsAsBefore(FineAxisOverflow? overflow, bool hasLever)
	{
		var options = NewOptions(hysteresis: 0.1) with { SwitchAxes = hasLever ? [Lever] : [] };
		using var runtime = BuildRuntime(overflow is { } chosen ? options with { Overflow = chosen } : options);
		var (wasOpen, wasFine, isFirst, switches) = (!hasLever, false, true, 0);
		foreach (var (x, lever) in Recording())
		{
			Frame(runtime, x, lever);
			var isOpen = !hasLever || lever >= (wasOpen ? 0.9 * (1.0 - 0.1) : 0.9);
			var isFine = isOpen && Math.Abs(x) <= (isFirst || isOpen != wasOpen || wasFine ? FineScale : FineScale * (1.0 - 0.1));
			Assert.Equal(isFine ? 0.0 : x, Coarse, Precision);
			Assert.Equal(isFine ? x / FineScale : 0.0, Fine, Precision);
			switches += isFine == wasFine ? 0 : 1;
			(wasOpen, wasFine, isFirst) = (isOpen, isFine, false);
		}

		Assert.True(switches > 50);
	}

	[Theory]
	[InlineData(FineAxisOverflow.CoarseTakesOver)]
	[InlineData(FineAxisOverflow.StopAtEnd)]
	public void Peek_GivesWhatTheNextFrameGives(FineAxisOverflow overflow)
	{
		var simulator = new AxisSimulator([.._Stick.BindAxis(Axis.X).RouteWithFineAxis(WithLever() with { Overflow = overflow }).GetRoutes().Cast<AxisRoute>()]);
		Span<double> outputs = stackalloc double[2];
		Span<double> peeked = stackalloc double[1];
		foreach (var (x, lever) in Recording())
		{
			// Over the whole travel, from -1 to 1.
			simulator.SetAxis(Lever, lever * 2.0 - 1.0);
			simulator.Sweep([x], peeked);
			var coarse = peeked[0];
			simulator.Sweep([x], peeked, part: 1);
			simulator.Step(x, TimeSpan.Zero, outputs);
			Assert.Equal((outputs[0], outputs[1]), (coarse, peeked[0]));
		}
	}

	private AxisBinding Lever => _Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned };

	private FineAxisOptions WithLever() => NewOptions(hysteresis: 0.1) with { SwitchAxes = [Lever] };

	private void Frame(IFakesOutputRuntimeContext runtime, double x, double lever)
	{
		_Stick.SetAxisValue(Axis.X, x);
		_Stick.SetAxisValue(Axis.Slider1, lever);
		runtime.ProcessWithDefaultFrameTime();
	}

	/// <summary>Made-up input that is often close to the two borders: 0.1 of the value and 0.9 of the lever.</summary>
	private static IEnumerable<(double X, double Lever)> Recording()
	{
		var random = new Random(5);
		for (var frame = 0; frame < 2000; frame++)
		{
			var x = random.NextDouble() * 2.0 - 1.0;
			yield return (frame % 3 == 0 ? x : x * 0.13, frame % 5 == 0 ? random.NextDouble() : 0.78 + random.NextDouble() * 0.2);
		}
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
	public void Build_Rejects_SwitchThresholdOutsideUnitRange(double threshold)
	{
		var options = NewOptions() with { SwitchThreshold = threshold };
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
			public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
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

	/// <summary>Layers in which another route has one of the two outputs. The other half works alone there, and in every frame.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void TheInnerModifier_RunsOncePerFrame_AlsoWhileOnlyOneHalfWorks(bool isTracked)
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Slider1).AddButtons(2).Build();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).Build();
		var inner = new FrameCounter();
		var other = stick.BindAxis(Axis.Y);
		using var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = fakes.InputDevices, OutputDeviceFactory = fakes.OutputDeviceFactory, TimeSource = fakes.TimeSource,
			HostInput = fakes.HostInput, Layers = [new("noCoarse"), new("noFine")],
			Routes =
			[
				stick.BindAxis(Axis.X).RouteWithFineAxis(new()
				{
					CoarseAxis = output.BindAxis(Axis.X), FineAxis = output.BindAxis(Axis.Y), FineAxisScale = 1.0, Modifier = inner,
					SwitchAxes = [stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned }], SwitchThreshold = 0.5,
				}),
				other.RouteTo(output.BindAxis(Axis.X)).In(new Layer("noCoarse")), other.RouteTo(output.BindAxis(Axis.Y)).In(new Layer("noFine")),
				stick.BindButton(1).UseLayer("noCoarse"), stick.BindButton(2).UseLayer("noFine"),
			],
		});
		if (isTracked)
		{
			// Somebody watches, so the frames run through the other loop.
			((ITraceableRuntime)runtime).EnableTrace().Watch([0, 1]);
		}

		var frames = 0;
		// Odd numbers of frames, so that a half that is one behind would stay so.
		foreach (var (button, count) in new[] { (0, 3), (1, 5), (0, 3), (2, 5), (0, 3), (1, 1), (2, 1), (0, 1), (2, 3), (1, 3), (0, 2) })
		{
			stick.SetButtonState(1, button == 1);
			stick.SetButtonState(2, button == 2);
			for (var frame = 0; frame < count; frame++)
			{
				var isFine = frames % 4 < 2;
				var value = ++frames / 100.0;
				stick.SetAxisValue(Axis.X, value);
				stick.SetAxisValue(Axis.Slider1, isFine ? 1.0 : 0.0);
				fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(4));
				runtime.ProcessFrame();
				Assert.Equal(frames, inner.Runs);
				Assert.Equal(button == 1 || isFine ? 0.0 : value, output.GetAxisValue(Axis.X), 1e-9);
				Assert.Equal(button == 2 || !isFine ? 0.0 : value, output.GetAxisValue(Axis.Y), 1e-9);
			}
		}
	}

	/// <summary>Gives what comes in, and counts.</summary>
	private sealed class FrameCounter : IAxisModifier, IRuntimeAxisModifier
	{
		public int Runs { get; private set; }

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => this;

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
		{
			Runs += applyMode == ApplyMode.Update ? 1 : 0;
			return input;
		}
	}
}