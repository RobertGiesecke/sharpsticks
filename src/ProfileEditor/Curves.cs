using System.Text;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

public static class Curves
{
	public const int Points = 201;

	// The smallest exponent and saturation that are drawn. The library refuses zero and below.
	private const double Smallest = 0.001;

	/// <summary>
	/// The curve for drawing. A number the library refuses is moved into its range: the profile has
	/// to open so that the number can be fixed, and the list of problems names it.
	/// </summary>
	public static AxisCurve ToCurve(CurveDto? dto) => new()
	{
		Max = Number(dto?.Max, 1.0),
		Exponent = Math.Max(Number(dto?.Exponent, 1.0), Smallest),
		LinearShare = Math.Clamp(Number(dto?.LinearShare, 0.0), 0.0, 1.0),
		Saturation = Math.Clamp(Number(dto?.Saturation, 1.0), Smallest, 1.0),
	};

	private static double Number(double? value, double usual) => value is { } number && double.IsFinite(number) ? number : usual;

	/// <summary>
	/// The curve as it runs, in the library's simulator. The result takes what goes into the curve, also beyond
	/// -1 and 1, and needs no frame.
	/// </summary>
	public static IRuntimeAxisModifier Runtime(AxisCurve curve) => new Plotted(curve);

	/// <inheritdoc cref="Runtime(AxisCurve)"/>
	public static IRuntimeAxisModifier Runtime(PointsCurve curve) => new Plotted(curve);

	/// <summary>An input that is passed on as it is.</summary>
	private sealed record PlotInput : IAxisSource
	{
		public static PlotInput Instance { get; } = new();

		public void FillDevices(ICollection<int> deviceIds)
		{
		}
	}

	private sealed class Plotted(IAxisModifier modifier) : IRuntimeAxisModifier
	{
		private readonly AxisSimulator _Simulator =
			new(new AxisRoute { Source = PlotInput.Instance, OutputBinding = new(1, Axis.X), Modifier = modifier });

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Peek) => _Simulator.Stages(input).Modified;
	}

	/// <summary>Where a value is in the graph of the details, which is 388 by 268.</summary>
	public static double GraphX(double value) => 194.0 + value * 182.0;

	public static double GraphY(double value) => 134.0 - value * 122.0;

	/// <summary>The same for the curve of a lever, where everything goes from 0 to 1. That graph is 388 by 134.</summary>
	public static double QuarterX(double value) => 12.0 + value * 364.0;

	public static double QuarterY(double value) => 122.0 - value * 110.0;

	/// <summary>
	/// Where the names of the handles of a curve go in the graph (design, "Names at a curve's handles"). The name of the
	/// end stands left of its handle and above it, where a rising curve never is. The others start right of theirs and
	/// below. A falling curve has them the other way up.
	/// </summary>
	/// <param name="end">The handle at the end, in the units of the graph.</param>
	/// <param name="exponent">The handle of the exponent.</param>
	/// <param name="linear">The handle of the linear share.</param>
	/// <param name="isQuarter">It is the graph of the curve of a lever.</param>
	/// <returns>The baseline of each name, with the right end of the first one and the left end of the others.</returns>
	public static ((double X, double Y) End, (double X, double Y) Exponent, (double X, double Y) Linear) HandleNames(
		(double X, double Y) end, (double X, double Y) exponent, (double X, double Y) linear, bool isQuarter = false)
	{
		// The letters are 8 high, and 2 of a comma are below the baseline.
		const double Letters = 8.0;
		const double LinearWidth = 62.0;
		const double Line = 12.0;
		const double Lowest = 131.0;
		var falls = !isQuarter && end.Y > GraphY(0.0);
		var below = falls ? Letters - 15.0 : 15.0;
		var second = (X: linear.X + 9.0, Y: linear.Y + below);
		var first = (X: exponent.X + 9.0, Y: exponent.Y + below);
		if (isQuarter)
		{
			// Nothing is below the axis there, so close to it they stand beside their handles.
			(first.Y, second.Y) = (Math.Min(first.Y, Lowest), Math.Min(second.Y, Lowest));
		}

		if (Math.Abs(second.Y - first.Y) < Line - 1.0 && second.X + LinearWidth > first.X)
		{
			second.Y = first.Y + (falls ? -Line : Line);
			if (isQuarter && second.Y > Lowest)
			{
				(first.Y, second.Y) = (Lowest - Line, Lowest);
			}
		}

		return ((end.X - 10.0, falls ? Math.Min(end.Y + 4.0 + Letters, 265.0) : Math.Max(end.Y - 4.0, 11.0)), first, second);
	}

	/// <summary>The path in the graph of the details through outputs for inputs from -1 to 1 in even steps.</summary>
	public static string GraphPath(ReadOnlySpan<double> outputs)
	{
		var text = new StringBuilder(outputs.Length * 12);
		for (var index = 0; index < outputs.Length; index++)
		{
			var x = -1.0 + 2.0 * index / (outputs.Length - 1);
			text.Append(index == 0 ? 'M' : 'L').Append(GraphX(x).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)).Append(' ')
				.Append(GraphY(Math.Clamp(outputs[index], -1.0, 1.0)).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
		}

		return text.ToString();
	}

	public static string Path(IRuntimeAxisModifier modifier)
	{
		var text = new StringBuilder(Points * 14);
		for (var index = 0; index < Points; index++)
		{
			var x = -1.0 + 2.0 * index / (Points - 1);
			var y = Math.Clamp(modifier.Apply(x, null!, ApplyMode.Peek), -1.0, 1.0);
			text.Append(index == 0 ? 'M' : 'L');
			text.Append(x.ToString("0.###")).Append(' ').Append(y.ToString("0.####"));
		}

		return text.ToString();
	}
}
