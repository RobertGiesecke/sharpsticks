namespace Globals.Extensions.Tests;

public sealed class ChordTests
{
	private static readonly TimeSpan _Frame = TimeSpan.FromMilliseconds(10);

	[Fact]
	public void OneButtonHoldsTwo()
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick").AddButtons(1).Build();
		var output = fakes.AddOutputDevice().AddButtons(3).Build();
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "Test",
			ConnectedDevices = fakes.InputDevices,
			Routes =
			[
				// One macro when the button goes down, and another when it comes up.
				stick.BindButton(1).ComplexRoute(new()
				{
					OnPress = [new Chord { Buttons = [output.BindButton(1), output.BindButton(3)] }],
					OnRelease = [new Chord { Buttons = [output.BindButton(1), output.BindButton(3)], Release = true }],
				}),
			],
		});

		stick.PressButton(1);
		runtime.ProcessFrame(_Frame);
		Assert.True(output.GetButtonState(1));
		Assert.False(output.GetButtonState(2));
		Assert.True(output.GetButtonState(3));

		stick.ReleaseButton(1);
		runtime.ProcessFrame(_Frame);
		Assert.False(output.GetButtonState(1));
		Assert.False(output.GetButtonState(3));
	}
}
