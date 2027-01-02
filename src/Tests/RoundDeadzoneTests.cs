namespace SharpSticks.Tests;

public sealed class RoundDeadzoneTests : AxisFeaturesFixture
{
	private (double X, double Y) At(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime, double x, double y)
	{
		Stick.SetAxisValue(Axis.X, x);
		Stick.SetAxisValue(Axis.Y, y);
		runtime.ProcessFrame();
		return (Math.Round(X, 3), Math.Round(Output.GetAxisValue(Axis.Y), 3));
	}

	private Runtime<FakeJoystickDevice, FakeOutputDevice> Both(double inner, double outer, string? id = null)
	{
		var (x, y) = RoundDeadzone.ForBoth(Stick.BindAxis(Axis.X), Stick.BindAxis(Axis.Y), inner, outer);
		return Build(Stick.BindAxis(Axis.X).RouteTo(OutX, modifier: x with { Id = id }), Stick.BindAxis(Axis.Y).RouteTo(Output.BindAxis(Axis.Y), modifier: y with { Id = id }));
	}

	[Fact]
	public void ItCountsHowFarTheStickIs_InWhateverDirection()
	{
		using var runtime = Both(0.2, 0.9);
		Assert.Equal((0, 0), At(runtime, 0.14, 0.14));
		// Outside of the circle, both move, also the one that is less than the radius away.
		var (x, y) = At(runtime, 0.4, 0.1);
		Assert.InRange(x, 0.28, 0.31);
		Assert.Equal(x / 4.0, y, 2);
		Assert.Equal((-1, 0), At(runtime, -0.9, 0));
		Assert.Equal((1, -1), At(runtime, 1, -1));
	}

	[Fact]
	public void WithoutTheOtherAxis_ItIsAUsualDeadzone()
	{
		using var runtime = Build(Stick.BindAxis(Axis.X).RouteTo(OutX, modifier: new RoundDeadzone { OtherAxis = Lever.BindAxis(Axis.Z), Inner = 0.2 }));
		Lever.SetAxisValue(Axis.Z, 0.3);
		Assert.NotEqual(0.0, Move(runtime, 0.1));
		runtime.SetDevice(Lever.DeviceId, null);
		Assert.Equal(0.0, Frame(runtime), 4);
		Assert.Equal(0.5, Move(runtime, 0.6), 3);
	}

	[Fact]
	public void ItsNumbers_ChangeWhileItRuns_ForBothAxes()
	{
		using var runtime = Both(0.2, 1.0, "d");
		Assert.Equal((0, 0), At(runtime, 0.15, 0));
		Assert.True(runtime.LiveTuning!.TryTune("d", new RoundDeadzone { OtherAxis = Stick.BindAxis(Axis.X), Inner = 0.0 }));
		Assert.Equal((0.15, 0), At(runtime, 0.15, 0));
		Assert.Equal((0, 0.15), At(runtime, 0, 0.15));
		runtime.LiveTuning!.TryTune("d", new RoundDeadzone { OtherAxis = Stick.BindAxis(Axis.X), Inner = 0.5, Outer = 0.4 });
		Assert.Equal((0, 0.15), At(runtime, 0, 0.15));
	}

	[Fact]
	public void WhatCantWork_IsRefused()
	{
		foreach (var deadzone in (RoundDeadzone[])
			[new() { OtherAxis = Stick.BindAxis(Axis.Y), Inner = 1.0 }, new() { OtherAxis = Stick.BindAxis(Axis.Y), Inner = 0.5, Outer = 0.5 }, new() { OtherAxis = Stick.BindAxis(Axis.Y).WithMode(AxisMode.Unsigned) }])
		{
			Assert.Throws<InvalidOperationException>(() => Build(Stick.BindAxis(Axis.X).RouteTo(OutX, modifier: deadzone)));
		}
	}
}
