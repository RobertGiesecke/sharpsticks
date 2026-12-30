namespace SharpSticks.Tests;

/// <summary>
/// Captures the desired behavior of <see cref="BlendedAxisCurve.Stateful"/>:
/// engaging the modifier holds the current output, moving the input while
/// engaged drifts the output through the precision curve only, and slowly
/// releasing the modifier fades the latched offset back toward the normal
/// curve (i.e. toward the rest position of the output axis when the input
/// itself is at rest).
/// </summary>
public sealed class BlendedAxisCurveTests : IDisposable
{
	private const double Precision = 1e-9;

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public BlendedAxisCurveTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick")
			.AddAxis(Axis.X)
			.AddAxis(Axis.Slider1)
			.Build();

		_Output = _Fakes.AddOutputDevice()
			.AddAxis(Axis.X)
			.Build();
	}

	public void Dispose() => _Fakes.Dispose();

	/// <summary>A device that only one of the two curves reads has to be opened too.</summary>
	[Fact]
	public void DevicesOfItsCurves_AreAmongThoseItReads()
	{
		static WhenButtonPressedAxisModifier Held(int deviceId) => new()
		{
			Buttons = [new ButtonBinding(deviceId, 1)], WhenPressed = new AxisCurve(), WhenNotPressed = null,
		};
		var devices = new List<int>();
		new BlendedAxisCurve { NormalCurve = Held(5), PrecisionCurve = Held(6), ModifierAxes = [new AxisBinding(7, Axis.X, AxisMode.Signed)] }.FillDevices(devices);
		Assert.Equal([5, 6, 7], devices.Order());
	}

	[Fact]
	public void Stateful_OutputMatchesNormalCurve_WhenModifierAtRest()
	{
		using var runtime = BuildRuntime(NewModifier());

		_Stick.SetAxisValue(Axis.X, 0.3);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.3, _Output.GetAxisValue(Axis.X), Precision);

		_Stick.SetAxisValue(Axis.X, -0.7);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(-0.7, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_HoldsValueOnEngage_WhenInputIsSteady()
	{
		using var runtime = BuildRuntime(NewModifier());

		// Modifier at rest, input at 0.8 → identity curve.
		_Stick.SetAxisValue(Axis.X, 0.8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), Precision);

		// Fully engage the modifier with input unchanged.
		// Output MUST stay at 0.8 — only future input changes should
		// move through the precision curve.
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_IntegratesPrecisionCurveDelta_WhenFullyEngaged()
	{
		using var runtime = BuildRuntime(NewModifier());

		// Seed: input 0.8, fully engaged → latched at 0.8.
		_Stick.SetAxisValue(Axis.X, 0.8);
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), Precision);

		// Move input to 0.6 while engaged.
		// delta = precision(0.6) - precision(0.8) = 0.3 - 0.4 = -0.1
		// new output = 0.8 + (-0.1) = 0.7
		_Stick.SetAxisValue(Axis.X, 0.6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), Precision);

		// And again: 0.6 → 0.4.
		// delta = precision(0.4) - precision(0.6) = 0.2 - 0.3 = -0.1
		// new output = 0.7 + (-0.1) = 0.6
		_Stick.SetAxisValue(Axis.X, 0.4);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_OffsetFadesProportionallyToFactorT_OnSlowRelease()
	{
		// This is the property the button modifier doesn't have: as the
		// modifier axis is gradually released, the latched offset (the
		// gap between output and the normal curve) shrinks proportionally,
		// landing exactly on the normal curve at full rest.
		using var runtime = BuildRuntime(NewModifier());

		// Seed at 0.8, engage, drift to 0.6 → latched _LastOutput = 0.7.
		_Stick.SetAxisValue(Axis.X, 0.8);
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.X, 0.6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), Precision);

		// Now slowly release. Input held steady at 0.6 — only the modifier
		// axis moves, so the latched value doesn't drift; the visible
		// output blends between the normal curve (0.6) and the latched
		// value (0.7) by factorT.
		_Stick.SetAxisValue(Axis.Slider1, 0.75);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.675, _Output.GetAxisValue(Axis.X), Precision);

		_Stick.SetAxisValue(Axis.Slider1, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.65, _Output.GetAxisValue(Axis.X), Precision);

		_Stick.SetAxisValue(Axis.Slider1, 0.25);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.625, _Output.GetAxisValue(Axis.X), Precision);

		// Full release → fully on the normal curve.
		_Stick.SetAxisValue(Axis.Slider1, 0.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_ResetsStateOnReturnToRest_AndReSeedsFromCurrentNormal()
	{
		using var runtime = BuildRuntime(NewModifier());

		// Engage at 0.8, drift to 0.6 → latched 0.7.
		_Stick.SetAxisValue(Axis.X, 0.8);
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.X, 0.6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), Precision);

		// Release fully — back to normal curve, state cleared.
		_Stick.SetAxisValue(Axis.Slider1, 0.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), Precision);

		// Move input while at rest — pure normal curve.
		_Stick.SetAxisValue(Axis.X, 0.4);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), Precision);

		// Re-engage. The previous latched 0.7 must not resurface — the
		// new seed is the current normal-curve output (0.4).
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_ClampsOutputAtAxisLimits_AndBleedsExcessFromLatchedValue()
	{
		// Use an amplifying precision curve (Max=2) so the latched value
		// can be driven past ±1, exercising the back-solve.
		using var runtime = BuildRuntime(NewModifier(normalMax: 1.0, precisionMax: 2.0));

		_Stick.SetAxisValue(Axis.X, 0.5);
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X), Precision);

		// Drift input upward: 0.5 → 0.8.
		// delta = precision(0.8) - precision(0.5) = 1.6 - 1.0 = 0.6
		// latched = 0.5 + 0.6 = 1.1
		// output = lerp(normal(0.8)=0.8, 1.1, factorT=1) = 1.1 → clamped to 1.0
		// _LastOutput back-solved to (1.0 - 0.8*0) / 1 = 1.0.
		_Stick.SetAxisValue(Axis.X, 0.8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.X), Precision);

		// Now reverse: 0.8 → 0.5.
		// delta = precision(0.5) - precision(0.8) = 1.0 - 1.6 = -0.6
		// latched = 1.0 + (-0.6) = 0.4
		// output = 0.4. No wind-up: the reversal moves immediately, NOT
		// after un-doing 1.1 - 1.0 = 0.1 of imaginary drift.
		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_HandlesNegativeInputs_Symmetrically()
	{
		using var runtime = BuildRuntime(NewModifier());

		_Stick.SetAxisValue(Axis.X, -0.8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(-0.8, _Output.GetAxisValue(Axis.X), Precision);

		// Engage with input held → output stays at -0.8.
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(-0.8, _Output.GetAxisValue(Axis.X), Precision);

		// Move input toward zero: -0.8 → -0.6.
		// delta = precision(-0.6) - precision(-0.8) = -0.3 - -0.4 = 0.1
		// latched = -0.8 + 0.1 = -0.7
		_Stick.SetAxisValue(Axis.X, -0.6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(-0.7, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_IntegratesCleanlyAcrossZero()
	{
		using var runtime = BuildRuntime(NewModifier());

		// Engage at +0.5 → latched 0.5.
		_Stick.SetAxisValue(Axis.X, 0.5);
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X), Precision);

		// Pull input across zero: +0.5 → -0.5.
		// delta = precision(-0.5) - precision(0.5) = -0.25 - 0.25 = -0.5
		// latched = 0.5 + -0.5 = 0.0
		_Stick.SetAxisValue(Axis.X, -0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), Precision);

		// Continue past: -0.5 → -1.0.
		// delta = precision(-1.0) - precision(-0.5) = -0.5 - -0.25 = -0.25
		// latched = 0.0 + -0.25 = -0.25
		_Stick.SetAxisValue(Axis.X, -1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(-0.25, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_HonorsCustomRestThreshold()
	{
		// Threshold of 0.1: any factorT ≤ 0.1 is considered "at rest" and
		// snaps back to the normal curve, dropping latched state.
		using var runtime = BuildRuntime(NewModifier() with { RestThreshold = 0.1 });

		// Build a latched offset.
		_Stick.SetAxisValue(Axis.X, 0.8);
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.X, 0.6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), Precision);

		// Above threshold: lerp still active.
		// output = lerp(normal(0.6)=0.6, latched=0.7, factorT=0.2) = 0.62
		_Stick.SetAxisValue(Axis.Slider1, 0.2);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.62, _Output.GetAxisValue(Axis.X), Precision);

		// At-threshold counts as "at rest" (`<=`) → snap to normal.
		_Stick.SetAxisValue(Axis.Slider1, 0.1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), Precision);

		// Below threshold stays at normal.
		_Stick.SetAxisValue(Axis.Slider1, 0.05);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), Precision);

		// Re-engage above threshold → fresh seed from current normal (0.6),
		// not the stale 0.7.
		_Stick.SetAxisValue(Axis.Slider1, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_RespectsAsymmetricFactorLowFactorHigh()
	{
		// FactorLow=0.2, FactorHigh=0.8 ⇒ engaged blend lives in [0.2, 0.8],
		// scaled by factorT. The output lerp still uses raw factorT, so
		// modifier-at-rest still pulls output to the normal curve.
		using var runtime = BuildRuntime(
			NewModifier() with { FactorLow = 0.2, FactorHigh = 0.8 });

		// Engage halfway, input at 0.8.
		// First stateful frame: seed latched = normal(0.8) = 0.8.
		// output = lerp(0.8, 0.8, factorT=0.5) = 0.8.
		_Stick.SetAxisValue(Axis.X, 0.8);
		_Stick.SetAxisValue(Axis.Slider1, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), Precision);

		// Drift input to 0.6, factorT still 0.5 → blend = 0.5.
		// blended_at_new  = 0.6*0.5 + 0.3*0.5 = 0.45
		// blended_at_last = 0.8*0.5 + 0.4*0.5 = 0.6
		// delta = -0.15. latched = 0.8 - 0.15 = 0.65.
		// The output IS the latched value — partial engagement doesn't mix
		// the normal curve back in; only a factorT drop fades toward it.
		_Stick.SetAxisValue(Axis.X, 0.6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.65, _Output.GetAxisValue(Axis.X), Precision);

		// Fully engage. Input steady, so latched stays at 0.65.
		// output = lerp(0.6, 0.65, factorT=1.0) = 0.65.
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.65, _Output.GetAxisValue(Axis.X), Precision);

		// Release fully → normal curve (state reset), even though
		// FactorLow=0.2 would otherwise leave a non-zero blend.
		_Stick.SetAxisValue(Axis.Slider1, 0.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_ReleaseFadeIsOneWay_ReEngagingDoesNotRestoreFadedOffset()
	{
		// A springless axis drifts while engaged, opening a gap between the
		// latched output and the normal curve. Releasing fades the gap out —
		// and re-pulling the lever must NOT re-apply it: with the input
		// steady, the output holds no matter how the lever moves.
		using var runtime = BuildRuntime(NewModifier());

		// Engage at 0.8, drift to 0.6 → latched 0.7 (gap of +0.1 vs normal).
		_Stick.SetAxisValue(Axis.X, 0.8);
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.X, 0.6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), Precision);

		// Half release: gap fades by the factorT drop → 0.6 + 0.1·0.5 = 0.65.
		_Stick.SetAxisValue(Axis.Slider1, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.65, _Output.GetAxisValue(Axis.X), Precision);

		// Re-pull to full: the faded offset stays faded — output holds 0.65
		// (previously the lerp swept it back out to the stale 0.7).
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.65, _Output.GetAxisValue(Axis.X), Precision);

		// Deeper release fades the remaining gap: 0.6 + 0.05·0.25 = 0.6125.
		_Stick.SetAxisValue(Axis.Slider1, 0.25);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6125, _Output.GetAxisValue(Axis.X), Precision);

		// Full rest → normal curve, state cleared.
		_Stick.SetAxisValue(Axis.Slider1, 0.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void NonStateful_AlwaysReturnsBlendedCurveAtCurrentInput()
	{
		// Sanity check that disabling Stateful keeps the legacy lerp-blend
		// behavior: no latching, transitions jump as before.
		using var runtime = BuildRuntime(NewModifier(stateful: false));

		_Stick.SetAxisValue(Axis.X, 0.8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), Precision);

		// Half-engaged → blend = 0.5, blended(0.8) = 0.8*0.5 + 0.4*0.5 = 0.6.
		_Stick.SetAxisValue(Axis.Slider1, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), Precision);

		// Fully engaged → blend = 1.0, output = precision(0.8) = 0.4.
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_OffsetDecay_RelaxesTheHeldOutputOntoTheBlendedCurve()
	{
		// Precision curve at 50 %: engaging with the input held at 0.8 latches 0.8
		// while the blended curve says 0.4. With a 0.5 s decay the 0.4 offset shrinks
		// by exp(-t / 0.5); frames are 10 ms.
		var decay = TimeSpan.FromMilliseconds(500);
		using var runtime = BuildRuntime(NewModifier() with { OffsetDecayTime = decay });

		_Stick.SetAxisValue(Axis.X, 0.8);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), Precision);

		var frames = 0;
		for (; frames < 50; frames++)
		{
			runtime.ProcessWithDefaultFrameTime();
		}

		var expected = 0.4 + 0.4 * Math.Exp(-frames * DefaultFrameTime.TotalSeconds / decay.TotalSeconds);
		Assert.Equal(expected, _Output.GetAxisValue(Axis.X), 1e-9);

		// After many time constants the output is the blended curve; centering the
		// input then centers the output instead of leaving a residual.
		for (var i = 0; i < 500; i++)
		{
			runtime.ProcessWithDefaultFrameTime();
		}

		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 1e-4);
		_Stick.SetAxisValue(Axis.X, 0.0);
		for (var i = 0; i < 500; i++)
		{
			runtime.ProcessWithDefaultFrameTime();
		}

		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 1e-6);
	}

	[Fact]
	public void Stateful_TopEndFade_FadesTheOffsetOut_BetweenFadeStartAndFadeEnd()
	{
		// Identity normal curve, 50 % precision curve, input held at 0.8: the held
		// output is 0.8; between 0.9 and 0.99 the offset above the mixed curve fades
		// out, after which the output is the mixed curve alone.
		using var runtime = BuildRuntime(NewModifier() with { OffsetFadeStart = 0.9, OffsetFadeEnd = 0.99 });
		static double Blended(double t) => 0.8 * (1.0 - t) + 0.4 * t;

		_Stick.SetAxisValue(Axis.X, 0.8);
		runtime.ProcessWithDefaultFrameTime();

		// Below the fade start the full position is held.
		_Stick.SetAxisValue(Axis.Slider1, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), Precision);
		_Stick.SetAxisValue(Axis.Slider1, 0.9);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), Precision);

		// Halfway through the fade zone half of the offset above the mix is left.
		_Stick.SetAxisValue(Axis.Slider1, 0.945);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(Blended(0.945) + 0.5 * (0.8 - Blended(0.945)), _Output.GetAxisValue(Axis.X), Precision);

		// From the fade end on there is no offset: the mixed curve applies directly.
		_Stick.SetAxisValue(Axis.Slider1, 0.99);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(Blended(0.99), _Output.GetAxisValue(Axis.X), Precision);
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), Precision);

		// No change tracking without an offset: centering the input centers the output.
		_Stick.SetAxisValue(Axis.X, 0.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_TopEndFade_AppliesImmediately_WhenEngagingStraightIntoTheFadeZone()
	{
		using var runtime = BuildRuntime(NewModifier() with { OffsetFadeStart = 0.9, OffsetFadeEnd = 0.99 });

		_Stick.SetAxisValue(Axis.X, 0.8);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void Stateful_At98PercentLever_AllowsTinyControllableInput()
	{
		// The whole point of the precision curve at high zoom: at 98 % lever a
		// stick nudge must produce a tiny, controllable output change (precision
		// scale, ~1 % full travel), not the coarse normal-curve response, and the
		// ship must hold still when the stick does. Curves and fade mirror
		// examples/InTheBlack-zoom-hack.cs; lever smoothing mirrors the profile.
		static double N(double x) => Math.Sign(x) * Math.Pow(Math.Abs(x), 1.8);
		static double P(double x) => 0.01 * Math.Sign(x) * Math.Pow(Math.Abs(x), 1.5);
		static double MixAt(double t, double x) => N(x) * (1.0 - t) + P(x) * t;

		var lever = _Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned };
		var modifier = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0, Exponent = 1.8 },
			PrecisionCurve = new AxisCurve { Max = 0.01, Exponent = 1.5 },
			ModifierAxes = [lever],
			Stateful = true,
			OffsetFadeStart = 0.9,
			OffsetFadeEnd = 0.99,
			LeverSmoothingTimeConstant = TimeSpan.FromMilliseconds(50),
		};
		using var runtime = BuildRuntime(modifier);

		// Rest with a modest stick deflection → the normal curve.
		_Stick.SetAxisValue(Axis.X, 0.30);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(N(0.30), _Output.GetAxisValue(Axis.X), Precision);

		// Engage to 50 % and let the smoothed lever settle: the output holds where
		// it was (engaging never moves it), no matter how many frames pass.
		_Stick.SetAxisValue(Axis.Slider1, 0.50);
		for (var i = 0; i < 200; i++)
		{
			runtime.ProcessWithDefaultFrameTime();
		}

		Assert.Equal(N(0.30), _Output.GetAxisValue(Axis.X), Precision);

		// Zoom on in to 98 % and settle. The top-end fade has bled most of the
		// held offset away by here.
		_Stick.SetAxisValue(Axis.Slider1, 0.98);
		for (var i = 0; i < 400; i++)
		{
			runtime.ProcessWithDefaultFrameTime();
		}

		var before = _Output.GetAxisValue(Axis.X);

		// A 1 % stick nudge at a steady 98 % lever moves the output only through
		// the mixed curve (the offset is untouched while the lever is steady), so
		// the change is precision-scale small — the fine control the zoom needs.
		_Stick.SetAxisValue(Axis.X, 0.31);
		runtime.ProcessWithDefaultFrameTime();
		var tinyStep = _Output.GetAxisValue(Axis.X) - before;
		Assert.Equal(MixAt(0.98, 0.31) - MixAt(0.98, 0.30), tinyStep, Precision);
		Assert.True(tinyStep > 0.0, $"nudge should register: {tinyStep}");
		Assert.True(tinyStep < 0.0005, $"nudge at 98 % should be tiny but was {tinyStep}");

		// Hold the stick still → the ship holds still. No creep at high zoom.
		var settled = _Output.GetAxisValue(Axis.X);
		for (var i = 0; i < 50; i++)
		{
			runtime.ProcessWithDefaultFrameTime();
		}

		Assert.Equal(settled, _Output.GetAxisValue(Axis.X), Precision);

		// The same nudge with no zoom is more than an order of magnitude coarser —
		// that ratio is exactly the fine control the precision curve buys.
		_Stick.SetAxisValue(Axis.Slider1, 0.0);
		_Stick.SetAxisValue(Axis.X, 0.30);
		for (var i = 0; i < 200; i++)
		{
			runtime.ProcessWithDefaultFrameTime();
		}

		var atRest = _Output.GetAxisValue(Axis.X);
		_Stick.SetAxisValue(Axis.X, 0.31);
		runtime.ProcessWithDefaultFrameTime();
		var coarseStep = _Output.GetAxisValue(Axis.X) - atRest;
		Assert.Equal(N(0.31) - N(0.30), coarseStep, Precision);
		Assert.True(tinyStep * 10.0 < coarseStep, $"98 % nudge {tinyStep} should be >=10x finer than the rest nudge {coarseStep}");
	}

	[Fact]
	public void WithoutSmoothing_ARawLeverJump_DropsTheOffsetInOneFrame()
	{
		// Baseline for the smoothing test below: with no smoothing a lever slam
		// straight through the fade zone bleeds the entire held offset in a single
		// frame — the abrupt behavior the smoothing knob is meant to tame.
		static double N(double x) => Math.Sign(x) * Math.Pow(Math.Abs(x), 1.8);
		static double P(double x) => 0.01 * Math.Sign(x) * Math.Pow(Math.Abs(x), 1.5);

		using var runtime = BuildRuntime(ProfileModifier(TimeSpan.Zero));

		_Stick.SetAxisValue(Axis.X, 0.30);
		_Stick.SetAxisValue(Axis.Slider1, 0.50);
		runtime.ProcessWithDefaultFrameTime();
		var held = _Output.GetAxisValue(Axis.X);
		Assert.Equal(N(0.30), held, Precision);

		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		var settled = _Output.GetAxisValue(Axis.X);

		Assert.True(Math.Abs(settled - held) > 0.1, $"one-frame jump {Math.Abs(settled - held)}");
		Assert.Equal(P(0.30), settled, Precision);
	}

	[Fact]
	public void Stateful_LeverSmoothing_RampsTheFadeInsteadOfJumping()
	{
		// Smoothing is the knob that replaces the old hysteresis. The same lever
		// slam as the baseline test now ramps: the smoothed lever eases through the
		// fade zone, so no single frame moves the output far and the pilot can
		// track it in. It still settles on the precision curve.
		static double N(double x) => Math.Sign(x) * Math.Pow(Math.Abs(x), 1.8);
		static double P(double x) => 0.01 * Math.Sign(x) * Math.Pow(Math.Abs(x), 1.5);

		using var runtime = BuildRuntime(ProfileModifier(TimeSpan.FromMilliseconds(80)));

		_Stick.SetAxisValue(Axis.X, 0.30);
		_Stick.SetAxisValue(Axis.Slider1, 0.50);
		for (var i = 0; i < 200; i++)
		{
			runtime.ProcessWithDefaultFrameTime();
		}

		Assert.Equal(N(0.30), _Output.GetAxisValue(Axis.X), Precision);

		var prev = _Output.GetAxisValue(Axis.X);
		var maxStep = 0.0;
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		for (var i = 0; i < 300; i++)
		{
			runtime.ProcessWithDefaultFrameTime();
			var o = _Output.GetAxisValue(Axis.X);
			maxStep = Math.Max(maxStep, Math.Abs(o - prev));
			prev = o;
		}

		// Every frame stayed small — far below the >0.1 one-frame jump the
		// unsmoothed baseline takes — yet the offset still fully faded out.
		Assert.True(maxStep < 0.03, $"smoothed max per-frame step {maxStep}");
		Assert.Equal(P(0.30), _Output.GetAxisValue(Axis.X), 1e-6);
	}

	private BlendedAxisCurve ProfileModifier(TimeSpan smoothing) => new()
	{
		NormalCurve = new AxisCurve { Max = 1.0, Exponent = 1.8 },
		PrecisionCurve = new AxisCurve { Max = 0.01, Exponent = 1.5 },
		ModifierAxes = [_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned }],
		Stateful = true,
		OffsetFadeStart = 0.9,
		OffsetFadeEnd = 0.99,
		LeverSmoothingTimeConstant = smoothing,
	};

	[Fact]
	public void BlendFactorCurve_ShapesTheBlend_ButNotTheRawFactor()
	{
		// Exponent 0.5: lever 0.25 blends at 0.5. Non-stateful for a direct reading.
		using var runtime = BuildRuntime(NewModifier(stateful: false) with
		{
			BlendFactorCurve = new AxisCurve { Exponent = 0.5 },
		});

		_Stick.SetAxisValue(Axis.X, 0.8);
		_Stick.SetAxisValue(Axis.Slider1, 0.25);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.8 * 0.5 + 0.4 * 0.5, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void ZoomSpec_WalksThroughEveryRule()
	{
		// Identity normal curve, 50 % precision curve, linear blend, latch on
		// engagement, release fade, top-end fade from 90 % to 99 %.
		using var runtime = BuildRuntime(NewModifier() with { OffsetFadeStart = 0.9, OffsetFadeEnd = 0.99 });
		double Out() => _Output.GetAxisValue(Axis.X);

		// 1. Lever at rest: the normal curve.
		_Stick.SetAxisValue(Axis.X, 0.6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, Out(), Precision);

		// 4. Pulling to 50 % with the stick still: the output stays put instead of
		//    following the blended curve toward center.
		_Stick.SetAxisValue(Axis.Slider1, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, Out(), Precision);

		// 3. At 50 % a stick change is scaled by the 50/50 mix: slope 0.75.
		_Stick.SetAxisValue(Axis.X, 0.8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6 + 0.75 * 0.2, Out(), Precision);

		// 7. Beyond 99 % the held offset is gone ...
		// 2. ... and the precision curve applies directly: 0.5 · 0.8.
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.4, Out(), Precision);

		// No offset means no change tracking: the output is the curve at the input.
		_Stick.SetAxisValue(Axis.X, 0.9);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.45, Out(), Precision);

		// 5. Past the fade end the offset is gone, so jitter above 99 % cannot
		//    reintroduce one: the output stays on the precision curve.
		for (var i = 0; i < 10; i++)
		{
			_Stick.SetAxisValue(Axis.Slider1, i % 2 == 0 ? 0.994 : 1.0);
			runtime.ProcessWithDefaultFrameTime();
		}

		Assert.Equal(0.45, Out(), Precision);

		// 6. Letting go: with no offset left the output follows the mix back toward
		//    the normal curve, and nothing remains at 0 %.
		_Stick.SetAxisValue(Axis.Slider1, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.9 * 0.5 + 0.45 * 0.5, Out(), Precision);
		_Stick.SetAxisValue(Axis.Slider1, 0.0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.9, Out(), Precision);
	}

	[Fact]
	public void Stateful_WithoutOffsetDecay_HoldsTheOffsetIndefinitely()
	{
		using var runtime = BuildRuntime(NewModifier());

		_Stick.SetAxisValue(Axis.X, 0.8);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		for (var i = 0; i < 500; i++)
		{
			runtime.ProcessWithDefaultFrameTime();
		}

		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), Precision);
	}

	private BlendedAxisCurve NewModifier(
		double normalMax = 1.0,
		double precisionMax = 0.5,
		bool stateful = true) => new()
	{
		NormalCurve = new AxisCurve { Max = normalMax },
		PrecisionCurve = new AxisCurve { Max = precisionMax },
		ModifierAxes = [_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned }],
		Stateful = stateful,
	};

	private IFakesOutputRuntimeContext BuildRuntime(BlendedAxisCurve modifier) =>
		FakesRuntime.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			Routes =
			[
				_Stick.BindAxis(Axis.X).RouteToSameAxisOnOutput(_Output, modifier: modifier),
			],
		});
}
