namespace Globals.Extensions.Tests;

public sealed class BlinkingTests
{
	[Fact]
	public void TheProfileSaysHowLong()
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddButtons(1).Build();
		var output = fakes.AddOutputDevice().AddButtons(1).Build();
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "Test",
			ConnectedDevices = fakes.InputDevices,
			Defaults = [new BlinkTimes { PressedMs = 50 }],
			Routes = [new Blinking { Button = stick.BindButton(1) }.RouteTo(output.BindButton(1))],
		});

		stick.PressButton(1);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));
		Assert.True(output.GetButtonState(1));

		runtime.ProcessFrame(TimeSpan.FromMilliseconds(60));
		Assert.False(output.GetButtonState(1));
	}
}
