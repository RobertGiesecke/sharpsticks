using SharpSticks.InputSynthesis;

namespace SharpSticks.Tests;

/// <summary>
/// What modifiers hold when the next state of a profile takes over (<see cref="HandoverTests"/>): a changed setting works
/// at once, and nothing jumps because of the Apply itself.
/// </summary>
public sealed class ModifierHandoverTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private readonly FakeInputSynthesizer _Synthesizer = new();
	private readonly HeldInputSynthesizer _Held;
	private readonly List<IDisposable> _Runtimes = [];
	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> _Runtime = null!;

	public ModifierHandoverTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Rx).AddAxis(Axis.Slider1).AddButtons(4).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(1).Build();
		_Held = new(_Synthesizer);
		_Stick.SetAxisValue(Axis.Slider1, 0);
	}

	public void Dispose()
	{
		foreach (var runtime in _Runtimes)
		{
			runtime.Dispose();
		}

		_Fakes.Dispose();
	}

	private AxisBinding Lever => _Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned };

	/// <summary>With the lever pulled, the stick only counts for a fifth.</summary>
	private BlendedAxisCurve Blend => new()
	{
		NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve { Max = 0.2 }, ModifierAxes = [Lever], Stateful = true,
	};

	private double Out => _Output.GetAxisValue(Axis.X);

	private IConfigurableRoute Route(IAxisModifier? modifier) => _Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), modifier: modifier);

	private IConfigurableRoute Fine(IAxisModifier modifier, double scale = 1.0, double threshold = 0.5) => _Stick.BindAxis(Axis.X).RouteWithFineAxis(new()
	{
		CoarseAxis = _Output.BindAxis(Axis.Y), FineAxis = _Output.BindAxis(Axis.X), FineAxisScale = scale, Modifier = modifier,
		SwitchAxes = [Lever], SwitchThreshold = threshold,
	});

	/// <summary>The first call starts, and every other one is an Apply.</summary>
	private void Apply(params IConfigurableRoute[] routes)
	{
		var next = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, InputSynthesizer = _Held,
			TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput, DeviceOwnership = DeviceOwnership.Caller,
			Layers = [new("inner")], Routes = [..routes, _Stick.BindButton(4).UseLayer("inner")],
		});
		_Runtimes.Add(next);
		if (_Runtime is null)
		{
			next.ProcessFrame();
		}
		else
		{
			((IHandoverRuntime)next).TakeOverFrom((IHandoverRuntime)_Runtime);
		}

		_Runtime = next;
	}

	private void Step(double milliseconds = 4)
	{
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(milliseconds));
		_Runtime.ProcessFrame();
	}

	private void Move(Axis axis, double value)
	{
		_Stick.SetAxisValue(axis, value);
		Step();
	}

	/// <summary>Pulls the lever at 0.8, and lets the stick go to 0.2. The blend holds 0.8 - 0.2 * 0.8 then.</summary>
	private void HoldWithTheLever(double lever = 1.0)
	{
		Move(Axis.X, 0.8);
		Move(Axis.Slider1, lever);
		Move(Axis.X, 0.2);
	}

	private const double Offset = 0.8 - 0.2 * 0.8;
	private const double HeldOutput = 0.2 * 0.2 + Offset;

	private void AssertOutput(double expected) => Assert.Equal(expected, Out, 1e-9);

	[Fact]
	public void WhatABlendHolds_StaysOnAnApply()
	{
		Apply(Route(Blend));
		HoldWithTheLever();
		AssertOutput(HeldOutput);

		Apply(Route(Blend));
		AssertOutput(HeldOutput);
		Move(Axis.X, 0.4);
		AssertOutput(0.4 * 0.2 + Offset);
		// Let go, nothing is left of it.
		Move(Axis.Slider1, 0);
		AssertOutput(0.4);
	}

	/// <summary>A smoothed lever goes on from where it is, and nobody has to touch anything for it to arrive.</summary>
	[Theory]
	[InlineData(false, 50, 50)]
	[InlineData(false, 50, 100)]
	[InlineData(false, 0, 50)]
	[InlineData(true, 0, 50)]
	[InlineData(true, 50, 50)]
	public void ASmoothedLever_StaysOnItsWay_AndArrives(bool wasStateful, int before, int after)
	{
		BlendedAxisCurve Smoothed(int milliseconds) => Blend with { Stateful = false, LeverSmoothingTimeConstant = TimeSpan.FromMilliseconds(milliseconds) };
		Apply(Route(Smoothed(before) with { Stateful = wasStateful }));
		Move(Axis.X, 1.0);
		if (before > 0)
		{
			Move(Axis.Slider1, 1.0);
			Step();
		}

		// At rest: nothing has come from the runtime for long.
		var share = before > 0 && !wasStateful ? (1.0 - Out) / 0.8 : -1;
		if (before == 0)
		{
			_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(10));
		}

		Apply(Route(Smoothed(after)));
		if (share >= 0)
		{
			AssertOutput(1.0 - 0.8 * share);
		}

		if (before == 0)
		{
			_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(10));
			_Stick.SetAxisValue(Axis.Slider1, 1.0);
			_Runtime.ProcessFrame();
			AssertOutput(1.0);
		}

		var ticks = 0;
		while (_Runtime.ComputeWaitTimeoutMs() == 4)
		{
			Assert.True(++ticks < 2000);
			Step();
		}

		Assert.InRange(ticks, 100, 1000);
		AssertOutput(0.2);
	}

	[Fact]
	public void AChangedSetting_WorksAtOnce()
	{
		Apply(Route(Blend));
		HoldWithTheLever();

		Apply(Route(Blend with { PrecisionCurve = new AxisCurve { Max = 0.4 } }));
		AssertOutput(0.2 * 0.4 + Offset);
		// It isn't straight anymore, and another class works it out.
		Apply(Route(Blend with { PrecisionCurve = new AxisCurve { Max = 0.4, Exponent = 2 } }));
		AssertOutput(0.2 * 0.2 * 0.4 + Offset);
		// The fade is over at the end of the lever, so nothing can be held there anymore.
		Apply(Route(Blend with { OffsetFadeStart = 0.9, OffsetFadeEnd = 0.99 }));
		AssertOutput(0.2 * 0.2);
	}

	[Fact]
	public void AFadeThatStartsEarlier_TakesItsShare_AndOneThatStartsLaterGivesNothingBack()
	{
		Apply(Route(Blend));
		HoldWithTheLever(0.75);
		var held = Out - Mixed(0.2, 0.75);

		Apply(Route(Blend with { OffsetFadeStart = 0.5, OffsetFadeEnd = 1.0 }));
		AssertOutput(Mixed(0.2, 0.75) + held / 2);
		Apply(Route(Blend with { OffsetFadeStart = 0.5, OffsetFadeEnd = 1.0 }));
		AssertOutput(Mixed(0.2, 0.75) + held / 2);
		Apply(Route(Blend));
		AssertOutput(Mixed(0.2, 0.75) + held / 2);
	}

	private static double Mixed(double input, double lever) => input * (1 - lever) + input * 0.2 * lever;

	[Fact]
	public void WhatIsHeld_NeverLeavesTheRange()
	{
		Apply(Route(Blend));
		HoldWithTheLever();
		Move(Axis.X, 0.6);

		// 0.6 and what is held would be 1.24.
		Apply(Route(Blend with { PrecisionCurve = new AxisCurve() }));
		AssertOutput(1.0);
		// No dead travel on the way back.
		Move(Axis.X, 0.5);
		AssertOutput(0.9);
	}

	[Fact]
	public void SwitchingHoldingOnOrOff_WhileTheLeverIsPulled()
	{
		Apply(Route(Blend));
		HoldWithTheLever();

		Apply(Route(Blend with { Stateful = false }));
		AssertOutput(0.2 * 0.2);
		Move(Axis.X, 0.5);
		// What was held before that is gone, and the lever isn't pulled just now.
		Apply(Route(Blend));
		AssertOutput(0.5 * 0.2);
		Move(Axis.X, 0.7);
		AssertOutput(0.7 * 0.2);
	}

	[Fact]
	public void PullingFurther_AfterTheBlendWasChanged_HoldsTheOutput()
	{
		Apply(Route(Blend));
		HoldWithTheLever(0.5);
		Apply(Route(Blend with { FactorHigh = 0.5, BlendFactorCurve = new AxisCurve { Exponent = 2 } }));
		var before = Out;

		Move(Axis.Slider1, 0.8);
		AssertOutput(before);
	}

	[Fact]
	public void ABlendInAChain_KeepsWhatItHolds_UntilTheKindsOrTheirOrderChange()
	{
		static AxisCurve Half(double max = 0.5) => new() { Max = max };
		Apply(Route(Blend.Then(Half())));
		HoldWithTheLever();
		AssertOutput(HeldOutput * 0.5);

		Apply(Route(Blend.Then(Half(0.25))));
		AssertOutput(HeldOutput * 0.25);
		// A chain inside a chain is nothing else than its steps.
		Apply(Route(new ModifierChain { Steps = [new ModifierChain { Steps = [Blend] }, Half()] }));
		AssertOutput(HeldOutput * 0.5);

		// Freshly pulled, it holds what the stick says now.
		Apply(Route(Half().Then(Blend)));
		AssertOutput(0.2 * 0.5);
	}

	[Fact]
	public void AnotherStep_OrAnotherKindInTheBlend_StartsFresh()
	{
		foreach (var changed in new IAxisModifier[]
		         {
			         Blend.Then(new AxisCurve()), new AxisCurve().Then(Blend), new WhenButtonPressedAxisModifier { Buttons = [_Stick.BindButton(1)], WhenNotPressed = Blend },
			         Blend with { NormalCurve = new AxisCurve().Then(new AxisCurve()) },
		         })
		{
			_Runtime = null!;
			_Stick.SetAxisValue(Axis.Slider1, 0);
			Apply(Route(Blend));
			HoldWithTheLever();
			AssertOutput(HeldOutput);
			Apply(Route(changed));
			AssertOutput(0.2);
		}
	}

	[Fact]
	public void AFineAxisWithItsLeverPulled_KeepsWhatItsBlendHolds()
	{
		Apply(Fine(Blend));
		HoldWithTheLever();
		AssertOutput(HeldOutput);

		Apply(Fine(Blend));
		AssertOutput(HeldOutput);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Y));
		Apply(Fine(Blend, scale: 0.8));
		AssertOutput(HeldOutput / 0.8);
		// Both halves go on with the same state.
		Move(Axis.X, 0.1);
		AssertOutput((0.1 * 0.2 + Offset) / 0.8);
		Move(Axis.Slider1, 0);
		AssertOutput(0.0);
		Assert.Equal(0.1, _Output.GetAxisValue(Axis.Y), 1e-9);
	}

	[Fact]
	public void TheLeverOfAFineAxis_StaysPulled_WhileItIsAboveTheNewThreshold()
	{
		Apply(Fine(new AxisCurve(), threshold: 0.5));
		Move(Axis.X, 0.3);
		Move(Axis.Slider1, 0.6);
		// Let go a little: still pulled, though it wouldn't be enough for pulling it.
		Move(Axis.Slider1, 0.48);
		AssertOutput(0.3);

		Apply(Fine(new AxisCurve(), threshold: 0.5));
		AssertOutput(0.3);
		Apply(Fine(new AxisCurve(), threshold: 0.9));
		AssertOutput(0.0);
		Assert.Equal(0.3, _Output.GetAxisValue(Axis.Y), 1e-9);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void MergedAxes_KeepWhatTheBlendOfEachHolds(bool isOfTheSecond)
	{
		IConfigurableRoute Merged(Axis second, double secondScale) => isOfTheSecond
			? _Stick.BindAxis(Axis.Y).MergeWith(_Stick.BindAxis(second), new() { OutputBinding = _Output.BindAxis(Axis.X), Second = new() { Modifier = Blend, Scale = secondScale } })
			: _Stick.BindAxis(Axis.X).MergeWith(_Stick.BindAxis(second), new() { OutputBinding = _Output.BindAxis(Axis.X), First = new() { Modifier = Blend }, Second = new() { Scale = secondScale } });
		Apply(Merged(isOfTheSecond ? Axis.X : Axis.Y, 1.0));
		HoldWithTheLever();
		AssertOutput(HeldOutput);

		Apply(Merged(isOfTheSecond ? Axis.X : Axis.Y, 1.0));
		AssertOutput(HeldOutput);
		Apply(Merged(isOfTheSecond ? Axis.X : Axis.Y, 0.5));
		AssertOutput(isOfTheSecond ? 0.1 * 0.2 + Offset : HeldOutput);
		// Another second axis: what was held of the old one is gone, and the first one keeps its own.
		Apply(Merged(Axis.Rx, 1.0));
		AssertOutput(isOfTheSecond ? 0.0 : HeldOutput);
	}

	[Fact]
	public void TheValueOfAnotherAxis_KeepsWhatItsBlendHolds_UnlessItIsAnotherAxisNow()
	{
		IConfigurableRoute Other(Axis axis) => _Stick.BindAxis(Axis.Rx).RouteTo(_Output.BindAxis(Axis.X), modifier: new AxisBindingWithModifier { SourceAxis = _Stick.BindAxis(axis), Modifier = Blend });
		Apply(Other(Axis.X));
		HoldWithTheLever();
		Apply(Other(Axis.X));
		AssertOutput(HeldOutput);
		Apply(Other(Axis.Y));
		AssertOutput(0.0);
	}

	[Fact]
	public void OnlyWhile_KeepsWhatItHolds_AlsoInTheBlendInside()
	{
		WhenButtonPressedAxisModifier Precise(double max, WhenButtonPressedStateful stateful = WhenButtonPressedStateful.Both) => new()
		{
			Buttons = [_Stick.BindButton(1)], WhenPressed = new AxisCurve { Max = max }, WhenNotPressed = Blend, Stateful = stateful,
		};
		Apply(Route(Precise(0.1)));
		Move(Axis.X, 0.8);
		_Stick.PressButton(1);
		Step();
		Move(Axis.X, 0.2);
		AssertOutput(0.8 - 0.6 * 0.1);

		Apply(Route(Precise(0.1)));
		AssertOutput(0.8 - 0.6 * 0.1);
		// The curve counts at once, on top of what is held.
		Apply(Route(Precise(0.2)));
		AssertOutput(0.8 - 0.8 * 0.1 + 0.2 * 0.2);
		Apply(Route(Precise(0.2, WhenButtonPressedStateful.None)));
		AssertOutput(0.2 * 0.2);

		_Stick.ReleaseButton(1);
		Step();
		HoldWithTheLever();
		AssertOutput(HeldOutput);
		Apply(Route(Precise(0.2, WhenButtonPressedStateful.None)));
		AssertOutput(HeldOutput);
	}

	[Fact]
	public void OnlyTheSameRoute_GoesOn()
	{
		var inner = new Layer("inner");
		foreach (var (changed, expected) in new (IConfigurableRoute, double)[]
		         {
			         // What the input is read with is a setting, and which one it is isn't.
			         ((_Stick.BindAxis(Axis.X) with { Invert = true }).RouteTo(_Output.BindAxis(Axis.X), modifier: Blend), -0.2 * 0.2 + Offset),
			         (_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), scale: 0.5, modifier: Blend), 0.1 * 0.2 + Offset),
			         (_Stick.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.X), modifier: Blend), 0.0),
			         (_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y), modifier: Blend), 0.2),
			         (Route(Blend).In(inner), 0.2),
		         })
		{
			_Runtime = null!;
			_Stick.ReleaseButton(4);
			_Stick.SetAxisValue(Axis.Slider1, 0);
			Apply(Route(Blend));
			HoldWithTheLever();
			_Stick.PressButton(4);
			Apply(changed);
			Step();
			var output = changed is AxisRoute { OutputBinding.Axis: Axis.Y } ? Axis.Y : Axis.X;
			Assert.Equal(expected, _Output.GetAxisValue(output), 1e-9);
		}
	}

	public enum Place
	{
		Route,
		FineAxis,
		MergedAxes,
		SecondOfMergedAxes,
		ValueOfAnotherAxis,
	}

	/// <summary>To the X axis of the output, with the X axis of the stick. The others that are read stay at 0.</summary>
	private IConfigurableRoute RouteIn(Place place, IAxisModifier modifier) => place switch
	{
		Place.Route => Route(modifier),
		Place.FineAxis => Fine(modifier),
		Place.MergedAxes => _Stick.BindAxis(Axis.X).MergeWith(_Stick.BindAxis(Axis.Y), new() { OutputBinding = _Output.BindAxis(Axis.X), First = new() { Modifier = modifier } }),
		Place.SecondOfMergedAxes => _Stick.BindAxis(Axis.Y).MergeWith(_Stick.BindAxis(Axis.X), new() { OutputBinding = _Output.BindAxis(Axis.X), Second = new() { Modifier = modifier } }),
		_ => _Stick.BindAxis(Axis.Rx).RouteTo(_Output.BindAxis(Axis.X), modifier: new AxisBindingWithModifier { SourceAxis = _Stick.BindAxis(Axis.X), Modifier = modifier }),
	};

	/// <summary>What is held fades with time here, and each of these gaps would leave nothing of it.</summary>
	[Theory]
	[InlineData(Place.Route)]
	[InlineData(Place.FineAxis)]
	[InlineData(Place.MergedAxes)]
	[InlineData(Place.SecondOfMergedAxes)]
	[InlineData(Place.ValueOfAnotherAxis)]
	public void TheTimeOfAPauseAndOfAnotherLayer_DoesNotCount_AlsoWithAnApplyInBetween(Place place)
	{
		IConfigurableRoute Route(IAxisModifier modifier) => RouteIn(place, modifier);
		var fading = Blend with { OffsetDecayTime = TimeSpan.FromSeconds(1) };
		var paused = TimeSpan.FromSeconds(30);
		Apply(Route(fading));
		HoldWithTheLever();
		var before = Out;

		// A pause that is over, one in which the Apply happens, and a layer without the route.
		_Runtime.Pause();
		_Fakes.TimeSource.Advance(paused);
		_Runtime.Resume();
		AssertOutput(before);
		Apply(Route(fading));
		AssertOutput(before);

		_Runtime.Pause();
		_Fakes.TimeSource.Advance(paused);
		Apply(Route(fading));
		AssertOutput(before);

		IConfigurableRoute[] others =
		[
			_Stick.BindAxis(Axis.Rx).RouteTo(_Output.BindAxis(Axis.X)).In(new Layer("inner")),
			_Stick.BindAxis(Axis.Rx).RouteTo(_Output.BindAxis(Axis.Y)).In(new Layer("inner")),
		];
		Apply([Route(fading), ..others]);
		_Stick.PressButton(4);
		Step(0);
		AssertOutput(0.0);
		_Fakes.TimeSource.Advance(paused);
		_Stick.ReleaseButton(4);
		Step(0);
		AssertOutput(before);

		_Stick.PressButton(4);
		Step(0);
		_Fakes.TimeSource.Advance(paused);
		Apply([Route(fading), ..others]);
		_Fakes.TimeSource.Advance(paused);
		_Stick.ReleaseButton(4);
		Step(0);
		AssertOutput(before);

		// The time that did count still does, and once.
		Step(500);
		AssertOutput(0.2 * 0.2 + (before - 0.2 * 0.2) * Math.Exp(-0.5));
	}

	/// <summary>Layers that take away one output of a fine axis, or one after the other, while its state goes on for the other one.</summary>
	[Fact]
	public void OneHalfOfAFineAxis_ThatStandsStill_SkipsNothingForTheOtherOne()
	{
		var fading = Blend with { OffsetDecayTime = TimeSpan.FromSeconds(1) };
		double Left(double seconds) => 0.2 * 0.2 + Offset * Math.Exp(-seconds);
		IConfigurableRoute CoarseTaken(string layer) => _Stick.BindAxis(Axis.Rx).RouteTo(_Output.BindAxis(Axis.Y)).In(new Layer(layer));
		Apply(Fine(fading), CoarseTaken("inner"));
		Move(Axis.X, 0.8);
		Move(Axis.Slider1, 1);
		_Stick.SetAxisValue(Axis.X, 0.2);
		Step(0);
		AssertOutput(Left(0));

		// The fine one goes on in the layer.
		_Stick.PressButton(4);
		Step(0);
		Step(250);
		AssertOutput(Left(0.25));
		_Runtime.Pause();
		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(30));
		_Runtime.Resume();
		AssertOutput(Left(0.25));

		_Stick.ReleaseButton(4);
		Step(0);
		Step(250);
		AssertOutput(Left(0.5));
	}

	[Fact]
	public void AnOwnModifier_StartsFresh_AndTheBlendBesideItGoesOn()
	{
		Apply(Route(new Counting().Then(Blend)));
		HoldWithTheLever();
		AssertOutput(HeldOutput);
		Assert.Equal(4, Counting.Last!.Frames);

		Apply(Route(new Counting().Then(Blend)));
		AssertOutput(HeldOutput);
		Assert.Equal(1, Counting.Last!.Frames);
	}

	[Fact]
	public void ARouteToTheMouse_GoesOnToo()
	{
		IConfigurableRoute ToMouse(double sensitivity) => _Stick.BindAxis(Axis.X).RouteToMouse(MouseDirection.X, sensitivity: sensitivity, modifier: Blend);
		Apply(ToMouse(1000));
		HoldWithTheLever();
		Apply(ToMouse(1000));
		var before = _Synthesizer.Events.Count;
		for (var frame = 0; frame < 250; frame++)
		{
			Step();
		}

		var moved = _Synthesizer.Events.Skip(before).Where(static e => e.Kind == FakeInputSynthesizer.EventKind.MouseMove).Sum(static e => e.Dx);
		Assert.InRange(moved, 1000 * HeldOutput - 2, 1000 * HeldOutput + 2);
	}

	/// <summary>As somebody writes it, with the base class for a state.</summary>
	private sealed record Counting : IAxisModifier
	{
		[ThreadStatic]
		public static Runtime? Last;

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => Last = new();

		public sealed record Runtime : StatefulRuntimeInputModifier<double, int>, IRuntimeAxisModifier
		{
			public int Frames => State;

			protected override double Apply(double input, InputFrame frame, ref int state, ApplyMode applyMode)
			{
				state++;
				return input;
			}
		}
	}
}