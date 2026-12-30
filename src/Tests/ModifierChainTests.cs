namespace SharpSticks.Tests;

public sealed class ModifierChainTests : IDisposable
{
	private const double Precision = 1e-12;

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public ModifierChainTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Slider1).AddButtons(2).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private AxisBinding Lever => _Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned };

	private BlendedAxisCurve Blend(bool isStateful = false) => new()
	{
		NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.5 }, ModifierAxes = [Lever], Stateful = isStateful,
	};

	private static AxisSimulator Simulate(IAxisModifier modifier) =>
		new(new AxisRoute { Source = new AxisBinding(1, Axis.X), OutputBinding = new(1, Axis.X), Modifier = modifier });

	/// <summary>The modifier alone on X, and in front of a curve that halves on Y.</summary>
	private IFakesOutputRuntimeContext BuildAloneAndInAChain(IAxisModifier modifier, params IConfigurableRoute[] more) => _Fakes.BuildRuntime(new()
	{
		Name = "test",
		ConnectedDevices = _Fakes.InputDevices,
		Layers = [_Other],
		Routes =
		[
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), modifier: modifier),
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y), modifier: modifier.Then(new AxisCurve { Max = 0.5 })),
			..more,
		],
	});

	private readonly Layer _Other = new("other");

	private double AssertSame()
	{
		var alone = _Output.GetAxisValue(Axis.X);
		Assert.Equal(alone / 2.0, _Output.GetAxisValue(Axis.Y), Precision);
		return alone;
	}

	[Fact]
	public void WithOneStep_ItIsThatModifier_AndWithoutOne_NothingChanges()
	{
		var context = Simulate(new AxisCurve());
		foreach (var curve in new AxisCurve[] { new() { Max = 0.5 }, new() { Exponent = 2.0 } })
		{
			var alone = curve.CreateModifierRuntimeContext(context);
			Assert.Equal(alone, new ModifierChain { Steps = [curve] }.CreateModifierRuntimeContext(context));
			Assert.Equal(alone, new ModifierChain { Steps = [new ModifierChain { Steps = [] }, new ModifierChain { Steps = [curve] }] }.CreateModifierRuntimeContext(context));
		}

		Assert.Equal(0.7, Simulate(new ModifierChain { Steps = [] }).Step(0.7, TimeSpan.Zero), Precision);
		Assert.Equal(0.7, Simulate(new ModifierChain { Steps = default }).Step(0.7, TimeSpan.Zero), Precision);
	}

	[Theory]
	[InlineData(0.8, 0.36, 0.48)]
	[InlineData(-0.4, -0.09, -0.12)]
	public void TheOrderOfTheSteps_Matters(double input, double blendFirst, double curveFirst)
	{
		var curve = new AxisCurve { Exponent = 2.0 };
		foreach (var (chain, expected) in new[] { (Blend().Then(curve), blendFirst), (curve.Then(Blend()), curveFirst) })
		{
			var simulator = Simulate(chain);
			// Half pulled, the blend gives three quarters.
			Assert.True(simulator.SetAxis(Lever, 0.0));
			Assert.Equal(expected, simulator.Stages(input).Output, Precision);
			Assert.Equal(expected, simulator.Step(input, TimeSpan.Zero), Precision);
			Assert.Equal(0.5, simulator.Blend());
		}
	}

	[Fact]
	public void BetweenTwoSteps_NothingIsLimited() =>
		Assert.Equal(0.8, Simulate(new AxisCurve { Max = 2.0 }.Then(new AxisCurve { Max = 0.5 })).Step(0.8, TimeSpan.Zero), Precision);

	[Fact]
	public void ABlendThatHoldsItsValue_HoldsItInAChainToo_AlsoAfterAPauseAndAnotherMode()
	{
		using var runtime = BuildAloneAndInAChain(Blend(isStateful: true) with { OffsetDecayTime = TimeSpan.FromSeconds(1), LeverSmoothingTimeConstant = TimeSpan.FromMilliseconds(50) },
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), scale: 0.5).In(_Other),
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y), scale: 0.25).In(_Other),
			_Stick.BindButton(1).UseLayer(_Other));
		_Stick.SetAxisValue(Axis.X, 0.8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.8, AssertSame(), Precision);

		for (var frame = 0; frame <= 40; frame++)
		{
			_Stick.SetAxisValue(Axis.Slider1, frame / 40.0);
			runtime.ProcessWithDefaultFrameTime();
			AssertSame();
		}

		_Stick.SetAxisValue(Axis.X, 0.6);
		runtime.ProcessWithDefaultFrameTime();
		var held = AssertSame();
		Assert.True(held > 0.4);

		runtime.Pause();
		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(30));
		runtime.Resume();
		Assert.Equal(held, AssertSame(), 0.01);

		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.3, AssertSame(), Precision);
		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(30));
		_Stick.ReleaseButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(held, AssertSame(), 0.05);

		// Without a pause, it lets go as the blend alone does.
		runtime.ProcessFrame(TimeSpan.FromSeconds(30));
		Assert.Equal(0.3, AssertSame(), 0.001);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void WithASmoothedLever_ItGoesOnMoving_WhileTheInputsStandStill(bool isLast)
	{
		var blend = Blend(isStateful: true) with { LeverSmoothingTimeConstant = TimeSpan.FromMilliseconds(100), OffsetFadeStart = 0.1, OffsetFadeEnd = 0.9 };
		var curve = new AxisCurve { Max = 0.5 };
		using var runtime = _Fakes.BuildRuntime(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices,
			Routes = [_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), modifier: isLast ? curve.Then(blend) : blend.Then(curve))],
		});
		Assert.Equal(4, runtime.ComputeWaitTimeoutMs());

		_Stick.SetAxisValue(Axis.X, 0.8);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessWithDefaultFrameTime();
		var before = _Output.GetAxisValue(Axis.X);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(100));
		Assert.True(_Output.GetAxisValue(Axis.X) < before - 0.01);
	}

	[Fact]
	public void WithoutAStepThatNeedsTime_TheRuntimeWaitsForItsDevices()
	{
		using var runtime = BuildAloneAndInAChain(Blend());
		Assert.Equal(System.Threading.Timeout.Infinite, runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void APeek_GivesWhatTheNextFrameGives_AndChangesNothing()
	{
		var simulator = Simulate(new AxisCurve { Exponent = 1.5 }.Then(Blend(isStateful: true)).Then(new AxisCurve { Max = 0.9 }));
		simulator.Step(0.8, TimeSpan.Zero);
		for (var step = 0; step <= 20; step++)
		{
			simulator.SetAxis(Lever, step / 10.0 - 1.0);
			var input = 0.8 - step * 0.05;
			var peeked = simulator.Stages(input).Output;
			Assert.Equal(peeked, simulator.Stages(input).Output);
			Assert.Equal(peeked, simulator.Step(input, TimeSpan.Zero));
		}
	}

	/// <summary>One share for two blends would be that of one of them, and nobody could tell which.</summary>
	[Fact]
	public void TheShareOfABlend_IsOnlyKnown_WhereThereIsOne()
	{
		foreach (var (chain, share) in new (ModifierChain, double?)[]
		         {
			         (new AxisCurve().Then(Blend()), 0.5), (Blend().Then(Blend()), null), (new AxisCurve().Then(new AxisCurve()), null),
		         })
		{
			var simulator = Simulate(chain);
			simulator.SetAxis(Lever, 0.0);
			simulator.Step(0.4, TimeSpan.Zero);
			Assert.Equal(share, simulator.Blend());
		}
	}

	[Fact]
	public void Then_AddsAStep_AndAChainAfterIt_StaysOne()
	{
		var (a, b, c) = (new AxisCurve { Max = 0.9 }, new AxisCurve { Max = 0.8 }, new AxisCurve { Max = 0.7 });
		Assert.Equal([a, b, c], a.Then(b).Then(c).Steps);
		var nested = a.Then(b.Then(c));
		Assert.Equal([a, b.Then(c)], nested.Steps);
		Assert.Equal(Simulate(a.Then(b).Then(c)).Step(0.5, TimeSpan.Zero), Simulate(nested).Step(0.5, TimeSpan.Zero), Precision);

		Assert.Equal(a.Then(b), a.Then(b));
		Assert.Equal(a.Then(b).GetHashCode(), a.Then(b).GetHashCode());
		Assert.NotEqual(a.Then(b), b.Then(a));
		Assert.NotEqual(a.Then(b), a.Then(b).Then(c));
	}

	[Fact]
	public void EveryStep_NamesItsDevices()
	{
		var devices = new List<int>();
		new AxisCurve().Then(new BlendedAxisCurve { NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve(), ModifierAxes = [new AxisBinding(7, Axis.X)] })
			.Then(new ModifierChain { Steps = [new AxisBinding(8, Axis.X)] }).FillDevices(devices);
		Assert.Equal([7, 8], devices);
	}

	[Fact]
	public void AStepWithAnId_TakesNewNumbers_WhileItRuns()
	{
		var curve = new AxisCurve { Id = "soft", Max = 0.5 };
		using var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource,
			HostInput = _Fakes.HostInput, EnableLiveTuning = true,
			Routes = [_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), modifier: new AxisCurve { Exponent = 2.0 }.Then(curve))],
		});
		_Stick.SetAxisValue(Axis.X, 0.8);
		runtime.ProcessFrame();
		Assert.Equal(0.32, _Output.GetAxisValue(Axis.X), Precision);
		Assert.True(((ITunableRuntime)runtime).TryTune("soft", curve with { Max = 0.25 }));
		runtime.ProcessFrame();
		Assert.Equal(0.16, _Output.GetAxisValue(Axis.X), Precision);
	}
}