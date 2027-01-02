namespace SharpSticks.Tests;

public sealed class MovedAxisTests : AxisFeaturesFixture
{
	private MovedAxis ByStick => new() { MovedBy = Stick.BindAxis(Axis.X), BackToStart = Stick.BindButton(3), FullTravel = Ms(1000.0), Start = -0.5, Id = "m" };
	private MovedAxis ByButtons => new() { More = Stick.BindButton(1), Less = Stick.BindButton(2), FullTravel = Ms(1000.0) };

	[Fact]
	public void TheStick_IsItsSpeed_AndThenItStays()
	{
		using var runtime = Build(ByStick.RouteTo(OutX));
		Assert.Equal(-0.5, Frame(runtime), 4);
		Assert.True(IsIdle(runtime));
		Move(runtime, 0.5);
		Assert.False(IsIdle(runtime));
		Assert.Equal(-0.3, Run(runtime, 200.0), 4);
		Move(runtime, 0.0);
		Assert.Equal(-0.3, Run(runtime, 5000.0), 4);
		Assert.True(IsIdle(runtime));
		Move(runtime, -1.0);
		Assert.Equal(-1.0, Run(runtime, 1000.0), 4);
		// It is at its end, so nothing more can happen.
		Assert.True(IsIdle(runtime));
		Move(runtime, 1.0);
		Assert.Equal(-0.8, Run(runtime, 100.0), 4);
		Assert.Equal(-0.5, Press(runtime, 3), 4);
	}

	[Fact]
	public void Buttons_MoveItBetweenItsEnds()
	{
		using var runtime = Build((ByButtons with { Lowest = -0.2, Highest = 0.4 }).RouteTo(OutX));
		Frame(runtime);
		Stick.PressButton(1);
		Frame(runtime);
		Assert.Equal(0.2, Run(runtime, 100.0), 4);
		Stick.PressButton(2);
		Frame(runtime);
		Assert.Equal(0.2, Run(runtime, 300.0), 4);
		Stick.ReleaseButton(2);
		Frame(runtime);
		Assert.Equal(0.4, Run(runtime, 300.0), 4);
		Stick.ReleaseButton(1);
		Stick.PressButton(2);
		Frame(runtime);
		Assert.Equal(-0.2, Run(runtime, 1000.0), 4);
	}

	[Fact]
	public void ItStays_WhileItsDeviceIsGoneAndDuringAPause()
	{
		using var runtime = Build(ByStick.RouteTo(OutX));
		Move(runtime, 1.0);
		Assert.Equal(-0.3, Run(runtime, 100.0), 4);
		runtime.Pause();
		Fakes.TimeSource.Advance(Ms(3000.0));
		runtime.Resume();
		Assert.Equal(-0.3, X, 4);
		runtime.SetDevice(Stick.DeviceId, null);
		Frame(runtime);
		Assert.Equal(-0.3, Run(runtime, 500.0), 1);
		var at = X;
		Assert.Equal(at, Run(runtime, 500.0), 6);
	}

	[Theory]
	[InlineData(false, true)]
	[InlineData(true, true)]
	[InlineData(false, false)]
	public void AnotherStateOfTheProfile_GoesOnFromThere(bool isOtherProcess, bool hasName)
	{
		var axis = hasName ? ByStick : ByStick with { Id = null };
		using var old = Build(axis.RouteTo(OutX));
		Move(old, 1.0);
		Run(old, 400.0);
		Move(old, 0.0);
		Assert.Equal(0.3, X, 4);
		using var next = Build(Options((axis with { Highest = 0.2, FullTravel = Ms(500.0), Start = 0.0 }).RouteTo(OutX)) with { KeepOutputValues = true });
		TakeOver(next, old, isOtherProcess);
		// Only its new end moves it.
		Assert.Equal(0.2, X, 4);
		Move(next, -1.0);
		Assert.Equal(-0.2, Run(next, 100.0), 4);
	}

	[Fact]
	public void ItsNumbers_ChangeWhileItRuns_WithoutAJump()
	{
		using var runtime = Build(ByStick.RouteTo(OutX));
		Move(runtime, 1.0);
		Run(runtime, 100.0);
		Assert.True(runtime.LiveTuning!.TryTune("m", (ByStick with { FullTravel = Ms(2000.0), Start = 0.9 }).ForTuning()));
		Assert.Equal(-0.3, Frame(runtime), 4);
		Assert.Equal(-0.2, Run(runtime, 100.0), 4);
		Assert.False(runtime.LiveTuning!.TryTune("m", (ByStick with { FullTravel = TimeSpan.Zero }).ForTuning()) && Frame(runtime) != X);
	}

	[Fact]
	public void WhatCantWork_IsRefused()
	{
		foreach (var axis in (MovedAxis[])[new(), ByStick with { FullTravel = TimeSpan.Zero }, ByStick with { Start = 2.0 }, ByStick with { Lowest = 0.5, Highest = 0.5 }])
		{
			Assert.Throws<InvalidOperationException>(() => Build(axis.RouteTo(OutX)));
		}
	}
}
