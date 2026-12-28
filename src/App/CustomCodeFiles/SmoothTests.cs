namespace Globals.Extensions.Tests;

public sealed class SmoothTests
{
	[Fact]
	public void TheAxisArrivesLater()
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick").AddAxis(Axis.X).Build();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).Build();
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "Test",
			ConnectedDevices = fakes.InputDevices,
			Routes =
			[
				stick.BindAxis(Axis.X).RouteTo(output.BindAxis(Axis.X), modifier: new Smooth { Delay = TimeSpan.FromMilliseconds(100) }),
			],
		});

		runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));
		stick.SetAxisValue(Axis.X, 1);

		// The clock is a fake too: this frame comes 100 ms after the last one, and the test doesn't wait for it.
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(100));
		Assert.Equal(0.632, output.GetAxisValue(Axis.X), 0.001);

		runtime.ProcessFrame(TimeSpan.FromSeconds(2));
		Assert.Equal(1, output.GetAxisValue(Axis.X), 0.001);
	}
}
