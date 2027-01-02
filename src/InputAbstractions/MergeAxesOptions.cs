namespace SharpSticks.InputAbstractions;

public enum MergeMode
{
	Sum,
	Average,
	Min,
	Max,
	Multiply,

	/// <summary>The one farther from its center counts, so whoever moves more has the axis. With two sticks for one plane, either of them flies.</summary>
	FartherFromCenter,

	/// <summary>The one closer to its center counts. It only goes as far as both agree.</summary>
	CloserToCenter,
}

public readonly record struct MergeAxesOptions()
{
	public required OutputAxisBinding OutputBinding { get; init; }
	public RouteAxisOptions? First { get; init; }
	public RouteAxisOptions? Second { get; init; }
	public MergeMode Mode { get; init; } = MergeMode.Sum;

	/// <summary>
	/// What both inputs go through together, after <see cref="Mode"/> has made one value of them: one curve for a rudder of two
	/// toe brakes. What the two add up to isn't limited before it. Null: that value is what comes out.
	/// </summary>
	public IAxisModifier? Modifier { get; init; }
}
