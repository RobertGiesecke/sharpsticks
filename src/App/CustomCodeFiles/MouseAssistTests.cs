namespace Globals.Extensions.Tests;

public sealed class MouseAssistTests
{
	private static readonly TimeSpan _Frame = TimeSpan.FromMilliseconds(10);

	[Fact]
	public void TheMousePushesTheAxisAwayFromTheStick()
	{
		// 1. The devices. They only exist in this test.
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick").AddAxis(Axis.X).Build();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).Build();

		// 2. A profile with one route: the stick through the modifier to the output.
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "Test",
			ConnectedDevices = fakes.InputDevices,
			Routes =
			[
				stick.BindAxis(Axis.X).RouteTo(output.BindAxis(Axis.X), modifier: new MouseAssist
				{
					MouseDelta = Mouse.X.AsDelta(countsPerUnit: 1000),
					Limit = 0.5,
				}),
			],
		});

		// 3. The stick alone.
		stick.SetAxisValue(Axis.X, 0.25);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(0.25, output.GetAxisValue(Axis.X), 0.0001);

		// 4. The mouse moves 300 of 1000 counts, on top of the stick.
		fakes.HostInput.Mouse.Move(300, 0);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(0.55, output.GetAxisValue(Axis.X), 0.0001);

		// 5. The mouse rests, and what it added stays.
		runtime.ProcessFrame(_Frame);
		Assert.Equal(0.55, output.GetAxisValue(Axis.X), 0.0001);

		// 6. The mouse moves on, but only up to the limit of 0.5.
		fakes.HostInput.Mouse.Move(900, 0);
		runtime.ProcessFrame(_Frame);
		Assert.Equal(0.75, output.GetAxisValue(Axis.X), 0.0001);
	}
}
