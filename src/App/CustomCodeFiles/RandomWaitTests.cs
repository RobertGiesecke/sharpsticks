namespace Globals.Extensions.Tests;

public sealed class RandomWaitTests
{
	[Fact]
	public void TheButtonIsHeldForATimeBetweenTheLimits()
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick").AddButtons(1).Build();
		var output = fakes.AddOutputDevice().AddButtons(1).Build();
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "Test",
			ConnectedDevices = fakes.InputDevices,
			Routes =
			[
				stick.BindButton(1).ComplexRoute(new()
				{
					OnPress =
					[
						output.BindButton(1).Press(),
						new RandomWait { Shortest = TimeSpan.FromMilliseconds(50), Longest = TimeSpan.FromMilliseconds(100) },
						output.BindButton(1).Release(),
					],
				}),
			],
		});

		stick.PressButton(1);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));
		Assert.True(output.GetButtonState(1));

		// 49 ms after the press, and then 100 ms after it.
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(49));
		Assert.True(output.GetButtonState(1));
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(51));
		Assert.False(output.GetButtonState(1));
	}
}
