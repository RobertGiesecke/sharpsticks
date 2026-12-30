using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

/// <summary>The names at the handles of a curve, in the graph of the details.</summary>
public sealed class CurveLabelTests
{
	private readonly record struct Box(double Left, double Top, double Right, double Bottom)
	{
		public bool Touches(Box other) => Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;
	}

	/// <summary>None lies on the curve, on another name or outside of the graph. The curves are those of the design's check.</summary>
	[Theory]
	[InlineData(1.0, 1.0, 0.0, 1.0)]
	[InlineData(1.0, 1.4, 0.1, 1.0)]
	[InlineData(1.0, 1.8, 0.0, 1.0)]
	[InlineData(1.0, 3.0, 0.1, 1.0)]
	[InlineData(1.0, 6.0, 0.0, 1.0)]
	[InlineData(1.0, 0.5, 0.0, 1.0)]
	[InlineData(0.5, 2.6, 0.0, 1.0)]
	[InlineData(0.2, 1.8, 0.0, 1.0)]
	[InlineData(0.0, 1.4, 0.1, 1.0)]
	[InlineData(1.0, 1.4, 0.1, 0.5)]
	[InlineData(1.0, 3.0, 0.0, 0.3)]
	[InlineData(0.5, 1.8, 0.5, 0.7)]
	[InlineData(-1.0, 1.8, 0.0, 1.0)]
	[InlineData(-0.3, 1.8, 0.0, 1.0)]
	public void TheNamesAreClear(double max, double exponent, double linearShare, double saturation)
	{
		var names = Curves.HandleNames(At(1.0), At(0.5), At(0.2));

		Box end = new(names.End.X - 77.0, names.End.Y - 7.0, names.End.X, names.End.Y + 1.0);
		Box middle = new(names.Exponent.X, names.Exponent.Y - 7.0, names.Exponent.X + 46.0, names.Exponent.Y + 1.0);
		Box linear = new(names.Linear.X, names.Linear.Y - 7.0, names.Linear.X + 60.0, names.Linear.Y + 1.0);
		// The linear share has no handle on a straight line.
		Box[] shown = Math.Abs(exponent - 1.0) <= 0.05 ? [end, middle] : [end, middle, linear];
		foreach (var box in shown)
		{
			Assert.True(box is { Left: >= 0.0, Top: >= 0.0, Right: <= 388.0, Bottom: <= 268.0 }, $"{box} is outside");
			for (var x = -1.0; x <= 1.0; x += 0.002)
			{
				var (left, top) = (Curves.GraphX(x), Curves.GraphY(Curve(x)));
				Assert.False(left > box.Left && left < box.Right && top > box.Top && top < box.Bottom, $"{box} is on the curve at {x}");
			}
		}

		Assert.DoesNotContain(shown.SelectMany((box, index) => shown[(index + 1)..].Select(other => box.Touches(other))), static touches => touches);

		double Curve(double x)
		{
			var share = Math.Min(Math.Abs(x) / saturation, 1.0);
			return Math.Sign(x) * max * (linearShare * share + (1.0 - linearShare) * Math.Pow(share, exponent));
		}

		(double X, double Y) At(double share) => (Curves.GraphX(share * saturation), Curves.GraphY(Curve(share * saturation)));
	}

	/// <summary>The same in the graph of the curve of a lever, which is half as high and has nothing below 0.</summary>
	[Theory]
	[InlineData(1.0, 1.0, 0.0, 1.0)]
	[InlineData(1.0, 0.15, 0.0, 1.0)]
	[InlineData(1.0, 0.05, 0.0, 1.0)]
	[InlineData(1.0, 0.5, 0.0, 1.0)]
	[InlineData(1.0, 1.4, 0.1, 1.0)]
	[InlineData(1.0, 1.8, 0.0, 1.0)]
	[InlineData(1.0, 3.0, 0.1, 1.0)]
	[InlineData(1.0, 6.0, 0.0, 1.0)]
	[InlineData(0.5, 2.6, 0.0, 1.0)]
	[InlineData(0.2, 1.8, 0.0, 1.0)]
	[InlineData(1.0, 1.4, 0.1, 0.5)]
	[InlineData(1.0, 3.0, 0.0, 0.3)]
	[InlineData(0.5, 1.8, 0.5, 0.7)]
	public void TheNamesAtTheCurveOfALever_AreClear(double max, double exponent, double linearShare, double saturation)
	{
		var names = Curves.HandleNames(At(1.0), At(0.5), At(0.2), isQuarter: true);

		Box end = new(names.End.X - 77.0, names.End.Y - 7.0, names.End.X, names.End.Y + 1.0);
		Box middle = new(names.Exponent.X, names.Exponent.Y - 7.0, names.Exponent.X + 46.0, names.Exponent.Y + 1.0);
		Box linear = new(names.Linear.X, names.Linear.Y - 7.0, names.Linear.X + 60.0, names.Linear.Y + 1.0);
		Box[] shown = Math.Abs(exponent - 1.0) <= 0.05 ? [end, middle] : [end, middle, linear];
		foreach (var box in shown)
		{
			Assert.True(box is { Left: >= 0.0, Top: >= 0.0, Right: <= 388.0, Bottom: <= 134.0 }, $"{box} is outside");
			for (var x = 0.0; x <= 1.0; x += 0.001)
			{
				var (left, top) = (Curves.QuarterX(x), Curves.QuarterY(Curve(x)));
				Assert.False(left > box.Left && left < box.Right && top > box.Top && top < box.Bottom, $"{box} is on the curve at {x}");
			}
		}

		Assert.DoesNotContain(shown.SelectMany((box, index) => shown[(index + 1)..].Select(other => box.Touches(other))), static touches => touches);

		double Curve(double x)
		{
			var share = Math.Min(x / saturation, 1.0);
			return max * (linearShare * share + (1.0 - linearShare) * Math.Pow(share, exponent));
		}

		(double X, double Y) At(double share) => (Curves.QuarterX(share * saturation), Curves.QuarterY(Curve(share * saturation)));
	}

	[Fact]
	public void TheEndIsAboveAndLeft_TheOthersAreBelowAndRight()
	{
		var names = Curves.HandleNames((300.0, 100.0), (240.0, 120.0), (210.0, 60.0));
		Assert.Equal(((290.0, 96.0), (249.0, 135.0), (219.0, 75.0)), names);

		// Not over the top line, and the linear share a line below the exponent if the two would touch.
		names = Curves.HandleNames((376.0, 12.0), (240.0, 120.0), (210.0, 125.0));
		Assert.Equal(((366.0, 11.0), (249.0, 135.0), (219.0, 147.0)), names);
	}
}
