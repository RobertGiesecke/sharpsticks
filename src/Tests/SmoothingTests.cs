using SharpSticks.InputAbstractions;
using SharpSticks.OutputAbstractions;

namespace SharpSticks.Tests;

/// <summary>Smoothing where it runs: as a step of a route, and on an output axis.</summary>
public sealed class SmoothingTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private readonly OutputAxisBinding _X;
	private static readonly Layer _Mode = new("mode");

	public SmoothingTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(6).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(6).Build();
		_X = _Output.BindAxis(Axis.X);
	}

	public void Dispose() => _Fakes.Dispose();

	private static TimeSpan Ms(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

	private RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> Options(params IConfigurableRoute[] routes) => new()
	{
		Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, HostInput = _Fakes.HostInput,
		TimeSource = _Fakes.TimeSource, Layers = [_Mode], Routes = [..routes], DeviceOwnership = DeviceOwnership.Caller,
	};

	private static Runtime<FakeJoystickDevice, FakeOutputDevice> Build(RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options) =>
		(Runtime<FakeJoystickDevice, FakeOutputDevice>)Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);

	private double X => _Output.GetAxisValue(Axis.X);

	/// <summary>Runs frames until this time has passed.</summary>
	private double Run(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime, double ms, double step = 1.0)
	{
		for (var left = ms; left > 1e-9; left -= step)
		{
			_Fakes.TimeSource.Advance(Ms(Math.Min(step, left)));
			runtime.ProcessFrame();
		}

		return X;
	}

	/// <summary>Both ways of it do the same with a stick that moves.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public void AMove_ArrivesOverTime_AndThenNoFramesAreAskedFor(bool isOutput)
	{
		var (input, over) = (_Stick.BindAxis(Axis.X), Ms(50));
		using var runtime = Build(isOutput
			? Options(input.RouteTo(_X)) with { SmoothedOutputs = [_X.Smoothed(over)] }
			: Options(input.RouteTo(_X, modifier: new Smoothing { Over = over })));
		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessFrame();
		// Nobody knows where it was before.
		Assert.Equal(0.5, X, 4);
		runtime.ProcessFrame();
		Assert.Equal(Timeout.Infinite, runtime.ComputeWaitTimeoutMs());

		_Stick.SetAxisValue(Axis.X, -0.5);
		_Fakes.TimeSource.Advance(Ms(5000));
		runtime.ProcessFrame();
		Assert.Equal(0.5, X, 4);
		Assert.Equal(4, runtime.ComputeWaitTimeoutMs());
		Assert.Equal(-0.5 + Math.Exp(-1.0), Run(runtime, 50.0, 2.5), 3);
		Run(runtime, 1000.0, 4.0);
		Assert.Equal(-0.5, X, 4);
		Assert.Equal(Timeout.Infinite, runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void AsAStep_ItWorksOnWhatTheOneBeforeGives()
	{
		using var runtime = Build(Options(_Stick.BindAxis(Axis.X).RouteTo(_X, modifier: new AxisCurve { Max = 0.5 }.Smoothed(Ms(40), fullTravel: Ms(400)))));
		runtime.ProcessFrame();
		_Stick.SetAxisValue(Axis.X, 1.0);
		runtime.ProcessFrame();
		// Not faster than half of the travel in 200 ms.
		Assert.InRange(Run(runtime, 50.0), 0.24, 0.2501);
		Assert.Equal(0.5, Run(runtime, 800.0), 4);
	}

	[Fact]
	public void ASwitchOfTheMode_GoesThroughTheOutput()
	{
		using var runtime = Build(Options(
			_Stick.BindAxis(Axis.X).RouteTo(_X),
			_Stick.BindAxis(Axis.Y).RouteTo(_X).In("mode"),
			_Stick.BindButton(1).UseLayer(_Mode)) with { SmoothedOutputs = [_X.Smoothed(Ms(50))] });
		_Stick.SetAxisValue(Axis.X, 0.8);
		_Stick.SetAxisValue(Axis.Y, -0.8);
		runtime.ProcessFrame();
		_Stick.PressButton(1);
		_Fakes.TimeSource.Advance(Ms(1));
		runtime.ProcessFrame();
		Assert.Equal(0.8, X, 3);
		Assert.InRange(Run(runtime, 50.0), -0.3, 0.0);
		Assert.Equal(-0.8, Run(runtime, 1000.0), 3);
	}

	/// <summary>The time in which a route doesn't work, or the profile is paused, isn't time for it.</summary>
	[Fact]
	public void APause_LetsGoAtOnce_AndAfterItTheOutputGoesOnFromThere()
	{
		using var runtime = Build(Options(
			_Stick.BindAxis(Axis.X).RouteTo(_X),
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y), modifier: new Smoothing { Over = Ms(50) })) with { SmoothedOutputs = [_X.Smoothed(Ms(50))] });
		_Stick.SetAxisValue(Axis.X, 1.0);
		runtime.ProcessFrame();
		_Stick.SetAxisValue(Axis.X, 0.0);
		runtime.ProcessFrame();
		Run(runtime, 20.0);
		runtime.Pause();
		Assert.Equal(0.0, X);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Y), 9);

		_Stick.SetAxisValue(Axis.X, 1.0);
		_Fakes.TimeSource.Advance(Ms(60_000));
		runtime.Resume();
		Assert.Equal(0.0, X);
		// The route goes on where it was before the pause.
		Assert.Equal(Math.Exp(-20.0 / 50.0), _Output.GetAxisValue(Axis.Y), 2);
		Assert.Equal(1.0 - Math.Exp(-1.0), Run(runtime, 50.0), 2);
	}

	[Fact]
	public void ADeviceThatIsGone_LetsGoAtOnce()
	{
		using var runtime = Build(Options(
			_Stick.BindAxis(Axis.X).RouteTo(_X),
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y), modifier: new AxisCurve { Max = 0.9 }.Smoothed(Ms(500)))) with { SmoothedOutputs = [_X.Smoothed(Ms(500))] });
		_Stick.SetAxisValue(Axis.X, 1.0);
		runtime.ProcessFrame();
		Assert.Equal(1.0, X, 3);
		runtime.SetDevice(_Stick.DeviceId, null);
		Run(runtime, 2.0);
		Assert.Equal(0.0, X);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Y), 9);
	}

	[Theory, InlineData(false), InlineData(true)]
	public void ANewStateOfTheProfile_GoesOnWhereTheOutputIs(bool isOtherProcess)
	{
		var options = Options(_Stick.BindAxis(Axis.X).RouteTo(_X)) with { SmoothedOutputs = [_X.Smoothed(Ms(100))], KeepOutputValues = true };
		using var old = Build(options);
		old.ProcessFrame();
		_Stick.SetAxisValue(Axis.X, 1.0);
		old.ProcessFrame();
		var at = Run(old, 50.0);
		Assert.InRange(at, 0.3, 0.45);

		using var next = Build(options with { SmoothedOutputs = [_X.Smoothed(Ms(200))] });
		if (isOtherProcess)
		{
			((IHandoverRuntime)next).TakeOver(((IHandoverRuntime)old).CaptureHandover());
		}
		else
		{
			((IHandoverRuntime)next).TakeOverFrom((IHandoverRuntime)old);
		}

		Assert.Equal(at, X, 2);
		Assert.Equal(1.0 - (1.0 - at) * Math.Exp(-0.5), Run(next, 100.0), 2);
	}

	[Theory, InlineData(false), InlineData(true)]
	public void ItsNumbers_ChangeWhileItRuns(bool isOutput)
	{
		var smoothing = new Smoothing { Over = Ms(500), Id = "s" };
		using var runtime = Build((isOutput
			? Options(_Stick.BindAxis(Axis.X).RouteTo(_X)) with { SmoothedOutputs = [new() { Output = _X, Smoothing = smoothing }] }
			: Options(_Stick.BindAxis(Axis.X).RouteTo(_X, modifier: smoothing))) with { EnableLiveTuning = true });
		runtime.ProcessFrame();
		_Stick.SetAxisValue(Axis.X, 1.0);
		runtime.ProcessFrame();
		var at = Run(runtime, 50.0);
		Assert.InRange(at, 0.08, 0.1);
		Assert.True(runtime.LiveTuning!.TryTune("s", smoothing with { Over = Ms(10), IgnoreSpikes = Ms(5) }));
		runtime.ProcessFrame();
		Assert.Equal(at, X, 6);
		Assert.Equal(1.0, Run(runtime, 200.0), 4);
	}

	[Fact]
	public void TheTrace_SaysWhereTheRouteWantsIt_AndWhereItIs()
	{
		using var runtime = Build(Options(_Stick.BindAxis(Axis.X).RouteTo(_X), _Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y))) with { SmoothedOutputs = [_X.Smoothed(Ms(100))] });
		var trace = ((ITraceableRuntime)runtime).EnableTrace();
		trace.Watch([0, 1]);
		runtime.ProcessFrame();
		_Stick.SetAxisValue(Axis.X, 1.0);
		runtime.ProcessFrame();
		Run(runtime, 100.0);
		var frame = trace.CreateFrame();
		Assert.True(trace.TryRead(frame));
		Assert.Equal(1.0, frame.Samples[0].Output);
		Assert.Equal(1.0 - Math.Exp(-1.0), frame.Samples[0].Position!.Value, 2);
		Assert.Null(frame.Samples[1].Position);
	}

	[Fact]
	public void NumbersOutsideOfTheirLimits_AreRefused()
	{
		foreach (var smoothing in (Smoothing[])[new() { IgnoreSpikes = Ms(201) }, new() { Over = Ms(-1) }, new() { FollowFastMoves = 1.1 }, new() { FollowFastMoves = double.NaN }, new() { Falling = Ms(-1) }])
		{
			Assert.Throws<ArgumentOutOfRangeException>(() => Build(Options(_Stick.BindAxis(Axis.X).RouteTo(_X, modifier: smoothing))));
			Assert.Throws<ArgumentOutOfRangeException>(() => Build(Options(_Stick.BindAxis(Axis.X).RouteTo(_X)) with { SmoothedOutputs = [new() { Output = _X, Smoothing = smoothing }] }));
		}
	}
}
