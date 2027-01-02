using System.ComponentModel;

namespace SharpSticks.InputAbstractions;

/// <summary>What all zones of axes and values have in common.</summary>
[DeriveConfig("zoneSettings"), DisplayName("Zones")]
public sealed record ZoneSettings : SharedSettings<ZoneSettings>
{
	/// <summary>
	/// How far outside of its zone an axis has to be before the zone lets go, so that it doesn't flicker at an edge. A part of the whole travel: 0.01 is
	/// 0.02 for an axis from -1 to 1, and 0.01 for one from 0 to 1. Null: <see cref="AxisZoneState.DefaultMargin"/>, in the unit of the axis.
	/// </summary>
	[Ratio, DisplayName("Margin of an axis")]
	public double? Margin { get; init; }

	/// <summary>The same for a value, as a share of the number at the edge. Whole numbers need none.</summary>
	[Ratio, DisplayName("Margin of a value")]
	public double ValueMargin { get; init; } = ComparedState.ValueMargin;

	/// <summary>How long a zone presses if it only presses once when the axis comes in.</summary>
	[Duration, DisplayName("Pulse")]
	public double PulseMs { get; init; } = 50;

	/// <summary>The <see cref="Margin"/> of a profile in which nobody has set one.</summary>
	internal const double UsualShare = 0.01;

	/// <summary>Without a <see cref="Margin"/>, a zone has <see cref="UsualShare"/>. See <see cref="SharedSettings.AsInProfiles"/>.</summary>
	internal bool IsAsInProfiles { get; init; }

	/// <summary>The <see cref="Margin"/> in the unit of an axis, for a place that has none of its own.</summary>
	/// <param name="axis">The axis, as it is read.</param>
	public double MarginOn(IAxisSource axis) => MarginOn(AxisArithmetic.Lowest(axis));

	/// <param name="lowest">See <see cref="AxisArithmetic.Lowest"/>.</param>
	internal double MarginOn(double lowest) => Margin is null && IsAsInProfiles ? UsualShare * (1.0 - lowest) : SetMarginOn(lowest);

	/// <summary>
	/// For what can't have a margin of its own, such as a comparison: until somebody sets one, it is the same in a profile and in a script. Otherwise a script
	/// couldn't become a profile that does the same.
	/// </summary>
	/// <inheritdoc cref="MarginOn(double)"/>
	internal double SetMarginOn(double lowest) => Margin is { } share ? Math.Max(share, 0.0) * (1.0 - lowest) : AxisZoneState.DefaultMargin;
}