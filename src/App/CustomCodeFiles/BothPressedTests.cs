namespace Globals.Extensions.Tests;

public sealed class BothPressedTests
{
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
