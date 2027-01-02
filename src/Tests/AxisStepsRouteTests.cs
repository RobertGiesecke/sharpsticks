namespace SharpSticks.Tests;

public sealed class AxisStepsRouteTests : AxisFeaturesFixture
{
	private int _More;
	private int _Less;
	private bool _WasMore;
	private bool _WasLess;

	private AxisStepsOptions Options(double every) => new() { More = Output.BindButton(1), Less = Output.BindButton(2), Every = every };

	/// <summary>Counts the presses of both outputs until nothing is left to press.</summary>
	private (int More, int Less) Presses(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime, double? position = null)
	{
		if (position is { } at)
		{
			Stick.SetAxisValue(Axis.X, at);
		}

		(_More, _Less) = (0, 0);
		do
		{
			Fakes.TimeSource.Advance(Ms(4.0));
			runtime.ProcessFrame();
			var (more, less) = (Output.GetButtonState(1), Output.GetButtonState(2));
			Assert.False(more && less);
			_More += more && !_WasMore ? 1 : 0;
			_Less += less && !_WasLess ? 1 : 0;
			(_WasMore, _WasLess) = (more, less);
		} while (!IsIdle(runtime));

		return (_More, _Less);
	}

	[Theory]
	[InlineData(0.05, 20, AxisMode.Signed)]
	[InlineData(0.25, 4, AxisMode.Signed)]
	[InlineData(1.0, 1, AxisMode.Signed)]
	[InlineData(0.1, 10, AxisMode.Unsigned)]
	public void FromOneEndToTheOther_ThereIsAPressForEachStep(double every, int count, AxisMode mode)
	{
		Stick.SetAxisValue(Axis.X, mode == AxisMode.Unsigned ? 0.0 : -1.0);
		using var runtime = Build(Stick.BindAxis(Axis.X).WithMode(mode).RouteSteps(Options(every)));
		Assert.Equal((0, 0), Presses(runtime));
		Assert.Equal((count, 0), Presses(runtime, 1.0));
		Assert.Equal((0, count), Presses(runtime, mode == AxisMode.Unsigned ? 0.0 : -1.0));
	}

	[Fact]
	public void ATremblingAxis_PressesNothing()
	{
		using var runtime = Build(Stick.BindAxis(Axis.X).RouteSteps(Options(0.1)));
		Presses(runtime, 0.0);
		// The step is 0.2 wide, so its edge is at 0.1, and the margin is 0.02.
		Assert.Equal((0, 0), Presses(runtime, 0.11));
		Assert.Equal((1, 0), Presses(runtime, 0.13));
		for (var round = 0; round < 5; round++)
		{
			Assert.Equal((0, 0), Presses(runtime, 0.09));
			Assert.Equal((0, 0), Presses(runtime, 0.13));
		}

		Assert.Equal((0, 1), Presses(runtime, 0.07));
	}

	[Fact]
	public void APressAndThePauseAfterIt_LastAsLongAsSaid()
	{
		using var runtime = Build(Stick.BindAxis(Axis.X).RouteSteps(Options(0.1) with { PulseDuration = Ms(20.0) }));
		Presses(runtime, 0.0);
		Stick.SetAxisValue(Axis.X, 0.4);
		runtime.ProcessFrame();
		for (var press = 0; press < 2; press++)
		{
			Assert.True(Output.GetButtonState(1));
			Run(runtime, 16.0);
			Assert.True(Output.GetButtonState(1));
			Run(runtime, 4.0);
			Assert.False(Output.GetButtonState(1));
			Run(runtime, 20.0);
		}

		Assert.False(Output.GetButtonState(1));
	}

	[Fact]
	public void TurningAround_LetsWhatIsStillToComeBeForgotten()
	{
		using var runtime = Build(Stick.BindAxis(Axis.X).RouteSteps(Options(0.1)));
		Presses(runtime, -1.0);
		Stick.SetAxisValue(Axis.X, 1.0);
		runtime.ProcessFrame();
		// One is down by now, nine are waiting.
		var (more, less) = Presses(runtime, -1.0);
		Assert.Equal(1, less - more + (more == 0 ? 0 : 1));
	}

	[Fact]
	public void OnlyOneDirection_AndTheOtherOneIsNotWaitedFor()
	{
		using var runtime = Build(Stick.BindAxis(Axis.X).RouteSteps(new() { More = Output.BindButton(1), Every = 0.25 }));
		Presses(runtime, 1.0);
		Assert.Equal((0, 0), Presses(runtime, -1.0));
		Assert.Equal((4, 0), Presses(runtime, 1.0));
	}

	[Fact]
	public void WhereItIs_WhenItsDeviceComesBackOrAPauseEnds_IsNoStep()
	{
		using var runtime = Build(Stick.BindAxis(Axis.X).RouteSteps(Options(0.1)));
		Presses(runtime, -1.0);
		runtime.Pause();
		Stick.SetAxisValue(Axis.X, 0.0);
		runtime.Resume();
		Assert.Equal((0, 0), Presses(runtime));
		runtime.SetDevice(Stick.DeviceId, null);
		Assert.Equal((0, 0), Presses(runtime));
		PlugInStick(runtime, 1.0);
		Assert.Equal((0, 0), Presses(runtime));
		Assert.Equal((0, 1), Presses(runtime, 0.8));
	}

	/// <summary>A mode that takes the axis for something else also takes its steps.</summary>
	[Fact]
	public void AModeThatUsesTheAxis_HidesTheSteps()
	{
		using var runtime = Build(Options(
			Stick.BindAxis(Axis.X).RouteSteps(Options(0.1)),
			Stick.BindAxis(Axis.X).RouteTo(OutX).In("mode"),
			Stick.BindButton(8).UseLayer(Mode)) with { Layers = [new("mode") { HideSameSource = true }] });
		Presses(runtime, 0.0);
		Stick.PressButton(8);
		Assert.Equal((0, 0), Presses(runtime, 1.0));
		Stick.ReleaseButton(8);
		Assert.Equal((0, 0), Presses(runtime));
	}

	[Fact]
	public void WhatCantWork_IsRefused()
	{
		foreach (var options in (AxisStepsOptions[])[new(), Options(0.0), Options(1.5), Options(0.1) with { Margin = -1 }, Options(0.1) with { PulseDuration = TimeSpan.Zero }])
		{
			Assert.Throws<InvalidOperationException>(() => Build(Stick.BindAxis(Axis.X).RouteSteps(options)));
		}
	}
}
