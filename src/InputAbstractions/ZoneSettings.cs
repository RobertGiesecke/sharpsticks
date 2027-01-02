using System.ComponentModel;

namespace SharpSticks.InputAbstractions;

/// <summary>What all zones of axes and values have in common.</summary>
[DeriveConfig("zoneSettings"), DisplayName("Zones")]
public sealed record ZoneSettings : SharedSettings<ZoneSettings>
{
	/// <summary>How far outside of its zone an axis has to be before the zone lets go, so that it doesn't flicker at an edge.</summary>
	[Ratio, DisplayName("Margin of an axis")]
	public double Margin { get; init; } = AxisZoneState.DefaultMargin;

	/// <summary>The same for a value, as a share of the number at the edge. Whole numbers need none.</summary>
	[Ratio, DisplayName("Margin of a value")]
	public double ValueMargin { get; init; } = ComparedState.ValueMargin;

	/// <summary>How long a zone presses if it only presses once when the axis comes in.</summary>
	[Duration, DisplayName("Pulse")]
	public double PulseMs { get; init; } = 50;
}