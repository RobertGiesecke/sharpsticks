namespace SharpSticks.Tests;

/// <summary>What a curve through points gives, and that it never does what its points don't say.</summary>
public sealed class PointsCurveTests
{
	private static PointsTable Table(PointsCurve curve)
	{
		Assert.Null(curve.FindFault());
		return new(curve);
	}

	private static IEnumerable<double> Inputs => Enumerable.Range(0, 2001).Select(static step => step / 1000.0 - 1.0);

	[Fact]
	public void Straight_GoesFromPointToPoint_AndStaysAtItsEnds()
	{
		var table = Table(new() { Points = [new(-0.8, -1), new(0, 0), new(0.5, 0.2), new(0.9, 1)] });
		foreach (var (input, output) in (ReadOnlySpan<(double, double)>)[(-1, -1), (-0.8, -1), (-0.4, -0.5), (0, 0), (0.25, 0.1), (0.5, 0.2), (0.7, 0.6), (0.9, 1), (1, 1)])
		{
			Assert.Equal(output, table.Read(input), 12);
		}
	}

	[Fact]
	public void Rounded_NeverLeavesTheTwoPointsItIsBetween()
	{
		var random = new Random(7);
		for (var round = 0; round < 200; round++)
		{
			double[] inputs = [.. Enumerable.Range(0, random.Next(2, 14)).Select(_ => Math.Round(random.NextDouble() * 2.0 - 1.0, 3)).Distinct().Order()];
			if (inputs.Length < 2)
			{
				continue;
			}

			ImmutableArray<CurvePoint> points = [..inputs.Select(input => new CurvePoint(input, Math.Round(random.NextDouble() * 2.0 - 1.0, 2)))];
			var table = Table(new() { Points = points, Rounded = true });
			foreach (var point in points)
			{
				Assert.Equal(point.Out, table.Read(point.In), 9);
			}

			for (var part = 0; part < points.Length - 1; part++)
			{
				var (from, to) = (points[part], points[part + 1]);
				var before = from.Out;
				for (var step = 1; step <= 50; step++)
				{
					var now = table.Read(from.In + (to.In - from.In) * step / 50.0);
					Assert.InRange(now, Math.Min(from.Out, to.Out) - 1e-9, Math.Max(from.Out, to.Out) + 1e-9);
					// And it doesn't go back on its way.
					Assert.True((now - before) * (to.Out - from.Out) >= -1e-9);
					before = now;
				}
			}
		}
	}

	[Fact]
	public void Rounded_HasNoCorner()
	{
		var table = Table(new() { Points = [default, new(0.4, 0.15), new(0.7, 0.5), new(1, 1)], Rounded = true, SameOnBothSides = true });
		foreach (var at in (ReadOnlySpan<double>)[0, 0.4, 0.7])
		{
			Assert.Equal((table.Read(at) - table.Read(at - 1e-5)) / 1e-5, (table.Read(at + 1e-5) - table.Read(at)) / 1e-5, 2);
		}
	}

	[Theory, InlineData(false), InlineData(true)]
	public void SameOnBothSides_IsTheOtherWayRoundBelowZero(bool rounded)
	{
		var table = Table(new() { Points = [new(0.1, 0), new(0.5, 0.3), new(1, 0.8)], SameOnBothSides = true, Rounded = rounded });
		Assert.Equal(0.0, table.Read(-0.05));
		Assert.All(Inputs, input => Assert.Equal(-table.Read(-input), table.Read(input), 12));
	}

	/// <summary>Each part is found at once, also where many points are close together and where they are closer than a place in the table.</summary>
	[Fact]
	public void TheTable_FindsEachPart()
	{
		ImmutableArray<CurvePoint> points =
			[new(-1, -1), new(-0.9999, 0.5), ..Enumerable.Range(0, 300).Select(static index => new CurvePoint(index * 0.00002, index % 2)), new(0.3, 0.1), new(1, 1)];
		var table = Table(new() { Points = points });
		foreach (var input in Inputs.Concat(Enumerable.Range(0, 700).Select(static step => step * 0.00001)).Concat(points.Select(static point => point.In)))
		{
			var part = Math.Min(points.Count(point => point.In <= input), points.Length - 1) - 1;
			var (from, to) = (points[part], points[part + 1]);
			Assert.Equal(from.Out + (to.Out - from.Out) * (input - from.In) / (to.In - from.In), table.Read(input), 6);
		}
	}

	[Fact]
	public void ADeadzone_IsACurve()
	{
		var table = Table(PointsCurve.Deadzone(-0.9, -0.1, 0.2, 0.8));
		Assert.Equal([-1.0, -1.0, -0.5, 0.0, 0.0, 0.5, 1.0, 1.0], ((double[])[-1, -0.9, -0.5, -0.1, 0.2, 0.5, 0.8, 1]).Select(input => Math.Round(table.Read(input), 9)));
		Assert.Equal(3, PointsCurve.Deadzone(-1, 0, 0, 1).Points.Length);
		Assert.Throws<ArgumentException>(static () => PointsCurve.Deadzone(-1, 0.2, 0.1, 1));
	}

	[Fact]
	public void WrongPoints_AreNamed()
	{
		Assert.Equal(0, new PointsCurve { Points = [new(0, 0)] }.FindFault()?.Index);
		Assert.Equal(0, new PointsCurve { Points = default }.FindFault()?.Index);
		Assert.Equal(1, new PointsCurve { Points = [new(0, 0), new(0, 1)] }.FindFault()?.Index);
		Assert.Equal(1, new PointsCurve { Points = [new(0, 0), new(0.5, double.NaN)] }.FindFault()?.Index);
		Assert.Equal(2, new PointsCurve { Points = [new(0, 0), new(0.5, 1), new(1.1, 1)] }.FindFault()?.Index);
		Assert.Equal(0, new PointsCurve { Points = [new(-0.1, 0), new(0.5, 1)], SameOnBothSides = true }.FindFault()?.Index);
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick").AddAxis(Axis.X).Build();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).Build();
		Assert.Contains("Point 2", Assert.Throws<InvalidOperationException>(() => fakes.BuildRuntime(new()
		{
			Name = "test", ConnectedDevices = fakes.InputDevices, Routes = [stick.BindAxis(Axis.X).RouteTo(output.BindAxis(Axis.X), modifier: new PointsCurve { Points = [new(0, 0), new(0, 1)] })],
		})).Message, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData(1.0, 1.0, 0.0, 1.0)]
	[InlineData(2.0, 1.0, 0.0, 1.0)]
	[InlineData(3.0, 0.7, 0.3, 0.9)]
	[InlineData(0.5, 1.0, 0.0, 1.0)]
	[InlineData(1.0, 0.5, 0.0, 0.6)]
	[InlineData(6.0, -1.0, 0.0, 1.0)]
	public void ToPoints_IsTheSameCurve_WithFewPoints(double exponent, double max, double linearShare, double saturation)
	{
		var curve = new AxisCurve { Exponent = exponent, Max = max, LinearShare = linearShare, Saturation = saturation, Id = "c" };
		var points = curve.ToPoints();
		Assert.Null(points.Id);
		Assert.InRange(points.Points.Length, 2, 12);
		double[] inputs = [..Inputs];
		var (expected, actual) = (new double[inputs.Length], new double[inputs.Length]);
		var route = new AxisBinding(1, Axis.X).RouteTo(new OutputAxisBinding(1, Axis.X));
		new AxisSimulator(route with { Modifier = curve with { Id = null } }).Sweep(inputs, expected);
		new AxisSimulator(route with { Modifier = points }).Sweep(inputs, actual);
		// At a flat start that rises like a root, no handful of points is exact in the first step.
		Assert.All(inputs.Index().Where(step => exponent >= 1.0 || Math.Abs(step.Item) > 0.02), step => Assert.Equal(expected[step.Index], actual[step.Index], 0.02));
	}

	[Fact]
	public void TheSamePoints_AreTheSameCurve()
	{
		var curve = new PointsCurve { Points = [new(0, 0), new(1, 1)] };
		Assert.Equal(curve, new() { Points = [new(0, 0), new(1, 1)] });
		Assert.Equal(curve.GetHashCode(), new PointsCurve { Points = [new(0, 0), new(1, 1)] }.GetHashCode());
		Assert.NotEqual(curve, new() { Points = [new(0, 0), new(1, 0.9)] });
		Assert.NotEqual(curve, curve with { Rounded = true });
	}
}
