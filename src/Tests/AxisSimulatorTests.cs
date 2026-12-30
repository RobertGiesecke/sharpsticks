namespace SharpSticks.Tests;

/// <summary>
/// The simulator has to give what a runtime gives: the same recorded input goes to a runtime with fake
/// devices and to an <see cref="AxisSimulator"/>, and every output has to be the same number, for every
/// kind of modifier. A graph in the editor then can't drift away from what the game gets.
/// </summary>
public sealed class AxisSimulatorTests : IDisposable
{
	private const int StickId = 1;
	private const uint OutputId = 1;
	private const int Frames = 600;
	private static readonly Axis[] _OutputAxes = [Axis.X, Axis.Y, Axis.Z, Axis.Rx];

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public AxisSimulatorTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", StickId)
			.AddAxis(Axis.X)
			.AddAxis(Axis.Y)
			.AddAxis(Axis.Slider1)
			.AddButtons(4)
			.ReadingTravel()
			.Build();
		var output = _Fakes.AddOutputDevice();
		foreach (var axis in _OutputAxes)
		{
			output.AddAxis(axis);
		}

		_Output = output.Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private static AxisBinding X => new(StickId, Axis.X);
	private static AxisBinding Second => new(StickId, Axis.Y);
	private static AxisBinding Lever => new(StickId, Axis.Slider1, AxisMode.Unsigned);
	private static ButtonBinding Button => new(StickId, 2);
	private static OutputAxisBinding Out(int part) => new(OutputId, _OutputAxes[part]);

	private static BlendedAxisCurve Blend(bool stateful = false) => new()
	{
		NormalCurve = new AxisCurve { Exponent = 1.8 },
		PrecisionCurve = new AxisCurve { Max = 0.25 },
		ModifierAxes = [Lever],
		Stateful = stateful,
	};

	public static TheoryData<string> Cases => [..CaseList.Keys];

	private static readonly Dictionary<string, Func<IEnumerable<IRoute>>> CaseList = new()
	{
		["no modifier, scale and offset"] = () => [X.RouteTo(Out(0), scale: 0.6, offset: 0.25)],
		["inverted with a deadzone"] = () => [(X with { Invert = true, Deadzone = 0.2 }).RouteTo(Out(0))],
		["unsigned, inverted, with a deadzone"] = () =>
			[(X with { Mode = AxisMode.Unsigned, Invert = true, Deadzone = 0.1 }).RouteTo(Out(0), scale: 2.0, offset: -1.0)],
		["linear curve"] = () => [X.RouteTo(Out(0), modifier: new AxisCurve { Max = 0.5 })],
		["flat curve"] = () => [X.RouteTo(Out(0), modifier: new AxisCurve { Max = 0.0 })],
		["power curve with a linear share"] = () =>
			[X.RouteTo(Out(0), modifier: new AxisCurve { Max = 0.9, Exponent = 2.4, LinearShare = 0.3 })],
		["saturating curves"] = () =>
		[
			X.RouteTo(Out(0), modifier: new AxisCurve { Saturation = 0.8 }),
			X.RouteTo(Out(1), modifier: new AxisCurve { Exponent = 0.5, Saturation = 0.6 }),
		],
		["beyond the output's range"] = () => [X.RouteTo(Out(0), scale: 3.0)],
		["blend"] = () => [X.RouteTo(Out(0), modifier: Blend())],
		["blend with limits and a shaped lever"] = () =>
		[
			X.RouteTo(Out(0), modifier: Blend() with
			{
				FactorLow = 0.1, FactorHigh = 0.8, BlendFactorCurve = new AxisCurve { Exponent = 0.15 },
			}),
		],
		["stateful blend"] = () => [X.RouteTo(Out(0), modifier: Blend(stateful: true))],
		["stateful blend that fades at the top"] = () =>
			[X.RouteTo(Out(0), modifier: Blend(stateful: true) with { OffsetFadeStart = 0.9, OffsetFadeEnd = 0.99 })],
		["stateful blend with decay"] = () =>
			[X.RouteTo(Out(0), modifier: Blend(stateful: true) with { OffsetDecayTime = FromMilliseconds(300) })],
		["stateful blend with a smoothed lever"] = () =>
			[X.RouteTo(Out(0), modifier: Blend(stateful: true) with { LeverSmoothingTimeConstant = FromMilliseconds(40) })],
		["blend with a lever that has a curve"] = () =>
		[
			X.RouteTo(Out(0), modifier: Blend(stateful: true) with
			{
				ModifierAxes = [Lever.WithModifier(new AxisCurve { Exponent = 2.0 })],
			}),
		],
		["two routes that share a blend"] = () =>
		{
			var shared = Blend(stateful: true);
			return [X.RouteTo(Out(0), modifier: shared), Second.RouteTo(Out(1), modifier: shared)];
		},
		["curve while a button is held"] = () =>
		[
			X.RouteTo(Out(0), modifier: new WhenButtonPressedAxisModifier
			{
				Buttons = [Button],
				WhenPressed = new AxisCurve { Max = 0.3 },
				WhenNotPressed = new AxisCurve { Exponent = 2.0 },
			}),
		],
		["stateful curve while a button is held"] = () =>
		[
			X.RouteTo(Out(0), modifier: new WhenButtonPressedAxisModifier
			{
				Buttons = [Button],
				WhenPressed = new AxisCurve { Max = 0.3 },
				Stateful = WhenButtonPressedStateful.Both,
			}),
		],
		["merged axes"] = () =>
		[
			X.MergeWith(Second, new()
			{
				OutputBinding = Out(0),
				First = new() { Modifier = new AxisCurve { Exponent = 2.0 }, Scale = 0.8 },
				Second = new() { Modifier = new AxisCurve { Max = 0.5 }, Offset = 0.1, Invert = true },
				Mode = MergeMode.Sum,
			}),
			X.MergeWith(Second, new() { OutputBinding = Out(1), Mode = MergeMode.Max }),
		],
		["fine axis"] = () => X.RouteWithFineAxis(new()
		{
			CoarseAxis = Out(0), FineAxis = Out(1), FineAxisScale = 0.1, Modifier = new AxisCurve { Exponent = 1.5 },
		}).GetRoutes(),
		["fine axis behind a lever, with a stateful blend"] = () => X.RouteWithFineAxis(new()
		{
			CoarseAxis = Out(0), FineAxis = Out(1), FineAxisScale = 0.05, Modifier = Blend(stateful: true),
			SwitchAxes = [Lever], SwitchThreshold = 0.9, FineDeadzone = 0.02,
		}).GetRoutes(),
		["fine axis behind a lever, where the coarse one takes over"] = () => X.RouteWithFineAxis(new()
		{
			CoarseAxis = Out(0), FineAxis = Out(1), FineAxisScale = 0.1, SwitchAxes = [Lever], SwitchThreshold = 0.5, Overflow = FineAxisOverflow.CoarseTakesOver,
		}).GetRoutes(),
		["absolute from relative, two axes"] = () => (X with { Mode = AxisMode.Unsigned }).RouteAbsoluteRelative(new()
		{
			IncreaseAxis = Out(0), DecreaseAxis = Out(1), TargetVelocityFeedForward = 1.0,
			IncreaseResponseTimeConstant = FromMilliseconds(80), InitialValue = 0.3,
		}).GetRoutes(),
		["absolute from relative, one axis"] = () => (X with { Mode = AxisMode.Unsigned }).RouteAbsoluteRelative(new()
		{
			IncreaseAxis = Out(0), DecreaseAxis = Out(0), IncreaseEdgeHoldTime = FromMilliseconds(200),
		}).GetRoutes(),
	};

	[Theory]
	[MemberData(nameof(Cases))]
	public void Step_GivesWhatTheRuntimeGives(string name)
	{
		// The same route objects go into both: what a route keeps while it runs must not be in the route.
		AxisRoute[] parts = [..CaseList[name]().Cast<AxisRoute>()];
		using var runtime = _Fakes.BuildRuntime(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			Routes = [..parts],
		});
		var simulator = new AxisSimulator(parts);
		Assert.Equal(parts.Length, simulator.PartCount);

		Span<double> outputs = stackalloc double[parts.Length];
		Span<double> sweepAt = [-1.0, -0.3, 0.0, 0.45, 1.0];
		Span<double> swept = stackalloc double[sweepAt.Length];
		var moved = false;
		foreach (var frame in Recording())
		{
			_Stick.SetAxisValue(Axis.X, frame.X);
			_Stick.SetAxisValue(Axis.Y, frame.Second);
			_Stick.SetAxisValue(Axis.Slider1, frame.Lever);
			_Stick.SetButtonState(Button.ButtonNumber, frame.Pressed);
			runtime.ProcessFrame(frame.Elapsed);

			simulator.SetAxis(StickId, Axis.Y, frame.Second);
			simulator.SetAxis(StickId, Axis.Slider1, frame.Lever);
			simulator.SetButton(Button, frame.Pressed);
			// The first part's input is X in every case.
			simulator.Step(frame.X, frame.Elapsed, outputs);

			for (var part = 0; part < parts.Length; part++)
			{
				var expected = _Output.GetAxisValue(parts[part].OutputBinding.Axis);
				// Exactly: it is the same code with the same numbers.
				Assert.Equal(expected, outputs[part]);
				moved |= expected != 0.0;
			}

			// A sweep in between changes nothing, or the next frame would differ.
			simulator.Sweep(sweepAt, swept);
		}

		Assert.True(moved || name == "flat curve", "The recording never moved an output, so the test compared nothing.");
	}

	[Fact]
	public void Sweep_AfterAStep_ShowsTheHeldOffset()
	{
		var simulator = new AxisSimulator(X.RouteTo(Out(0), modifier: new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve(),
			PrecisionCurve = new AxisCurve { Max = 0.5 },
			ModifierAxes = [Lever],
			Stateful = true,
		}));

		// Lever at rest, stick at 0.8: the normal curve.
		simulator.SetAxis(Lever, -1.0);
		Assert.Equal(0.8, simulator.Step(0.8, FromMilliseconds(4)), 9);

		// Fully pulled with the stick still: the output stays, so the curve of this moment is the precision
		// curve moved up by what is held: 0.8 - 0.5 * 0.8.
		simulator.SetAxis(Lever, 1.0);
		Assert.Equal(0.8, simulator.Step(0.8, FromMilliseconds(4)), 9);
		Span<double> outputs = stackalloc double[3];
		simulator.Sweep([0.8, 0.6, 0.0], outputs);
		Assert.Equal(0.8, outputs[0], 9);
		Assert.Equal(0.7, outputs[1], 9);
		Assert.Equal(0.4, outputs[2], 9);

		// And nothing of that sweep has stayed.
		Assert.Equal(0.7, simulator.Step(0.6, FromMilliseconds(4)), 9);
	}

	[Fact]
	public void Sweep_WithoutAStep_ShowsTheNormalCurve()
	{
		// As the design says: on a fresh stateful blend every point counts as the moment of engaging.
		var simulator = new AxisSimulator(X.RouteTo(Out(0), modifier: Blend(stateful: true)));
		simulator.SetAxis(Lever, 1.0);
		Span<double> outputs = stackalloc double[1];
		simulator.Sweep([0.5], outputs);
		Assert.Equal(Math.Pow(0.5, 1.8), outputs[0], 9);
	}

	[Fact]
	public void Stages_AreTheStepsOfTheRoute()
	{
		var simulator = new AxisSimulator(
			(X with { Mode = AxisMode.Unsigned, Deadzone = 0.5 }).RouteTo(Out(0), scale: 2.0, offset: 0.5, modifier: new AxisCurve { Max = 2.0 }));
		var stages = simulator.Stages(0.5);
		Assert.Equal(0.5, stages.Read, 9); // 0.75 of the travel, behind a deadzone of a half
		Assert.Equal(1.5, stages.Scaled, 9);
		Assert.Equal(3.0, stages.Modified, 9);
		Assert.Equal(1.0, stages.Output);
	}

	[Fact]
	public void TwoRuntimesFromOneAbsoluteRelativeRoute_KeepTheirOwnPosition()
	{
		AxisRoute[] parts =
		[
			..(X with { Mode = AxisMode.Unsigned }).RouteAbsoluteRelative(new() { IncreaseAxis = Out(0), DecreaseAxis = Out(1) })
				.GetRoutes().Cast<AxisRoute>(),
		];
		var moved = new AxisSimulator(parts);
		var resting = new AxisSimulator(parts);
		Span<double> outputs = stackalloc double[2];

		// One follows its input to the top. The other one is at the bottom all the time.
		for (var frame = 0; frame < 500; frame++)
		{
			moved.Step(1.0, FromMilliseconds(4), outputs);
			resting.Step(-1.0, FromMilliseconds(4), outputs);
			Assert.Equal(0.0, outputs[0], 9);
			Assert.Equal(0.0, outputs[1], 9);
		}
	}

	[Fact]
	public void IsContinuous_SaysWhetherARuntimeKeepsTicking()
	{
		Assert.False(new AxisSimulator(X.RouteTo(Out(0), modifier: Blend(stateful: true))).IsContinuous);
		Assert.True(new AxisSimulator(
			X.RouteTo(Out(0), modifier: Blend(stateful: true) with { OffsetDecayTime = FromMilliseconds(300) })).IsContinuous);
		// This one only ticks until its lever has arrived.
		Assert.True(new AxisSimulator(
			X.RouteTo(Out(0), modifier: Blend(stateful: false) with { LeverSmoothingTimeConstant = FromMilliseconds(40) })).IsContinuous);
	}

	private readonly record struct Frame(double X, double Second, double Lever, bool Pressed, TimeSpan Elapsed);

	/// <summary>A hand on a stick, made up once: sweeps, rests, a lever that is pulled and let go, a button, uneven frames.</summary>
	private static IEnumerable<Frame> Recording()
	{
		var random = new Random(20261229);
		double x = 0.0, second = 0.0, lever = -1.0;
		var pressed = false;
		for (var frame = 0; frame < Frames; frame++)
		{
			var phase = frame / 60;
			x = phase % 5 == 4 ? x : Math.Clamp(x + (random.NextDouble() - 0.5) * 0.3, -1.0, 1.0);
			second = Math.Clamp(second + (random.NextDouble() - 0.5) * 0.2, -1.0, 1.0);
			lever = (phase % 4) switch
			{
				0 => -1.0,
				1 => Math.Min(lever + 0.05, 1.0),
				2 => Math.Clamp(lever + (random.NextDouble() - 0.5) * 0.1, -1.0, 1.0),
				_ => Math.Max(lever - 0.04, -1.0),
			};
			if (frame % 37 == 0)
			{
				pressed = !pressed;
			}

			yield return new(x, second, lever, pressed, FromMilliseconds(frame % 7 == 0 ? 11 : 4));
		}
	}
}
