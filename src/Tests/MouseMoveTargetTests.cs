namespace SharpSticks.Tests;

/// <summary>Buttons that move the mouse for as long as they are held.</summary>
public sealed class MouseMoveTargetTests : MacroTestSetup
{
	private (int X, int Y) Moved => (Synthesizer.Events.Sum(static e => e.Dx), Synthesizer.Events.Sum(static e => e.Dy));

	[Theory]
	[InlineData(MouseMoveDirection.Right, 500, 0)]
	[InlineData(MouseMoveDirection.Left, -500, 0)]
	[InlineData(MouseMoveDirection.Up, 0, -500)]
	[InlineData(MouseMoveDirection.Down, 0, 500)]
	[InlineData(MouseMoveDirection.UpRight, 353, -353)]
	[InlineData(MouseMoveDirection.DownLeft, -353, 353)]
	public void TheSameSpeedInEveryDirection(MouseMoveDirection direction, int x, int y)
	{
		Start(Stick.BindButton(1).RouteToMouseMove(direction));
		Press();
		Assert.Equal(4, Runtime.ComputeWaitTimeoutMs());
		Run(1000);
		Assert.InRange(Moved.X, x - 1, x + 1);
		Assert.InRange(Moved.Y, y - 1, y + 1);
		Release();
		Synthesizer.Clear();
		Run(1000);
		Assert.Equal((0, 0), Moved);
		Assert.Equal(Timeout.Infinite, Runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void SlowOnesAddUpOverTheFrames()
	{
		Start(Stick.BindButton(1).RouteToMouseMove(MouseMoveDirection.Right, 10));
		Press();
		Run(1000);
		Assert.InRange(Moved.X, 9, 10);
		Assert.All(Synthesizer.Events, static e => Assert.Equal(1, e.Dx));
	}

	[Fact]
	public void TwoAddUpAndOppositesStandStill()
	{
		Start(
			Stick.BindButton(1).RouteToMouseMove(MouseMoveDirection.Right, 100), Stick.BindButton(2).RouteToMouseMove(MouseMoveDirection.Down, 200),
			Stick.BindButton(3).RouteToMouseMove(MouseMoveDirection.Left, 100));
		Press();
		Press(2);
		Run(100);
		Assert.InRange(Moved.X, 9, 10);
		Assert.InRange(Moved.Y, 19, 20);
		Press(3);
		Synthesizer.Clear();
		Run(100);
		Assert.Equal(0, Moved.X);
	}

	[Fact]
	public void TheTimeInWhichAnOutputIsSentMovesNothing()
	{
		Start(Stick.BindButton(1).RouteToMouseMove(MouseMoveDirection.Right, 100), Stick.BindButton(2).RouteTo(Output.BindButton(1)));
		Press();
		((ISendingRuntime)Runtime).Send(new() { Control = Output.BindButton(1), After = TimeSpan.Zero });
		Run(1040);
		Assert.InRange(Moved.X, 0, 5);
	}

	[Fact]
	public void TheTimeOfAPauseMovesNothing()
	{
		Start(Stick.BindButton(1).RouteToMouseMove(MouseMoveDirection.Right));
		Press();
		Run(100);
		Runtime.Pause();
		Synthesizer.Clear();
		Fakes.TimeSource.Advance(Ms(5000));
		Runtime.Resume();
		Assert.Equal((0, 0), Moved);
		Pass(4);
		Assert.Equal((2, 0), Moved);
	}

	[Fact]
	public void AMacroCanHoldIt()
	{
		var right = MouseMoveTarget.Towards(MouseMoveDirection.Right, 1000);
		Start(new ButtonMacroRoute { Binding = Stick.BindButton(1), OnPress = [right.Press(), Macros.WaitFor(Ms(40)), right.Release()] });
		Press();
		Run(200);
		Assert.InRange(Moved.X, 39, 41);
	}
}