using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

public static class LiveZones
{
	/// <summary>The value of the axis: the live one if there is one.</summary>
	/// <param name="source">The axis as the route on screen reads it, see <see cref="RouteReading"/>.</param>
	public static double Value(LiveSample? sample, AxisSourceDto source, double simulated) =>
		sample is { HasInput: true } ? Value(sample, source) ?? simulated : simulated;

	/// <summary>Where the axis of a route without any output is. The running profile has no such route, so only its axis says it. Null without live values.</summary>
	/// <param name="axis">Where the lists have the axis.</param>
	/// <param name="source">As the route reads it.</param>
	public static double? Value(LiveValues? values, ControlSpot? axis, AxisSourceDto source) =>
		axis is { } spot && values?.Controls.Of(spot.Group, spot.Origin)?.Value is { } value ? LiveState.Position(value, spot, source) : null;

	/// <summary>The same for a zone of a state: where its axis or value is on the strip.</summary>
	public static double? At(LiveValues? values, ControlSpot? axis, AxisSourceDto source, ZoneStrip strip) =>
		strip.Number is null ? Value(values, axis, source) : axis is { } spot && values?.Controls.Of(spot.Group, spot.Origin)?.Value is { } number ? strip.Place(number) : null;

	/// <summary>
	/// Worked out from the raw position, because the edges on screen can already be in another range than
	/// the running profile reads.
	/// </summary>
	public static double? Value(LiveSample sample, AxisSourceDto source) =>
		sample.Raw is { } raw ? AxisMath.Normalize(raw, source) : sample.Normalized;

	/// <summary>Whether the axis is between the edges of the zone.</summary>
	public static bool IsInside(ZoneDto zone, double value) => value >= zone.Min && (zone.IncludeMax ?? true ? value <= zone.Max : value < zone.Max);

	/// <summary>
	/// Whether the axis is where the zone does something. One that is held presses its output for as long, and one that taps
	/// only when the axis gets there, see <see cref="ZonePress"/>.
	/// </summary>
	public static bool IsActive(ZoneDto zone, double value) => IsInside(zone, value) != (zone.Inverted ?? false);
}
