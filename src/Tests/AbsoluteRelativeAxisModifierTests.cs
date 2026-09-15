namespace SharpSticks.Tests;

/// <summary>
/// Behavioral coverage for the absolute-axis-via-two-relatives feature
/// (`BindingExtensions.RouteAbsoluteRelative`). Each test drives the runtime
/// frame-by-frame with <see cref="Step"/>, which advances virtual time by
/// exactly one second per frame. The model rate is wall-clock based
/// (<c>step = pulse · (range / TimeToFull) · elapsedSeconds</c>), so with a
/// 1 s frame and range 1 a <c>TimeToFull</c> of <c>N</c> s advances the model
/// by <c>pulse / N</c> per frame — e.g. <c>TimeToFull = 4 s</c> ⇒ 0.25/frame.
/// <see cref="TimeSpan.Zero"/> freezes the model (used to isolate the
/// output pulse). <c>IncreaseRestPosition=DecreaseRestPosition=0.5</c> in most
/// tests so the signed-output mapping simplifies to <c>output == pulse</c>.
/// </summary>
public sealed class AbsoluteRelativeAxisModifierTests : IDisposable
{
	private const double Precision = 1e-9;
	private static readonly TimeSpan FrameDt = TimeSpan.FromSeconds(1);

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public AbsoluteRelativeAxisModifierTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).Build();
		_Output = _Fakes.AddOutputDevice()
			.AddAxis(Axis.Slider1)  // IncreaseAxis
			.AddAxis(Axis.Slider2)  // DecreaseAxis
			.Build();
	}

	public void Dispose() => _Fakes.Dispose();

	// One frame = advance virtual time by 1 s, then process. The wall-clock
	// model rate then sees a fixed 1 s elapsed every frame.
	private void Step(IFakesOutputRuntimeContext runtime)
	{
		runtime.ProcessFrame(FrameDt);
	}

	[Fact]
	public void AtRest_BothOutputsHoldRestPosition_WhenInputMatchesInitialValue()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.5));

		_Stick.SetAxisValue(Axis.X, 0.5);
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider2), Precision);
	}

	[Fact]
	public void PositiveError_PulsesIncreaseAxis_DecreaseHoldsRest()
	{
		using var runtime = BuildRuntime(
			MakeOptions(initial: 0.0) with { OutputRiseTime = TimeSpan.FromSeconds(1.0), Gain = 1.0 });

		// target=1, error=1 → desired pulse = error*Gain = 1, capped at MaxOutput=1.
		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider2), Precision);
	}

	[Fact]
	public void NegativeError_PulsesDecreaseAxis_IncreaseHoldsRest()
	{
		using var runtime = BuildRuntime(
			MakeOptions(initial: 1.0) with { OutputRiseTime = TimeSpan.FromSeconds(1.0), OutputFallTime = TimeSpan.FromSeconds(1.0), Gain = 1.0 });

		// target=0, error=-1 → Decrease pulses at magnitude 1.
		_Stick.SetAxisValue(Axis.X, 0.0);
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider2), Precision);
	}

	[Fact]
	public void Converges_ToTargetOverMultipleFrames_WhenInputStaysFixed()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			OutputFallTime = TimeSpan.FromSeconds(1.0),
			IncreaseTimeToFull = TimeSpan.FromSeconds(4.0),  // full range in 4 s → 0.25/frame at 1 s/frame
			Gain = 10.0,                  // saturate pulse to MaxOutput while error > 0.1
			ErrorTolerance = 1e-6,
		});

		_Stick.SetAxisValue(Axis.X, 1.0);  // target=1

		// While |error|*Gain >= MaxOutput, pulse stays at 1.0, step = 1*0.25 = 0.25.
		// Current: 0 → 0.25 → 0.5 → 0.75 → 1.0 across four frames.
		for (var i = 0; i < 4; i++)
		{
			Step(runtime);
			Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		}

		// Frame 5: Current at target → pulse drops to 0, output slews to rest immediately.
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void ZeroElapsedFrames_FreezeThePulseAndTheModel()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			OutputFallTime = TimeSpan.FromSeconds(1.0),
			IncreaseTimeToFull = TimeSpan.FromSeconds(4.0),
			Gain = 10.0,
			ErrorTolerance = 1e-6,
		});

		// Two frames of convergence: Current 0 → 0.25 → 0.5, pulse saturated.
		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		// Frames at the same instant integrate nothing: the pulse holds and the
		// model must not advance.
		runtime.ProcessFrame(TimeSpan.Zero);
		runtime.ProcessFrame(TimeSpan.Zero);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		// Convergence resumes exactly on schedule: two more real frames reach
		// the target (0.5 → 0.75 → 1.0), the fifth drops the pulse. Had the
		// zero-elapsed frames advanced the model, the drop would come earlier.
		Step(runtime);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void SourceInputRange_MapsLinearlyOntoTargetRange_AndClampsOutside()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			SourceInputMinimum = 0.2,
			SourceInputMaximum = 0.8,
			Minimum = 0.0,
			Maximum = 1.0,
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			OutputFallTime = TimeSpan.FromSeconds(1.0),
			IncreaseTimeToFull = TimeSpan.Zero,  // freeze Current so we inspect pulse alone
			Gain = 1.0,
		});

		// Source 0.5 → normalized 0.5 → target 0.5. error=0.5. pulse=0.5.
		_Stick.SetAxisValue(Axis.X, 0.5);
		Step(runtime);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Slider1), Precision);

		// Source 0.8 → top of source range → target=1. error=1. pulse=1.
		_Stick.SetAxisValue(Axis.X, 0.8);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		// Source 0.95 (above source max) → clamped to source max → target=1. pulse=1.
		_Stick.SetAxisValue(Axis.X, 0.95);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		// Source 0.1 (below source min) → clamped → target=0. Current still 0 → error=0.
		_Stick.SetAxisValue(Axis.X, 0.1);
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Theory]
	[InlineData(1.0, 0.3, 0.3)] // 0.3 * 1 = 0.3
	[InlineData(2.0, 0.3, 0.6)] // 0.3 * 2 = 0.6
	[InlineData(4.0, 0.3, 1.0)] // 0.3 * 4 = 1.2, capped at MaxOutput=1
	public void Gain_ScalesDesiredPulseByErrorMagnitude(double gain, double inputValue, double expectedPulse)
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			OutputFallTime = TimeSpan.FromSeconds(1.0),
			IncreaseTimeToFull = TimeSpan.Zero,  // freeze Current
			Gain = gain,
		});

		_Stick.SetAxisValue(Axis.X, inputValue);
		Step(runtime);
		Assert.Equal(expectedPulse, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void MaxOutput_CapsTheDesiredPulseMagnitude()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			IncreaseTimeToFull = TimeSpan.Zero,
			Gain = 10.0,
			MaxOutput = 0.3,
		});

		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(0.3, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void MinOutput_FloorsTheDesiredPulse_OnceNonZero()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			IncreaseTimeToFull = TimeSpan.Zero,
			Gain = 0.1,
			MinOutput = 0.2,
		});

		// Base pulse = 0.5 * 0.1 = 0.05; floored up to MinOutput=0.2.
		_Stick.SetAxisValue(Axis.X, 0.5);
		Step(runtime);
		Assert.Equal(0.2, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void ErrorTolerance_StopsPulsing_WhenWithinToleranceOfTarget()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.5) with
		{
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			OutputFallTime = TimeSpan.FromSeconds(1.0),
			Gain = 10.0,
			ErrorTolerance = 0.05,
		});

		// Input 0.52 → target=0.52, |error|=0.02 ≤ 0.05 → pulse=0.
		_Stick.SetAxisValue(Axis.X, 0.52);
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider2), Precision);
	}

	[Fact]
	public void OutputRiseTime_LimitsPulseRiseSpeed()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			OutputRiseTime = TimeSpan.FromSeconds(5.0),  // 0→1 over 5 s → 0.2/frame at 1 s/frame
			OutputFallTime = TimeSpan.FromSeconds(5.0),
			IncreaseTimeToFull = TimeSpan.Zero,  // freeze Current so desired stays saturated
			Gain = 10.0,
			Maximum = 10.0,      // keep error large
		});

		_Stick.SetAxisValue(Axis.X, 1.0);

		// Pulse magnitude ramps by 0.2 per frame toward saturated desired=1.0.
		Step(runtime);
		Assert.Equal(0.2, _Output.GetAxisValue(Axis.Slider1), Precision);

		Step(runtime);
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.Slider1), Precision);

		Step(runtime);
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void OutputFallTime_LimitsPulseFallSpeed_WhenDesiredDropsToZero()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			OutputFallTime = TimeSpan.FromSeconds(4.0),  // 1→0 over 4 s → 0.25/frame at 1 s/frame
			IncreaseTimeToFull = TimeSpan.Zero,
			Gain = 1.0,
		});

		// Frame 1: input=1 → desired=1 → pulse rises to 1 immediately.
		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		// Frame 2: input back to 0 → target=0 → error sign flips, Increase desired=0.
		// Slew 1 → 0 by 0.25 per frame.
		_Stick.SetAxisValue(Axis.X, 0.0);
		Step(runtime);
		Assert.Equal(0.75, _Output.GetAxisValue(Axis.Slider1), Precision);

		Step(runtime);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void IncreaseEdgeHoldTime_ForcesFullPulse_WhileInputPinnedAtTop()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			OutputRiseTime = TimeSpan.Zero,  // instant slew → output == desired pulse
			OutputFallTime = TimeSpan.Zero,
			IncreaseTimeToFull = TimeSpan.Zero,  // freeze the model
			Gain = 0.1,                          // normal pulse would be a tiny 0.1
			IncreaseEdgeHoldTime = TimeSpan.FromSeconds(2),
		});

		// Input pinned at top → full MaxOutput pulse forced for 2 s (frames 1-2),
		// then the dwell expires and the pulse falls back to the normal 0.1.
		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);  // held 0 → 1 s
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		Step(runtime);  // held 1 → 2 s
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		Step(runtime);  // held ≥ 2 s → dwell over → normal pulse |error|*Gain = 0.1
		Assert.Equal(0.1, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void EdgeHoldTimer_RestartsEachTimeInputReEntersTheEdge()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
			IncreaseTimeToFull = TimeSpan.Zero,
			Gain = 0.1,
			IncreaseEdgeHoldTime = TimeSpan.FromSeconds(2),
		});

		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);  // at top, held → 1 s, forced full
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		// Leave the top → timer resets to 0; target=0.5 with frozen model gives
		// normal pulse 0.5*0.1 = 0.05.
		_Stick.SetAxisValue(Axis.X, 0.5);
		Step(runtime);
		Assert.Equal(0.05, _Output.GetAxisValue(Axis.Slider1), Precision);

		// Re-enter the top → fresh 2 s dwell, full pulse again.
		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void DecreaseEdgeHoldTime_ForcesFullPulse_WhileInputPinnedAtBottom()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 1.0) with
		{
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
			IncreaseTimeToFull = TimeSpan.Zero,
			DecreaseTimeToFull = TimeSpan.Zero,  // freeze the model on the Decrease side
			Gain = 0.1,
			DecreaseEdgeHoldTime = TimeSpan.FromSeconds(2),
		});

		// Input pinned at bottom → full decrease pulse forced for 2 s, then 0.1.
		_Stick.SetAxisValue(Axis.X, 0.0);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider2), Precision);

		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider2), Precision);

		Step(runtime);
		Assert.Equal(0.1, _Output.GetAxisValue(Axis.Slider2), Precision);
	}

	[Fact]
	public void RestPosition_AffectsSignedOutputMapping()
	{
		// restPosition=0 ⇒ restSigned=-1, full pulse maps to +1.
		using var runtime = BuildRuntime(MakeOptions(initial: 0.5) with
		{
			IncreaseRestPosition = 0.0,
			DecreaseRestPosition = 0.0,
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			OutputFallTime = TimeSpan.FromSeconds(1.0),
			IncreaseTimeToFull = TimeSpan.Zero,
			Gain = 1.0,
		});

		// At rest: pulse=0 → output = -1 + 0*2 = -1 on both axes.
		_Stick.SetAxisValue(Axis.X, 0.5);
		Step(runtime);
		Assert.Equal(-1.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		Assert.Equal(-1.0, _Output.GetAxisValue(Axis.Slider2), Precision);

		// Half pulse: target=1, error=0.5, pulse=0.5. Out = -1 + 0.5*2 = 0.
		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		// Decrease side at rest still -1 (no pulse).
		Assert.Equal(-1.0, _Output.GetAxisValue(Axis.Slider2), Precision);
	}

	[Fact]
	public void Minimum_Maximum_ReorderIfReversed()
	{
		// Pass Minimum=1, Maximum=0 — implementation should swap them.
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			Minimum = 1.0,
			Maximum = 0.0,
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			IncreaseTimeToFull = TimeSpan.Zero,
			Gain = 1.0,
		});

		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		// Sorted: Min=0, Max=1. target=1, error=1, pulse=1.
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void InitialValue_IsClampedToTargetRange()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 5.0) with
		{
			Minimum = 0.0,
			Maximum = 1.0,
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			OutputFallTime = TimeSpan.FromSeconds(1.0),
			IncreaseTimeToFull = TimeSpan.Zero,
			Gain = 1.0,
		});

		// InitialValue 5 clamped to 1. Input 1 → target 1 → error 0 → pulse 0.
		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	// --- Same axis for Increase and Decrease: bidirectional mode. ---
	// One route on the shared axis; rest is center (0), increase pulses push
	// positive, decrease pulses negative.

	[Fact]
	public void SameAxis_AtRest_OutputsCenter()
	{
		using var runtime = BuildRuntime(MakeSameAxisOptions(initial: 0.5));

		_Stick.SetAxisValue(Axis.X, 0.5);
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void SameAxis_PositiveError_PulsesPositive()
	{
		using var runtime = BuildRuntime(
			MakeSameAxisOptions(initial: 0.0) with { OutputRiseTime = TimeSpan.FromSeconds(1.0), Gain = 1.0 });

		// target=1, error=+1 → increase pulse 1 → output +1.
		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void SameAxis_NegativeError_PulsesNegative()
	{
		using var runtime = BuildRuntime(
			MakeSameAxisOptions(initial: 1.0) with { OutputRiseTime = TimeSpan.FromSeconds(1.0), OutputFallTime = TimeSpan.FromSeconds(1.0), Gain = 1.0 });

		// target=0, error=-1 → decrease pulse 1 → output -1.
		_Stick.SetAxisValue(Axis.X, 0.0);
		Step(runtime);
		Assert.Equal(-1.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void SameAxis_ResponseCurve_InvertsVelocityForFeedForward()
	{
		using var runtime = BuildRuntime(MakeSameAxisOptions(initial: 0.0) with
		{
			Gain = 0.0,
			TargetVelocityFeedForward = 1.0,
			IncreaseTimeToFull = TimeSpan.FromSeconds(1.0),
			IncreaseResponseDeadzone = 0.20,
			IncreaseResponseExponent = 0.50,
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
			ErrorTolerance = 1e-9,
		});

		// Target velocity is 0.5 range/s. Inverting
		// velocity=((pulse-.2)/.8)^.5 gives pulse=.4.
		_Stick.SetAxisValue(Axis.X, 0.0);
		Step(runtime); // establish the previous target used for velocity
		_Stick.SetAxisValue(Axis.X, 0.5);
		Step(runtime);
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.Slider1), Precision);

		// The curved prediction advances by exactly 0.5, so it is settled.
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void SameAxis_ResponseDeadzone_DoesNotAdvanceInternalPosition()
	{
		using var runtime = BuildRuntime(MakeSameAxisOptions(initial: 0.0) with
		{
			Gain = 0.1,
			IncreaseTimeToFull = TimeSpan.FromSeconds(1.0),
			IncreaseResponseDeadzone = 0.20,
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
			ErrorTolerance = 1e-9,
		});

		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(0.1, _Output.GetAxisValue(Axis.Slider1), Precision);
		Step(runtime);
		Assert.Equal(0.1, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void SameAxis_DynamicResponse_PredictsCoastAfterPulseStops()
	{
		using var runtime = BuildRuntime(MakeSameAxisOptions(initial: 0.0) with
		{
			Gain = 10.0,
			IncreaseTimeToFull = TimeSpan.FromSeconds(1.0),
			DecreaseTimeToFull = TimeSpan.FromSeconds(1.0),
			IncreaseResponseTimeConstant = TimeSpan.FromSeconds(1.0),
			DecreaseResponseTimeConstant = TimeSpan.FromSeconds(1.0),
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
			ErrorTolerance = 1e-9,
		});

		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		// After one second the first-order model is at e^-1. Holding that
		// position stops the pulse, but its velocity continues to coast.
		_Stick.SetAxisValue(Axis.X, Math.Exp(-1.0));
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		Step(runtime);
		Assert.True(_Output.GetAxisValue(Axis.Slider1) < 0.0);
	}

	[Fact]
	public void SameAxis_ConvergesEachWay_AndReturnsToCenter()
	{
		using var runtime = BuildRuntime(MakeSameAxisOptions(initial: 0.0) with
		{
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			OutputFallTime = TimeSpan.FromSeconds(1.0),
			IncreaseTimeToFull = TimeSpan.FromSeconds(4.0),  // 0.25/frame at 1 s/frame
			DecreaseTimeToFull = TimeSpan.FromSeconds(4.0),
			Gain = 10.0,
			ErrorTolerance = 1e-6,
		});

		// Up: while error > 0, output pulses +1; Current 0 → 1 in 0.25 steps.
		_Stick.SetAxisValue(Axis.X, 1.0);
		for (var i = 0; i < 4; i++)
		{
			Step(runtime);
			Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		}

		// Converged → back to center.
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		// Down: error flips negative, output pulses -1; Current 1 → 0.
		_Stick.SetAxisValue(Axis.X, 0.0);
		for (var i = 0; i < 4; i++)
		{
			Step(runtime);
			Assert.Equal(-1.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		}

		// Converged again → center.
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void SameAxis_DirectionFlip_OutputIsNetOfDecayingOppositePulse()
	{
		// Freeze Current (infinite seconds-to-full) to isolate the pulse
		// dynamics. Slow fall rate so the increase pulse is still decaying when
		// the decrease pulse rises — the output must be the net of the two.
		using var runtime = BuildRuntime(MakeSameAxisOptions(initial: 0.5) with
		{
			OutputRiseTime = TimeSpan.FromSeconds(1.0),
			OutputFallTime = TimeSpan.FromSeconds(2.5),  // 1→0 over 2.5 s → 0.4/frame at 1 s/frame
			IncreaseTimeToFull = TimeSpan.Zero,
			DecreaseTimeToFull = TimeSpan.Zero,
			Gain = 10.0,
		});

		// error=+0.5 → increase pulse saturates at 1.
		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		// Flip: error=-0.5 → decrease rises to 1 immediately, increase decays
		// by 0.4 per frame. Net: 0.6-1, 0.2-1, 0-1.
		_Stick.SetAxisValue(Axis.X, 0.0);
		Step(runtime);
		Assert.Equal(-0.4, _Output.GetAxisValue(Axis.Slider1), Precision);

		Step(runtime);
		Assert.Equal(-0.8, _Output.GetAxisValue(Axis.Slider1), Precision);

		Step(runtime);
		Assert.Equal(-1.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void SameAxis_TargetPositionSmoothing_DelaysPathButPreservesFinalTarget()
	{
		_Stick.SetAxisValue(Axis.X, 0.0);
		using var runtime = BuildRuntime(MakeSameAxisOptions(initial: 0.0) with
		{
			Gain = 1.0,
			TargetPositionSmoothingTimeConstant = TimeSpan.FromSeconds(2),
			IncreaseTimeToFull = TimeSpan.Zero,
			DecreaseTimeToFull = TimeSpan.Zero,
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
		});
		Step(runtime);

		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(1.0 - Math.Exp(-0.5), _Output.GetAxisValue(Axis.Slider1), Precision);

		for (var i = 0; i < 40; i++) Step(runtime);
		Assert.InRange(_Output.GetAxisValue(Axis.Slider1), 0.999999, 1.0);
	}

	[Fact]
	public void SameAxis_TargetVelocitySmoothing_RemovesQuantizedDerivativeSpike()
	{
		_Stick.SetAxisValue(Axis.X, 0.5);
		using var runtime = BuildRuntime(MakeSameAxisOptions(initial: 0.5) with
		{
			Gain = 0.0,
			TargetVelocityFeedForward = 1.0,
			TargetVelocitySmoothingTimeConstant = TimeSpan.FromMilliseconds(20),
			TargetVelocityDeadband = 0.005,
			MinOutput = 0.07,
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
		});
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(2));

		// A one-percent device step in one 2 ms frame has a raw derivative of
		// 5/s, which would clamp to a full pulse. The filtered derivative starts
		// near 0.476/s and spreads the command over subsequent frames instead.
		_Stick.SetAxisValue(Axis.X, 0.51);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(2));
		Assert.InRange(_Output.GetAxisValue(Axis.Slider1), 0.45, 0.50);

		runtime.ProcessFrame(TimeSpan.FromMilliseconds(2));
		Assert.InRange(_Output.GetAxisValue(Axis.Slider1), 0.40, 0.46);

		// Once the quantized source is stationary, the residual derivative falls
		// through the velocity deadband and must not be promoted to MinOutput.
		for (var i = 0; i < 100; i++)
			runtime.ProcessFrame(TimeSpan.FromMilliseconds(2));
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void SameAxis_Suppression_DoesNotCorrectOppositeLastSourceDirectionUntilSourceReverses()
	{
		_Stick.SetAxisValue(Axis.X, 0.4);
		using var runtime = BuildRuntime(MakeSameAxisOptions(initial: 0.8) with
		{
			SuppressOpposingPulseUntilSourceReverses = true,
			IncreaseTimeToFull = TimeSpan.Zero,
			DecreaseTimeToFull = TimeSpan.Zero,
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
			Gain = 10.0,
		});
		Step(runtime);

		_Stick.SetAxisValue(Axis.X, 0.6);
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		// Stopping retains the last source direction and cannot bounce backward.
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		// An actual source reversal authorizes the decrease command.
		_Stick.SetAxisValue(Axis.X, 0.3);
		Step(runtime);
		Assert.Equal(-1.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void SeparateAxes_ResponseCurve_InvertsVelocityForFeedForward()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			Gain = 0.0,
			TargetVelocityFeedForward = 1.0,
			IncreaseTimeToFull = TimeSpan.FromSeconds(1.0),
			IncreaseResponseDeadzone = 0.20,
			IncreaseResponseExponent = 0.50,
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
			ErrorTolerance = 1e-9,
		});

		_Stick.SetAxisValue(Axis.X, 0.0);
		Step(runtime);
		_Stick.SetAxisValue(Axis.X, 0.5);
		Step(runtime);
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.Slider1), Precision);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider2), Precision);

		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider2), Precision);
	}

	[Fact]
	public void SeparateAxes_DynamicResponse_PredictsCoastAfterPulseStops()
	{
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			Gain = 10.0,
			IncreaseTimeToFull = TimeSpan.FromSeconds(1.0),
			DecreaseTimeToFull = TimeSpan.FromSeconds(1.0),
			IncreaseResponseTimeConstant = TimeSpan.FromSeconds(1.0),
			DecreaseResponseTimeConstant = TimeSpan.FromSeconds(1.0),
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
			ErrorTolerance = 1e-9,
		});

		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider1), Precision);

		_Stick.SetAxisValue(Axis.X, Math.Exp(-1.0));
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider2), Precision);
		Step(runtime);
		Assert.True(_Output.GetAxisValue(Axis.Slider2) > 0.0);
	}

	[Fact]
	public void SeparateAxes_TargetPositionSmoothing_DelaysPathButPreservesFinalTarget()
	{
		_Stick.SetAxisValue(Axis.X, 0.0);
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			Gain = 1.0,
			TargetPositionSmoothingTimeConstant = TimeSpan.FromSeconds(2),
			IncreaseTimeToFull = TimeSpan.Zero,
			DecreaseTimeToFull = TimeSpan.Zero,
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
		});
		Step(runtime);

		_Stick.SetAxisValue(Axis.X, 1.0);
		Step(runtime);
		Assert.Equal(1.0 - Math.Exp(-0.5), _Output.GetAxisValue(Axis.Slider1), Precision);

		for (var i = 0; i < 40; i++) Step(runtime);
		Assert.InRange(_Output.GetAxisValue(Axis.Slider1), 0.999999, 1.0);
	}

	[Fact]
	public void SeparateAxes_TargetVelocitySmoothing_RemovesQuantizedDerivativeSpike()
	{
		_Stick.SetAxisValue(Axis.X, 0.5);
		using var runtime = BuildRuntime(MakeOptions(initial: 0.5) with
		{
			Gain = 0.0,
			TargetVelocityFeedForward = 1.0,
			TargetVelocitySmoothingTimeConstant = TimeSpan.FromMilliseconds(20),
			TargetVelocityDeadband = 0.005,
			MinOutput = 0.07,
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
		});
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(2));

		_Stick.SetAxisValue(Axis.X, 0.51);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(2));
		Assert.InRange(_Output.GetAxisValue(Axis.Slider1), 0.45, 0.50);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider2), Precision);

		for (var i = 0; i < 100; i++)
			runtime.ProcessFrame(TimeSpan.FromMilliseconds(2));
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider2), Precision);
	}

	[Fact]
	public void SeparateAxes_Suppression_DoesNotCorrectOppositeLastSourceDirectionUntilSourceReverses()
	{
		_Stick.SetAxisValue(Axis.X, 0.4);
		using var runtime = BuildRuntime(MakeOptions(initial: 0.8) with
		{
			SuppressOpposingPulseUntilSourceReverses = true,
			IncreaseTimeToFull = TimeSpan.Zero,
			DecreaseTimeToFull = TimeSpan.Zero,
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
			Gain = 10.0,
		});
		Step(runtime);

		_Stick.SetAxisValue(Axis.X, 0.6);
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider2), Precision);
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider2), Precision);

		_Stick.SetAxisValue(Axis.X, 0.3);
		Step(runtime);
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Slider2), Precision);
	}

	[Fact]
	public void SeparateAxes_ResetWhileInputAtMinimum_SnapsModelToMinimumWhenInputIsReleased()
	{
		// Slow model (10 s full travel): without the reset, one released frame
		// would only bring the estimate from 0.8 to 0.7, and re-engaging at 0.5
		// would then call for a *decrease*. With the reset the consumer's zoom
		// is known to be back at minimum, so re-engaging drives an increase of
		// error*Gain = 0.5.
		_Stick.SetAxisValue(Axis.X, 0.8);
		using var runtime = BuildRuntime(MakeOptions(initial: 0.8) with
		{
			ResetWhileInputAtMinimum = true,
			Gain = 1.0,
			IncreaseTimeToFull = TimeSpan.FromSeconds(10),
			DecreaseTimeToFull = TimeSpan.FromSeconds(10),
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
		});
		Step(runtime);

		_Stick.SetAxisValue(Axis.X, 0.0);
		Step(runtime);
		_Stick.SetAxisValue(Axis.X, 0.5);
		Step(runtime);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Slider1), Precision);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider2), Precision);
	}

	[Fact]
	public void SeparateAxes_ResumeDelayAfterMinimum_KeepsModelAtMinimumWhilePulsing()
	{
		// TimeToFull 1 s and a 1 s frame: after re-engaging at 0.5 the model
		// would normally credit the full 0.5 pulse and arrive in one frame. With
		// a 1.5 s resume delay the first frame's pulse is emitted but not
		// credited, so the second frame still pulses at error*Gain = 0.5.
		_Stick.SetAxisValue(Axis.X, 0.0);
		using var runtime = BuildRuntime(MakeOptions(initial: 0.0) with
		{
			ResetWhileInputAtMinimum = true,
			ResumeDelayAfterMinimum = TimeSpan.FromSeconds(1.5),
			Gain = 1.0,
			OutputRiseTime = TimeSpan.Zero,
			OutputFallTime = TimeSpan.Zero,
		});
		Step(runtime);

		_Stick.SetAxisValue(Axis.X, 0.5);
		Step(runtime);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Slider1), Precision);
		Step(runtime);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Slider1), Precision);
		// Hold expired after 1.5 s: this frame's pulse was credited (0.5 of travel), target reached.
		Step(runtime);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Slider1), Precision);
	}

	[Fact]
	public void SeparateAxes_AdvancedOptions_MatchBidirectionalNetOutputFrameByFrame()
	{
		// Every advanced option enabled at once. The two-axis route must emit the
		// same net command (ZoomIn - ZoomOut) that the single bidirectional axis
		// emits, and both models must therefore stay in lock-step.
		var options = MakeOptions(initial: 0.2) with
		{
			Gain = 6.0,
			TargetVelocityFeedForward = 1.0,
			TargetVelocitySmoothingTimeConstant = TimeSpan.FromMilliseconds(15),
			TargetVelocityDeadband = 0.005,
			TargetPositionSmoothingTimeConstant = TimeSpan.FromMilliseconds(30),
			SuppressOpposingPulseUntilSourceReverses = true,
			DirectionReversalBoostTime = TimeSpan.FromMilliseconds(20),
			IncreaseResponseDeadzone = 0.04,
			DecreaseResponseDeadzone = 0.05,
			IncreaseResponseExponent = 0.9,
			DecreaseResponseExponent = 0.85,
			IncreaseResponseTimeConstant = TimeSpan.FromMilliseconds(80),
			DecreaseResponseTimeConstant = TimeSpan.FromMilliseconds(120),
			MinOutput = 0.07,
			ErrorTolerance = 0.003,
			OutputRiseTime = TimeSpan.FromMilliseconds(8),
			OutputFallTime = TimeSpan.FromMilliseconds(12),
			IncreaseTimeToFull = TimeSpan.FromMilliseconds(500),
			DecreaseTimeToFull = TimeSpan.FromMilliseconds(400),
			IncreaseEdgeHoldTime = TimeSpan.FromMilliseconds(300),
			DecreaseEdgeHoldTime = TimeSpan.FromMilliseconds(300),
		};
		_Stick.SetAxisValue(Axis.X, 0.2);
		using var dual = BuildRuntime(options);

		using var bidiFakes = new FakeDeviceManager();
		var bidiStick = bidiFakes.AddInputDevice("BidiStick").AddAxis(Axis.X).Build();
		var bidiOutput = bidiFakes.AddOutputDevice().AddAxis(Axis.Slider1).Build();
		bidiStick.SetAxisValue(Axis.X, 0.2);
		using var bidi = FakesRuntime.Build(new()
		{
			Name = "bidi",
			ConnectedDevices = bidiFakes.InputDevices,
			OutputDeviceFactory = bidiFakes.OutputDeviceFactory,
			Routes =
			[
				bidiStick.BindAxis(Axis.X).RouteAbsoluteRelative(options with
				{
					IncreaseAxis = bidiOutput.BindAxis(Axis.Slider1),
					DecreaseAxis = bidiOutput.BindAxis(Axis.Slider1),
				}),
			],
		});

		var dt = TimeSpan.FromMilliseconds(2);
		var sawIncrease = false;
		var sawDecrease = false;
		for (var frame = 0; frame < 3000; frame++)
		{
			// Slow pull, hold, fast reversal to the bottom rail, hold, ramp to the top rail, hold.
			var seconds = frame * 0.002;
			var input = seconds switch
			{
				< 1.5 => 0.2 + 0.4 * (seconds / 1.5),
				< 2.0 => 0.6,
				< 2.3 => 0.6 - 0.6 * ((seconds - 2.0) / 0.3),
				< 3.0 => 0.0,
				< 5.0 => (seconds - 3.0) / 2.0,
				_ => 1.0,
			};
			_Stick.SetAxisValue(Axis.X, input);
			bidiStick.SetAxisValue(Axis.X, input);
			dual.ProcessFrame(dt);
			bidi.ProcessFrame(dt);

			var increase = _Output.GetAxisValue(Axis.Slider1);
			var decrease = _Output.GetAxisValue(Axis.Slider2);
			sawIncrease |= increase > 0.5;
			sawDecrease |= decrease > 0.5;
			Assert.Equal(bidiOutput.GetAxisValue(Axis.Slider1), increase - decrease, Precision);
		}

		Assert.True(sawIncrease, "the ZoomIn axis never pulsed strongly");
		Assert.True(sawDecrease, "the ZoomOut axis never pulsed strongly");
	}

	private AbsoluteRelativeAxisOptions MakeOptions(double initial) => new()
	{
		IncreaseAxis = _Output.BindAxis(Axis.Slider1),
		DecreaseAxis = _Output.BindAxis(Axis.Slider2),
		InitialValue = initial,
		Minimum = 0.0,
		Maximum = 1.0,
		SourceInputMinimum = 0.0,
		SourceInputMaximum = 1.0,
		IncreaseRestPosition = 0.5,
		DecreaseRestPosition = 0.5,
	};

	private AbsoluteRelativeAxisOptions MakeSameAxisOptions(double initial) =>
		MakeOptions(initial) with
		{
			IncreaseAxis = _Output.BindAxis(Axis.Slider1),
			DecreaseAxis = _Output.BindAxis(Axis.Slider1),
		};

	private IFakesOutputRuntimeContext BuildRuntime(AbsoluteRelativeAxisOptions options)
	{
		var routes = _Stick.BindAxis(Axis.X).RouteAbsoluteRelative(options);
		return FakesRuntime.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			Routes = [routes],
		});
	}
}
