namespace SharpSticks.Tests;

/// <summary>One axis that moves two outputs, each with one half of its travel (<see cref="BindingExtensions.SplitIntoHalves"/>).</summary>
public sealed class SplitAxisTests : IDisposable
{
	private const double Precision = 1e-9;

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Seesaw;
	private readonly FakeJoystickDevice _Buttons;
	private readonly FakeOutputDevice _Output;
	private readonly List<IDisposable> _Runtimes = [];
	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> _Runtime = null!;

	public SplitAxisTests()
	{
		_Seesaw = _Fakes.AddInputDevice("Seesaw").AddAxis(Axis.X).AddAxis(Axis.Y).Build();
		_Buttons = _Fakes.AddInputDevice("Buttons").AddAxis(Axis.X).AddButtons(2).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).Build();
	}

	public void Dispose()
	{
		foreach (var runtime in _Runtimes)
		{
			runtime.Dispose();
		}

		_Fakes.Dispose();
	}

	private double Left => _Output.GetAxisValue(Axis.X);
	private double Right => _Output.GetAxisValue(Axis.Y);

	private SplitAxisOptions Brakes => new()
	{
		Lower = new() { OutputBinding = _Output.BindAxis(Axis.X) },
		Upper = new() { OutputBinding = _Output.BindAxis(Axis.Y) },
	};

	/// <summary>The first call starts, and every other one is an Apply.</summary>
	private void Apply(LostDevices lost, ImmutableArray<Layer> layers, params ReadOnlySpan<IConfigurableRoute> routes)
	{
		var next = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput, DeviceOwnership = DeviceOwnership.Caller,
			LostDevices = lost, EnableLiveTuning = true, Layers = layers, Routes = [..routes],
		});
		_Runtimes.Add(next);
		if (_Runtime is not null)
		{
			((IHandoverRuntime)next).TakeOverFrom((IHandoverRuntime)_Runtime);
		}

		_Runtime = next;
	}

	private void Apply(SplitAxisOptions options) => Apply(LostDevices.Neutral, [], _Seesaw.BindAxis(Axis.X).SplitIntoHalves(options));

	private void Step(double milliseconds = 4)
	{
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(milliseconds));
		_Runtime.ProcessFrame();
	}

	private void Move(double value)
	{
		_Seesaw.SetAxisValue(Axis.X, value);
		Step();
	}

	private void AssertOutputs(double left, double right)
	{
		Assert.Equal(left, Left, Precision);
		Assert.Equal(right, Right, Precision);
	}

	[Theory]
	[InlineData(0.0, -1.0, -1.0)]
	[InlineData(-1.0, 1.0, -1.0)]
	[InlineData(1.0, -1.0, 1.0)]
	[InlineData(-0.25, -0.5, -1.0)]
	[InlineData(0.75, -1.0, 0.5)]
	public void EachHalf_MovesItsOutputOverItsWholeTravel(double input, double left, double right)
	{
		Apply(Brakes);

		Move(input);

		AssertOutputs(left, right);
	}

	[Theory]
	[InlineData(0.0, 0.0, 0.0)]
	[InlineData(-0.5, 0.5, 0.0)]
	[InlineData(1.0, 0.0, -1.0)]
	public void FromTheCenter_AnOutputMovesToOneSide(double input, double left, double right)
	{
		Apply(Brakes with { Travel = SplitTravel.FromCenter, Upper = Brakes.Upper! with { Invert = true } });

		Move(input);

		AssertOutputs(left, right);
	}

	[Fact]
	public void AnInvertedHalf_RestsAtItsUpperEnd()
	{
		Apply(Brakes with { Lower = Brakes.Lower! with { Invert = true } });

		Move(0.0);
		AssertOutputs(1.0, -1.0);

		Move(-1.0);
		AssertOutputs(-1.0, -1.0);
	}

	[Theory]
	[InlineData(0.05, -1.0, -1.0)]
	[InlineData(-0.1, -1.0, -1.0)]
	[InlineData(0.3, -1.0, -1.0)]
	// Halfway from 0.3 to 1, and from -0.1 to -1: there is no step at the gap.
	[InlineData(0.65, -1.0, 0.0)]
	[InlineData(-0.55, 0.0, -1.0)]
	public void InTheGapAroundTheSplit_BothRest(double input, double left, double right)
	{
		Apply(Brakes with { SplitAt = 0.1, Gap = 0.2 });

		Move(input);

		AssertOutputs(left, right);
	}

	[Theory]
	[InlineData(0.0, -1.0, -1.0)]
	[InlineData(0.5, -1.0, 0.0)]
	[InlineData(-1.0, 1.0, -1.0)]
	public void AnAxisThatIsReadFromZeroToOne_IsSplitInItsMiddle(double travel, double left, double right)
	{
		Apply(LostDevices.Neutral, [], (_Seesaw.BindAxis(Axis.X) with { Mode = AxisMode.Unsigned }).SplitIntoHalves(Brakes));

		// The fake takes what the binding reads.
		Move((travel + 1.0) / 2.0);

		AssertOutputs(left, right);
	}

	[Fact]
	public void TheModifierOfAHalf_GetsHowFarItIsPushed()
	{
		Apply(Brakes with { Lower = Brakes.Lower! with { Modifier = new AxisCurve { Exponent = 2.0 } } });

		Move(-0.5);
		// A quarter of the way from rest to the end.
		AssertOutputs(-0.5, -1.0);

		Move(0.5);
		AssertOutputs(-1.0, 0.0);
	}

	[Fact]
	public void OneHalfAlone_LeavesTheOtherOutputToSomebodyElse()
	{
		Apply(LostDevices.Neutral, [],
			_Seesaw.BindAxis(Axis.X).SplitIntoHalves(Brakes with { Lower = null }),
			_Seesaw.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.X)));
		_Seesaw.SetAxisValue(Axis.Y, 0.3);

		Move(0.5);

		AssertOutputs(0.3, 0.0);
	}

	[Theory]
	[InlineData(null)]
	// A lever that rests in the middle of a half, or at its end.
	[InlineData(-1.0)]
	[InlineData(0.5)]
	public void WithoutItsDevice_BothRest(double? neutral)
	{
		Apply(LostDevices.Neutral, [], (_Seesaw.BindAxis(Axis.X) with { Neutral = neutral }).SplitIntoHalves(Brakes));
		Move(0.8);
		Assert.Equal(0.6, Right, Precision);

		_Runtime.SetDevice(_Seesaw.DeviceId, null);
		Step();

		AssertOutputs(-1.0, -1.0);
	}

	[Fact]
	public void WithoutItsDevice_ASmoothedHalfRestsAtOnce()
	{
		Apply(Brakes with { Upper = Brakes.Upper! with { Modifier = new Smoothing { Over = TimeSpan.FromSeconds(1) } } });
		Move(1.0);
		Step(5000);
		Assert.Equal(1.0, Right, 3);

		_Runtime.SetDevice(_Seesaw.DeviceId, null);
		Step();

		AssertOutputs(-1.0, -1.0);
	}

	[Fact]
	public void IfLostDevicesAreUnavailable_BothStayAsTheyAre()
	{
		Apply(LostDevices.Unavailable, [], _Seesaw.BindAxis(Axis.X).SplitIntoHalves(Brakes));
		Move(0.8);

		_Runtime.SetDevice(_Seesaw.DeviceId, null);
		Step();

		AssertOutputs(-1.0, 0.6);
	}

	[Fact]
	public void ALayer_CanTakeOverOneHalf()
	{
		var other = new Layer("other") { HideSameSource = false };
		Apply(LostDevices.Neutral, [other],
			_Seesaw.BindAxis(Axis.X).SplitIntoHalves(Brakes),
			_Buttons.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y)).In(other),
			_Buttons.BindButton(1).UseLayer(other));
		_Buttons.SetAxisValue(Axis.X, 0.25);
		_Buttons.PressButton(1);

		Move(-0.5);

		AssertOutputs(0.0, 0.25);
	}

	[Fact]
	public void AnApply_ThatOnlyChangesSettings_KeepsWhatTheModifierOfAHalfHolds()
	{
		var smoothed = Brakes with { Upper = Brakes.Upper! with { Modifier = new Smoothing { Over = TimeSpan.FromMilliseconds(500) } } };
		Apply(smoothed);
		Move(0.0);
		Move(1.0);
		Step(20);
		var before = Right;
		Assert.InRange(before, -0.999, 0.9);

		Apply(smoothed with { Gap = 0.01 });

		Assert.Equal(before, Right, 0.02);
		Step(5000);
		Assert.Equal(1.0, Right, 3);
	}

	[Fact]
	public void SplitAndGap_ChangeWhileItRuns()
	{
		Apply(Brakes with { Id = "split" });
		Move(0.5);
		AssertOutputs(-1.0, 0.0);
		var tunable = (ITunableRuntime)_Runtime;

		Assert.True(tunable.TryTune("split", SplitMath.Tuned(0.6, 0.0)));
		Step();
		Assert.Equal(-1.0 + 2.0 * (0.1 / 1.6), Left, Precision);
		Assert.Equal(-1.0, Right, Precision);

		Assert.True(tunable.TryTune("split", SplitMath.Tuned(null, 0.5)));
		Step();
		AssertOutputs(-1.0, -1.0);

		// Nothing would be left of the upper half.
		Assert.False(tunable.TryTune("split", SplitMath.Tuned(0.5, 0.5)));
		Assert.False(tunable.TryTune("split", new AxisCurve()));
		Step();
		AssertOutputs(-1.0, -1.0);
	}

	[Theory]
	[InlineData(1.0, 0.0)]
	[InlineData(0.5, 0.5)]
	[InlineData(-1.0, 0.0)]
	[InlineData(0.0, -0.1)]
	[InlineData(double.NaN, 0.0)]
	public void ASplitThatLeavesNoTravel_IsRefused(double splitAt, double gap) =>
		Assert.Throws<InvalidOperationException>(() => _Seesaw.BindAxis(Axis.X).SplitIntoHalves(Brakes with { SplitAt = splitAt, Gap = gap }).GetRoutes().ToArray());

	[Fact]
	public void BothHalvesOnOneOutput_AreRefused() =>
		Assert.Throws<InvalidOperationException>(() => _Seesaw.BindAxis(Axis.X).SplitIntoHalves(Brakes with { Upper = Brakes.Lower }).GetRoutes().ToArray());

	/// <summary>A graph of the editor is drawn from this.</summary>
	[Fact]
	public void TheSimulator_GivesTheSame()
	{
		var route = _Seesaw.BindAxis(Axis.X).SplitIntoHalves(Brakes with { SplitAt = -0.2, Gap = 0.1 });
		Apply(LostDevices.Neutral, [], route);
		var simulator = new AxisSimulator([..route.GetRoutes().Cast<AxisRoute>()]);
		var outputs = new double[2];
		for (var step = -10; step <= 10; step++)
		{
			Move(step / 10.0);
			simulator.Step(step / 10.0, TimeSpan.FromMilliseconds(4), outputs);

			AssertOutputs(outputs[0], outputs[1]);
		}
	}
}