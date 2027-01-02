namespace SharpSticks.Tests;

public sealed class AxisEndsTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();

	public void Dispose() => _Fakes.Dispose();

	[Fact]
	public void AStickWithACenter_HasTwoSides()
	{
		var ends = new AxisEnds { Lowest = -0.9, Rest = 0.1, Highest = 0.8 };
		Assert.True(ends.HasCenter);
		foreach (var (travel, value) in (ReadOnlySpan<(double, double)>)[(-1, -1), (-0.9, -1), (-0.4, -0.5), (0.1, 0), (0.45, 0.5), (0.8, 1), (1, 1)])
		{
			Assert.Equal(value, ends.Stretch(travel), 9);
		}
	}

	[Fact]
	public void AnAxisThatRestsAtAnEnd_IsOneLine()
	{
		var ends = new AxisEnds { Lowest = -0.8, Rest = -0.75, Highest = 0.8 };
		Assert.False(ends.HasCenter);
		Assert.Equal([-1.0, -0.5, 0.0, 1.0], ((double[])[-0.8, -0.4, 0.0, 0.8]).Select(travel => Math.Round(ends.Stretch(travel), 9)));
		// The same if nobody knows where it rests.
		var unknown = ends with { Rest = null };
		Assert.Equal((null, -0.5), (unknown.FindFault(), Math.Round(unknown.Stretch(-0.4), 9)));
	}

	[Fact]
	public void WrongOnes_AreRefused()
	{
		var axis = new AxisBinding(1, Axis.X);
		Assert.Throws<ArgumentException>(() => axis.WithEnds(-1.1, 0, 1));
		Assert.Throws<ArgumentException>(() => axis.WithEnds(0, 0, 0.05));
		Assert.Throws<ArgumentException>(() => axis.WithEnds(-0.5, 0.6, 0.5));
		Assert.Throws<ArgumentException>(() => axis.WithEnds(double.NaN, 0, 0.5));
	}

	/// <summary>Before the mode, the direction and the deadzone, in a device as in the simulator of a graph.</summary>
	[Theory]
	[InlineData(AxisMode.Signed, false, 0.0, 0.45, 0.5)]
	[InlineData(AxisMode.Signed, true, 0.0, 0.45, -0.5)]
	[InlineData(AxisMode.Signed, false, 0.2, 0.17, 0.0)]
	[InlineData(AxisMode.Unsigned, false, 0.0, 0.45, 0.75)]
	[InlineData(AxisMode.Unsigned, true, 0.0, 0.8, 0.0)]
	public void EverythingElse_ComesAfterIt(AxisMode mode, bool invert, double deadzone, double travel, double value)
	{
		var stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).ReadingTravel().Build();
		var output = _Fakes.AddOutputDevice().AddAxis(Axis.X).Build();
		var axis = (stick.BindAxis(Axis.X) with { Mode = mode, Invert = invert, Deadzone = deadzone }).WithEnds(-0.9, 0.1, 0.8);
		using var runtime = _Fakes.BuildRuntime(new() { Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [axis.RouteTo(output.BindAxis(Axis.X))] });
		stick.SetAxisValue(Axis.X, travel);
		runtime.ProcessFrame();
		Assert.Equal(value, output.GetAxisValue(Axis.X), 4);
		Assert.Equal(value, new AxisSimulator(axis.RouteTo(output.BindAxis(Axis.X))).Step(travel, TimeSpan.Zero), 9);
	}

	[Fact]
	public void WithoutItsDevice_ItRestsWhereItWasMeasured()
	{
		var axis = new AxisBinding(1, Axis.Z);
		Assert.Equal(0.0, axis.WithEnds(-0.9, 0.1, 0.8).NeutralValue, 9);
		Assert.Equal(-1.0, axis.WithEnds(-0.8, -0.8, 0.8).NeutralValue, 9);
		Assert.Equal(1.0, axis.WithEnds(-0.8, -0.8, 0.8).FallbackTo(AxisDefault.Max).NeutralValue, 9);
		Assert.NotEqual(axis, axis.WithEnds(-0.8, 0, 0.8));
		Assert.Equal(axis.WithEnds(-0.8, 0, 0.8), axis.WithEnds(-0.8, 0, 0.8));
	}
}
