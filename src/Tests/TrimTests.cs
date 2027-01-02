namespace SharpSticks.Tests;

public sealed class TrimTests : AxisFeaturesFixture
{
	private const int Hold = 1, More = 2, Less = 3, Back = 4;

	private Trim Of(double overMs = 0.0) => new()
	{
		Hold = Stick.BindButton(Hold), More = Stick.BindButton(More), Less = Stick.BindButton(Less), BackToZero = Stick.BindButton(Back),
		Step = 0.05, PerSecond = 0.5, Over = Ms(overMs), Id = "t",
	};

	private IConfigurableRoute Route(Trim trim) => Stick.BindAxis(Axis.X).RouteTo(OutX, modifier: trim);

	[Fact]
	public void HoldingAPosition_KeepsIt_AndTheStickCountsFromItsCenterAgain()
	{
		using var runtime = Build(Route(Of()));
		Assert.Equal(0.4, Move(runtime, 0.4), 4);
		Assert.Equal(0.4, Press(runtime, Hold), 4);
		// On its way back nothing moves. What is once given up counts again.
		Assert.Equal(0.4, Move(runtime, 0.1), 4);
		Assert.Equal(0.6, Move(runtime, 0.3), 4);
		Assert.Equal(0.4, Move(runtime, 0.0), 4);
		Assert.Equal(0.2, Move(runtime, -0.2), 4);
		// Held again, from there.
		Assert.Equal(0.2, Press(runtime, Hold), 4);
		Assert.Equal(0.2, Move(runtime, 0.0), 4);
		Assert.Equal(0.2, Press(runtime, Hold), 4);
		Assert.True(IsIdle(runtime));
	}

	[Fact]
	public void PastTheCenter_TheStickCountsAtOnce()
	{
		using var runtime = Build(Route(Of()));
		Move(runtime, 0.5);
		Press(runtime, Hold);
		Assert.Equal(0.3, Move(runtime, -0.2), 4);
	}

	[Fact]
	public void APress_IsOneStep_AndHeldItGoesOn()
	{
		using var runtime = Build(Route(Of()));
		Frame(runtime);
		Assert.Equal(0.05, Press(runtime, More), 4);
		Assert.Equal(0.1, Press(runtime, More), 4);
		Assert.Equal(0.05, Press(runtime, Less), 4);
		Stick.PressButton(Less);
		Assert.Equal(0.0, Frame(runtime), 4);
		Assert.Equal(0.0, Run(runtime, 400.0), 4);
		Assert.False(IsIdle(runtime));
		Assert.Equal(-0.25, Run(runtime, 500.0), 4);
		Stick.ReleaseButton(Less);
		Assert.Equal(-0.25, Run(runtime, 1e-3), 3);
		Assert.Equal(-0.25, Run(runtime, 500.0), 3);
		Assert.True(IsIdle(runtime));
	}

	[Fact]
	public void AChange_TakesItsTime()
	{
		using var runtime = Build(Route(Of(200.0)));
		Frame(runtime);
		Assert.Equal(0.0, Press(runtime, More), 4);
		Assert.Equal(0.025, Run(runtime, 100.0), 4);
		// Holding it is at once: it is there already.
		Assert.Equal(0.05, Run(runtime, 100.0), 4);
		Move(runtime, 0.4);
		Assert.Equal(0.45, Press(runtime, Hold), 4);
		Assert.Equal(0.45, Press(runtime, Back), 4);
		// The stick is still at 0.4, and then counts as it is.
		Assert.Equal(0.425, Run(runtime, 100.0), 4);
		Assert.Equal(0.4, Run(runtime, 100.0), 4);
		Assert.True(IsIdle(runtime));
	}

	[Fact]
	public void ItNeverGoesPastTheEnd()
	{
		using var runtime = Build(Route(Of() with { Step = 0.7 }));
		Frame(runtime);
		Press(runtime, More);
		Press(runtime, More);
		Assert.Equal(0.3, Press(runtime, Less), 4);
	}

	[Fact]
	public void AButtonThatIsDownAlready_IsNoPress()
	{
		Stick.PressButton(More);
		using var runtime = Build(Route(Of()));
		Assert.Equal(0.0, Run(runtime, 1000.0), 4);
		Stick.ReleaseButton(More);
		Frame(runtime);
		Assert.Equal(0.05, Press(runtime, More), 4);

		runtime.SetDevice(Stick.DeviceId, null);
		Assert.Equal(0.05, Frame(runtime), 4);
		PlugInStick(runtime, 0.0, More);
		Assert.Equal(0.05, Run(runtime, 1000.0), 4);
	}

	[Theory, InlineData(false), InlineData(true)]
	public void ItStays_DuringAPauseAndInAnotherMode(bool isPause)
	{
		using var runtime = Build(Route(Of()), Stick.BindAxis(Axis.Y).RouteTo(OutX).In("mode"), Stick.BindButton(8).UseLayer(Mode));
		Frame(runtime);
		Press(runtime, More);
		Stick.PressButton(More);
		Frame(runtime);
		Assert.Equal(0.1, X, 4);
		if (isPause)
		{
			runtime.Pause();
			Assert.Equal(0.1, X, 4);
			Fakes.TimeSource.Advance(Ms(5000.0));
			runtime.Resume();
		}
		else
		{
			Stick.PressButton(8);
			Assert.Equal(0.0, Run(runtime, 5000.0), 4);
			Stick.ReleaseButton(8);
			Frame(runtime);
		}

		// Nobody has held it all this time.
		Assert.Equal(0.1, X, 4);
		Assert.Equal(0.1, Run(runtime, 1000.0), 4);
	}

	[Fact]
	public void AnotherStateOfTheProfile_GoesOn_AlsoWhileAButtonIsHeld()
	{
		using var old = Build(Route(Of()));
		Move(old, 0.3);
		Press(old, Hold);
		Stick.PressButton(More);
		Frame(old);
		Run(old, 600.0);
		Assert.Equal(0.45, X, 3);
		using var next = Build(Route(Of() with { Step = 0.1, PerSecond = 1.0 }));
		TakeOver(next, old);
		Assert.Equal(0.45, X, 3);
		Assert.Equal(0.55, Run(next, 100.0), 3);
		Stick.ReleaseButton(More);
		Assert.Equal(0.55, Move(next, 0.0), 3);
	}

	[Fact]
	public void ItsNumbers_ChangeWhileItRuns_WithoutAJump()
	{
		using var runtime = Build(Route(Of()));
		Frame(runtime);
		Press(runtime, More);
		Assert.True(runtime.LiveTuning!.TryTune("t", Of(100.0) with { Step = 0.2 }));
		Assert.Equal(0.05, Frame(runtime), 4);
		Press(runtime, More);
		Assert.Equal(0.25, Run(runtime, 100.0), 4);
	}

	[Fact]
	public void WrongNumbers_AreRefused()
	{
		foreach (var trim in (Trim[])[new() { Step = -0.1 }, new() { Step = 1.1 }, new() { PerSecond = double.NaN }, new() { PerSecond = -1 }, new() { Over = Ms(-1) }])
		{
			Assert.Throws<InvalidOperationException>(() => Build(Route(trim)));
		}
	}
}
