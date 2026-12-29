using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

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
