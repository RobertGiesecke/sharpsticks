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
}
