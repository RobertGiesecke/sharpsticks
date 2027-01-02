namespace SharpSticks.Tests;

/// <summary>
/// An extension that is already on a PC isn't built again when the library changes. What such packages have called so far has to stay as it is, with
/// these very parameters. Overloads and optional parameters help whoever builds, and not them.
/// </summary>
public sealed class BuiltExtensionTests
{
	[Theory]
	// In the code that the generator has written into them, for outputs that follow an axis.
	[InlineData(typeof(AxisSteps), nameof(AxisSteps.Between), typeof(double), typeof(double), typeof(double), typeof(double), typeof(double))]
	[InlineData(typeof(AxisSteps), nameof(AxisSteps.Nearest), typeof(double), typeof(double), typeof(double), typeof(ReadOnlySpan<double>))]
	[InlineData(typeof(StateExtensions), nameof(StateExtensions.InZone), typeof(IAxisSource), typeof(double), typeof(double), typeof(double))]
	public void WhatTheyCall_IsStillThere(Type type, string name, params Type[] parameters) => Assert.NotNull(type.GetMethod(name, parameters));

	[Fact]
	public void AZoneWithOnlyAMargin_IsTheSame()
	{
		var axis = new AxisBinding(0, Axis.X);
		Assert.Equal(axis.InZone(0.2, 0.6, (double?)0.05), axis.InZone(0.2, 0.6, 0.05));
	}
}
