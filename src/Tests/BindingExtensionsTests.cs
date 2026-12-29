namespace SharpSticks.Tests;

public sealed class BindingExtensionsTests
{
	private static readonly DeclaredInputDevice Stick = new() { DeviceId = 3, Identity = new() { ProductName = "Stick", ProductGuid = Guid.Empty } };
	private static readonly DeclaredOutputDevice Output = new(2, 8, [Axis.X]);

	[Fact]
	public void DeclaredDevices_CanBeBound()
	{
		Assert.Equal(new(3, Axis.Y), Stick.BindAxis(Axis.Y));
		Assert.Equal(new(3, 4), Stick.BindButton(4));
		Assert.Equal(new(3, 1, HatDirection.Left), Stick.BindHat(1, HatDirection.Left));
		Assert.Equal(new(2, Axis.X), Output.BindAxis(Axis.X));
		Assert.Equal(new(2, 5), Output.BindButton(5));
	}

	[Fact]
	public void ModeAndDeadzone_KeepTheRest()
	{
		var axis = Stick.BindAxis(Axis.Slider1).Invert().FallbackTo(AxisDefault.Max).WithMode(AxisMode.Unsigned).WithDeadzone(0.2);

		Assert.Equal(new(3, Axis.Slider1, AxisMode.Unsigned, Invert: true, Deadzone: 0.2), axis);
		Assert.Equal(1.0, axis.Neutral);
		Assert.Same(axis, axis.WithMode(AxisMode.Unsigned));
	}

	[Fact]
	public void OfAGroup_ChangesEachAxis()
	{
		var group = Stick.BindAxis(Axis.X).GroupWith(Stick.BindAxis(Axis.Y).Invert());

		AxisBinding[] expected = [new(3, Axis.X, AxisMode.Unsigned, Deadzone: 0.1), new(3, Axis.Y, AxisMode.Unsigned, Invert: true, Deadzone: 0.1)];
		Assert.Equal(expected, group.WithMode(AxisMode.Unsigned).WithDeadzone(0.1).SourceAxes);
		Assert.Equal(expected, group.WithDeadzone(0.1).WithAxisMode(AxisMode.Unsigned).SourceAxes);
	}
}
