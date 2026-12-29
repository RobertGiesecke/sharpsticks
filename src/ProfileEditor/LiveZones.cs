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
}

public static class LiveZones
{
	/// <summary>The value of the axis: the live one if there is one.</summary>
	/// <param name="source">The axis as the route on screen reads it, see <see cref="RouteReading"/>.</param>
	public static double Value(LiveSample? sample, AxisSourceDto source, double simulated) =>
		sample is { IsLive: true } ? Value(sample, source) ?? simulated : simulated;

	/// <summary>
	/// Worked out from the raw position, because the edges on screen can already be in another range than
	/// the running profile reads.
	/// </summary>
	public static double? Value(LiveSample sample, AxisSourceDto source) =>
		sample.Raw is { } raw ? AxisMath.Normalize(raw, source) : sample.Normalized;

	/// <summary>Whether the zone presses its output while the axis is at this value.</summary>
	public static bool IsActive(ZoneDto zone, double value)
	{
		var isInside = value >= zone.Min && (zone.IncludeMax ?? true ? value <= zone.Max : value < zone.Max);
		return isInside != (zone.Inverted ?? false);
	}
}
