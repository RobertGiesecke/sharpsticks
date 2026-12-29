using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The strip that zones are drawn on: the range that the route reads. From 0 to 1, the low end of the
/// travel is on the left, so an axis that rests at its high end has its 0 on the right.
/// </summary>
public readonly record struct ZoneStrip(double Left, double Right)
{
	private const double Start = 12.0;
	private const double Width = 364.0;

	/// <param name="source">The axis as the route reads it, see <see cref="RouteReading"/>.</param>
	public static ZoneStrip Of(AxisSourceDto source) => source switch
	{
		DeviceAxisSourceDto { Mode: AxisMode.Unsigned, Invert: true } => new(1.0, 0.0),
		DeviceAxisSourceDto { Mode: AxisMode.Unsigned } => new(0.0, 1.0),
		_ => new(-1.0, 1.0),
	};

	public double Lowest => Math.Min(Left, Right);
	public double Highest => Math.Max(Left, Right);
	public double Middle => (Left + Right) / 2.0;

	/// <summary>How much the value changes over a distance in the drawing.</summary>
	public double Distance(double x) => x / Width * (Right - Left);

	public double X(double value) => Start + Math.Clamp((value - Left) / (Right - Left), 0.0, 1.0) * Width;
	public double ValueAt(double x) => Left + Math.Clamp((x - Start) / Width, 0.0, 1.0) * (Right - Left);

	/// <summary>
	/// Where on the strip a zone is true, as the start and the width of each part in the drawing: between its
	/// edges, or with an inverted one what is left and right of them.
	/// </summary>
	public (double X, double Width)[] TrueParts(double min, double max, bool isInverted)
	{
		var (from, to) = (Math.Min(X(min), X(max)), Math.Max(X(min), X(max)));
		if (!isInverted)
		{
			return [(from, to - from)];
		}

		(double X, double Width)[] outside = [(Start, from - Start), (to, Start + Width - to)];
		return [..outside.Where(static part => part.Width > 0.0)];
	}
}
