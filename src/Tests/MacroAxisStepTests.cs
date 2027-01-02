namespace SharpSticks.Tests;

/// <summary>Steps that move an output axis. What changed last counts.</summary>
public sealed class MacroAxisStepTests : MacroTestSetup
{
	private double X => Output.GetAxisValue(Axis.X);
	private double Z => Output.GetAxisValue(Axis.Z);

	private ButtonMacroRoute Move(Axis axis, double position, double ms = 0, int button = 1, MacroReentry reentry = MacroReentry.QueueUntilDone) => new()
	{
		Binding = Stick.BindButton(button),
		Reentry = reentry,
		OnPress = [Output.BindAxis(axis).MoveTo(position, Ms(ms)), Log.Step("there")],
	};

	private AxisRoute Route => Stick.BindAxis(Axis.X).RouteTo(Output.BindAxis(Axis.X));

	private static void Near(double expected, double actual) => Assert.Equal(expected, actual, 0.001);

	[Fact]
	public void AtOnceAndStaysThere()
	{
		Start(Move(Axis.Z, 0.5));
		Assert.Equal("there", Press());
		Near(0.5, Z);
		Release();
		Run(100);
		Near(0.5, Z);
		Assert.Equal(Timeout.Infinite, Runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void OverTimeInSmallFrames()
	{
		Start(Move(Axis.Z, 1.0, 100));
		// The next step doesn't wait for it.
		Assert.Equal("there", Press());
		Near(0.0, Z);
		Assert.Equal(4, Runtime.ComputeWaitTimeoutMs());
		Pass(25);
		Near(0.25, Z);
		Pass(50);
		Near(0.75, Z);
		Pass(25);
		Near(1.0, Z);
		Pass(4);
		Assert.Equal(Timeout.Infinite, Runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void LeavesThePositionAtTheStart_AndNobodyGoesBackToIt()
	{
		AtStart = [Output.BindAxis(Axis.X).StartAt(-1.0), Output.BindAxis(Axis.Z).StartAt(-1.0)];
		Start(Route, Move(Axis.X, 1.0, 100), Move(Axis.Z, 1.0, 100, button: 2));
		Near(-1.0, X);
		Near(-1.0, Z);
		Press();
		Press(2);
		Pass(50);
		Near(0.0, X);
		Near(0.0, Z);
		Pass(50);
		Near(1.0, X);
		Near(1.0, Z);
		Stick.SetAxisValue(Axis.X, 0.5);
		Pass(4);
		Near(0.5, X);
	}

	[Fact]
	public void WaitsWhileAnOutputIsSent()
	{
		Start(Move(Axis.Z, 1.0, 100));
		Press();
		Pass(50);
		Near(0.5, Z);
		((ISendingRuntime)Runtime).Send(new() { Control = Output.BindAxis(Axis.Z), After = TimeSpan.Zero });
		Run(1100);
		Near(1.0, Z);
	}

	[Fact]
	public void StartsAtWhereTheRouteHasPutTheAxis()
	{
		Stick.SetAxisValue(Axis.X, -0.5);
		Start(Route, Move(Axis.X, 0.5, 100));
		Near(-0.5, X);
		Press();
		Near(-0.5, X);
		Pass(50);
		Near(0.0, X);
	}

	[Fact]
	public void TheRouteTakesOverWhenItsInputMoves()
	{
		Start(Route, Move(Axis.X, 0.8));
		Press();
		Near(0.8, X);
		// A stick that nobody touches trembles.
		Stick.SetAxisValue(Axis.X, 0.01);
		Pass(4);
		Near(0.8, X);
		Stick.SetAxisValue(Axis.X, 0.03);
		Pass(4);
		Near(0.03, X);
		Stick.SetAxisValue(Axis.X, 0.0);
		Pass(4);
		Near(0.0, X);
	}

	[Fact]
	public void SoDoesTheSecondInputOfAMergedAxis()
	{
		Start(Stick.BindAxis(Axis.X).MergeWith(Stick.BindAxis(Axis.Y), new() { OutputBinding = Output.BindAxis(Axis.X) }), Move(Axis.X, 0.8));
		Press();
		Near(0.8, X);
		Stick.SetAxisValue(Axis.Y, 0.4);
		Pass(4);
		Assert.NotEqual(0.8, X, 0.1);
	}

	[Fact]
	public void TheLastStepCounts()
	{
		Start(Move(Axis.Z, 1.0, 100), Move(Axis.Z, 0.0, button: 2));
		Press();
		Pass(40);
		Press(2);
		Near(0.0, Z);
		Pass(20);
		Near(0.0, Z);
	}

	[Fact]
	public void TwoAxesMoveTogetherAndGoOnAfterTheMacro()
	{
		Start(new ButtonMacroRoute
		{
			Binding = Stick.BindButton(1), Reentry = MacroReentry.CancelAndRestart,
			OnPress = [Output.BindAxis(Axis.Z).MoveTo(1.0, Ms(100)), Output.BindAxis(Axis.Y).MoveTo(-1.0, Ms(200))],
		});
		Tap();
		Pass(50);
		Near(0.5, Z);
		Near(-0.25, Output.GetAxisValue(Axis.Y));
		Pass(150);
		Near(1.0, Z);
		Near(-1.0, Output.GetAxisValue(Axis.Y));
	}

	[Fact]
	public void AMovementGoesOnWhenTheSetupIsChanged()
	{
		Start(Move(Axis.Z, 1.0, 100));
		Tap();
		Pass(50);
		ChangeTo(Move(Axis.Z, 1.0, 100));
		Near(0.5, Z);
		Pass(25);
		Near(0.75, Z);
	}

	[Fact]
	public void AModeThatWantsTheAxisGetsIt()
	{
		Start(Route, Move(Axis.X, 0.8), Stick.BindAxis(Axis.Y).RouteTo(Output.BindAxis(Axis.X)).In(Other), Stick.BindButton(2).UseLayer(Other));
		Stick.SetAxisValue(Axis.Y, -0.3);
		Pass(4);
		Press();
		Near(0.8, X);
		Press(2);
		Pass(4);
		Near(-0.3, X);
		// The step is forgotten then.
		Release(2);
		Pass(4);
		Near(0.0, X);
	}

	[Fact]
	public void AnAxisWithoutARouteStaysThroughAMode()
	{
		Start(Move(Axis.Z, 0.5), Stick.BindButton(2).UseLayer(Other));
		Tap();
		Press(2);
		Pass(4);
		Near(0.5, Z);
	}

	[Fact]
	public void APauseLetsGoAndItComesBack()
	{
		WhilePaused = [new() { Output = Output.BindAxis(Axis.Y), Position = BlockedAxisOutput.At(-1) }];
		Start(Route, Move(Axis.X, 0.8), Move(Axis.Z, 0.5, button: 2), Move(Axis.Y, 0.25, button: 3));
		Tap();
		Tap(2);
		Tap(3);
		Runtime.Pause();
		Near(0.0, X);
		Near(0.0, Z);
		Near(-1.0, Output.GetAxisValue(Axis.Y));
		Runtime.Resume();
		Near(0.8, X);
		Near(0.5, Z);
		Near(0.25, Output.GetAxisValue(Axis.Y));
	}

	[Fact]
	public void APauseInTheMiddleEndsTheMovement()
	{
		Start(Move(Axis.Z, 1.0, 100));
		Press();
		Pass(50);
		Runtime.Pause();
		Fakes.TimeSource.Advance(Ms(1000));
		Runtime.Resume();
		Near(0.5, Z);
		Run(200);
		Near(0.5, Z);
	}

	[Fact]
	public void AChangeOfTheSetupMovesNothing()
	{
		Start(Route, Move(Axis.X, 0.8), Move(Axis.Z, 0.5, button: 2));
		Tap();
		Tap(2);
		ChangeTo(Route, Move(Axis.X, 0.1), Move(Axis.Z, 0.2, button: 2));
		Near(0.8, X);
		Near(0.5, Z);
		Stick.SetAxisValue(Axis.X, 0.3);
		Pass(4);
		Near(0.3, X);
		// Nothing moves these any more, so nobody could bring them back.
		ChangeTo(Route);
		Near(0.3, X);
		ChangeTo(Route, Move(Axis.Z, 0.2));
	}

	[Fact]
	public void AnotherProcessGoesOnWithIt()
	{
		Start(Move(Axis.Z, 0.5));
		Tap();
		var handover = ((IHandoverRuntime)Runtime).CaptureHandover();
		Output.SetAxisValue(Axis.Z, 0);
		Runtime = Make(Move(Axis.Z, 0.5));
		((IHandoverRuntime)Runtime).TakeOver(handover);
		Near(0.5, Z);
	}

	[Fact]
	public void ASmoothedAxisIsSmoothHereToo()
	{
		SmoothedOutputs = [Output.BindAxis(Axis.X).Smoothed(Ms(80))];
		Start(Route, Move(Axis.X, 1.0));
		Press();
		Pass(4);
		Assert.InRange(X, 0.001, 0.9);
		Run(2000);
		Near(1.0, X);
		Stick.SetAxisValue(Axis.X, 0.5);
		Pass(4);
		Assert.InRange(X, 0.9, 1.0);
		Run(2000);
		Near(0.5, X);
	}

	[Fact]
	public void AllocatesNothing()
	{
		Start(Route, Move(Axis.X, 1.0, 40), Move(Axis.Z, -1.0, 40, 2));
		Tap();
		Tap(2);
		Run(100);
		var before = AllocatedBytes.Start();
		for (var round = 0; round < 50; round++)
		{
			Stick.SetButtonState(1, round % 2 == 0);
			Stick.SetButtonState(2, round % 2 == 0);
			Stick.SetAxisValue(Axis.X, round % 3 * 0.1);
			for (var frame = 0; frame < 12; frame++)
			{
				Pass(4);
			}
		}

		Assert.Equal(0, AllocatedBytes.Since(before));
	}
}