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
