namespace SharpSticks.Tests;

public sealed class StartAxisOutputTests : AxisFeaturesFixture
{
	private RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> Held(params IConfigurableRoute[] routes) =>
		Options([Stick.BindAxis(Axis.X).RouteTo(OutX), ..routes]) with { AtStart = [OutX.StartAt(-1)], KeepOutputValues = true };

	[Fact]
	public void ItStays_UntilTheInputReallyMoves()
	{
		Stick.SetAxisValue(Axis.X, 0.3);
		using var runtime = Build(Held());
		Assert.Equal(-1.0, Run(runtime, 100.0), 4);
		Assert.Equal(-1.0, Move(runtime, 0.315), 4);
		Assert.Equal(0.33, Move(runtime, 0.33), 4);
		Assert.Equal(0.3, Move(runtime, 0.3), 4);
		Assert.True(IsIdle(runtime));
	}

	[Fact]
	public void ASlowMove_CountsToo()
	{
		using var runtime = Build(Held());
		Frame(runtime);
		for (var step = 1; step <= 30; step++)
		{
			Move(runtime, step * 0.001);
		}

		Assert.Equal(0.03, X, 4);
	}

	[Fact]
	public void AnotherMode_OrALostDevice_IsNoMove()
	{
		Lever.SetAxisValue(Axis.Z, 0.7);
		using var runtime = Build(Held(Lever.BindAxis(Axis.Z).RouteTo(OutX).In("mode"), Stick.BindButton(8).UseLayer(Mode)));
		Frame(runtime);
		Stick.PressButton(8);
		Assert.Equal(-1.0, Run(runtime, 20.0), 4);
		runtime.SetDevice(Lever.DeviceId, null);
		Assert.Equal(-1.0, Run(runtime, 20.0), 4);
		PlugInLever(runtime, 0.7);
		Assert.Equal(-1.0, Run(runtime, 20.0), 4);
		Lever.SetAxisValue(Axis.Z, 0.5);
		Assert.Equal(0.5, Frame(runtime), 4);
		Stick.ReleaseButton(8);
		Assert.Equal(0.0, Frame(runtime), 4);
	}

	[Fact]
	public void APause_LeavesItThere()
	{
		using var runtime = Build(Held());
		Frame(runtime);
		runtime.Pause();
		Assert.Equal(-1.0, X, 4);
		runtime.Resume();
		Assert.Equal(-1.0, X, 4);
		Assert.Equal(0.5, Move(runtime, 0.5), 4);
	}

	[Fact]
	public void ASmoothedOutput_GoesFromThereOverTime()
	{
		using var runtime = Build(Held() with { SmoothedOutputs = [OutX.Smoothed(Ms(50.0))] });
		Frame(runtime);
		Assert.Equal(-1.0, Move(runtime, 1.0), 2);
		Assert.Equal(1.0 - 2.0 * Math.Exp(-1.0), Run(runtime, 50.0), 2);
	}

	[Fact]
	public void AnAxisWithoutARoute_IsPutThereOnce()
	{
		using var runtime = Build(Options(Stick.BindButton(1).RouteTo(Output.BindButton(1))) with { AtStart = [Output.BindAxis(Axis.Z).StartAt(0.5)] });
		Frame(runtime);
		Assert.Equal(0.5, Output.GetAxisValue(Axis.Z), 4);
		Output.SetAxisValue(Axis.Z, 0.1);
		Frame(runtime);
		Assert.Equal(0.1, Output.GetAxisValue(Axis.Z), 4);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	public void AnotherStateOfTheProfile_OnlyHoldsWhatIsStillHeld(bool hasMoved, bool isOtherProcess)
	{
		Stick.SetAxisValue(Axis.X, 0.3);
		using var old = Build(Held());
		Frame(old);
		if (hasMoved)
		{
			Move(old, 0.5);
		}

		using var next = Build(Held());
		TakeOver(next, old, isOtherProcess);
		Assert.Equal(hasMoved ? 0.5 : -1.0, X, 4);
		Assert.Equal(0.9, Move(next, 0.9), 4);
	}

	[Fact]
	public void AddedWhileItRuns_ItWaitsForTheNextStart()
	{
		using var old = Build(Options(Stick.BindAxis(Axis.X).RouteTo(OutX)));
		Move(old, 0.4);
		using var next = Build(Held());
		TakeOver(next, old);
		Assert.Equal(0.4, X, 4);
	}

	[Fact]
	public void WhatCantWork_IsRefused()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => OutX.StartAt(1.1));
		Assert.Throws<InvalidOperationException>(() => Build(Options() with { AtStart = [OutX.StartAt(1), OutX.StartAt(0)] }));
		Assert.Throws<InvalidOperationException>(() => Build(Options() with { AtStart = [new() { Output = OutX, Position = 2 }] }));
	}
}
