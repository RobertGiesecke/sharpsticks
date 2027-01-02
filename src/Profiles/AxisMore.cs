namespace SharpSticks.Profiles;

// More that an axis can do. A profile with one of these has ProfileDocument.GapsFormatVersion.

/// <summary>A curve through any number of points. Before the first one and after the last one it stays as it is there.</summary>
public sealed record PointCurveDto : ModifierDto
{
	internal const string Kind = "points";

	/// <summary>At least two, from the lowest input to the highest.</summary>
	public required ImmutableArray<CurvePointDto> Points { get; init; }

	/// <summary>Rounded between the points, but never beyond them. Not set: straight.</summary>
	public bool? Rounded { get; init; }

	/// <summary>The points are for the distance from the center, from 0 to 1, and the other side is the same turned around.</summary>
	public bool? SameOnBothSides { get; init; }

	// Two with the same points are the same curve.
	public bool Equals(PointCurveDto? other) => ReferenceEquals(this, other)
		|| other is not null && base.Equals(other) && Rounded == other.Rounded && SameOnBothSides == other.SameOnBothSides && Points.OrEmpty().SequenceEqual(other.Points.OrEmpty());

	public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Rounded, SameOnBothSides, Points.OrEmpty().Length);
}

public sealed record CurvePointDto
{
	/// <summary>From -1 to 1, or from 0 if both sides are the same.</summary>
	public required double In { get; init; }

	/// <summary>From -1 to 1.</summary>
	public required double Out { get; init; }
}

/// <summary>A deadzone that is a circle: it needs the other axis of the stick too.</summary>
public sealed record RoundDeadzoneDto : ModifierDto
{
	internal const string Kind = "roundDeadzone";

	/// <summary>The other axis of the same stick.</summary>
	public required AxisSourceDto Other { get; init; }

	/// <summary>Nothing moves closer to the center than this, from 0. Not set: 0.</summary>
	public double? Inner { get; init; }

	/// <summary>From here on it is the end of the travel, up to 1. Not set: 1.</summary>
	public double? Outer { get; init; }
}

/// <summary>
/// Moves the center of an axis while the profile runs. Each of the buttons is optional, but without any it does nothing.
/// </summary>
public sealed record TrimDto : ModifierDto
{
	internal const string Kind = "trim";

	/// <summary>What the stick gives now stays, and it counts from its center again.</summary>
	public ButtonSourceDto? Hold { get; init; }

	public ButtonSourceDto? More { get; init; }
	public ButtonSourceDto? Less { get; init; }

	/// <summary>Back to zero.</summary>
	public ButtonSourceDto? Reset { get; init; }

	/// <summary>How far a press of <see cref="More"/> or <see cref="Less"/> goes, as a part of the way from the center to an end.</summary>
	public double? PerPress { get; init; }

	/// <summary>How far it goes in a second while one of them is held.</summary>
	public double? PerSecond { get; init; }

	/// <summary>How long a change takes.</summary>
	public double? ChangeMs { get; init; }
}

/// <summary>Presses something for each part of the travel: one output for more, and one for less.</summary>
public sealed record StepsRouteDto : NamelessRouteDto
{
	internal const string Kind = "steps";

	/// <summary>What the two outputs are called in the path of a problem.</summary>
	public const string MorePath = "more";

	/// <inheritdoc cref="MorePath"/>
	public const string LessPath = "less";

	public required AxisSourceDto Source { get; init; }

	/// <summary>Pressed when the axis goes up by a step. Null: nothing yet.</summary>
	public ButtonTargetDto? More { get; init; }

	/// <summary>Pressed when the axis goes down by a step. Null: nothing yet.</summary>
	public ButtonTargetDto? Less { get; init; }

	/// <summary>How long a step is, as a part of the whole travel: 0.05 is every 5 %.</summary>
	public double? Every { get; init; }

	/// <summary>How far the axis has to go back behind the edge of a step before it counts again, as a part of a step.</summary>
	public double? Margin { get; init; }

	/// <summary>How long each press is. Not set: what the shared settings say.</summary>
	public double? PulseMs { get; init; }

	/// <summary>The id of named settings of the type <see cref="SharedSettingTypes.Zones"/>, for the margin and the pulse.</summary>
	public string? Settings { get; init; }
}

/// <summary>From where an axis has to come into a zone.</summary>
public enum ZoneEntry
{
	Below,
	Above,
}

/// <summary>What an axis of a device really reaches, as it was measured. All of it from -1 to 1, as the device reports it.</summary>
public sealed record AxisEndsDto
{
	public required double Min { get; init; }
	public required double Max { get; init; }

	/// <summary>Where it stays when it is let go. Not set: it has no such place, or nobody has measured it.</summary>
	public double? Rest { get; init; }
}
