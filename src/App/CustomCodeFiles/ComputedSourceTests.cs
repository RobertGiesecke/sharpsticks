namespace Globals.Extensions.Tests;

public sealed class ComputedSourceTests
{
	[Fact]
	public void TheAxisMovesWhileTheButtonIsHeld()
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddButtons(2).Build();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).Build();
		var rudder = new ButtonAxis
		{
			Left = stick.BindButton(1), Right = stick.BindButton(2), Ramp = TimeSpan.FromMilliseconds(200),
		};
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "Test",
			ConnectedDevices = fakes.InputDevices,
			Routes = [rudder.RouteTo(output.BindAxis(Axis.X))],
		});

		runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));
		stick.PressButton(2);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(100));
		Assert.Equal(0.5, output.GetAxisValue(Axis.X), 0.001);

		runtime.ProcessFrame(TimeSpan.FromMilliseconds(200));
		Assert.Equal(1, output.GetAxisValue(Axis.X), 0.001);
	}

	[Fact]
	public void TheButtonNeedsBoth()
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddButtons(2).Build();
		var output = fakes.AddOutputDevice().AddButtons(1).Build();
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "Test",
			ConnectedDevices = fakes.InputDevices,
			Routes = [new BothPressed { First = stick.BindButton(1), Second = stick.BindButton(2) }.RouteTo(output.BindButton(1))],
		});

		stick.PressButton(1);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));
		Assert.False(output.GetButtonState(1));

		stick.PressButton(2);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));
		Assert.True(output.GetButtonState(1));
	}
}
