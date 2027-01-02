namespace SharpSticks.InputAbstractions;

/// <summary>
/// Where an axis really ends and rests, as it was measured: a worn stick no longer gets to the end of its travel, and pedals often never did.
/// From -1 (start of the travel) to 1 (end), as the device reports it.
/// </summary>
public sealed record AxisEnds
{
	/// <summary>Less than this from one end to the other can't be a whole travel.</summary>
	public const double SmallestTravel = 0.1;

	public double Lowest { get; init; } = -1.0;

	/// <summary>
	/// Where it is when nobody touches it. In the middle half of the travel, this is the center, and each side is stretched on its own. Nearer to an
	/// end, or if it is null, the axis has no center, such as a throttle or a brake: then only the ends count.
	/// </summary>
	public double? Rest { get; init; }

	public double Highest { get; init; } = 1.0;

	/// <summary>Whether <see cref="Rest"/> is a center.</summary>
	public bool HasCenter => Rest is { } rest && Math.Abs(rest - (Lowest + Highest) / 2.0) <= (Highest - Lowest) / 4.0;

	/// <summary>What is wrong with them. Null if nothing is.</summary>
	public string? FindFault() =>
		!(Lowest >= -1.0 && Highest <= 1.0) ? "The ends of an axis are from -1 to 1."
		: !(Highest - Lowest >= SmallestTravel) ? "The axis has hardly moved between its two ends."
		: Rest is { } rest && !(rest >= Lowest && rest <= Highest) ? "An axis rests between its ends."
		: null;

	/// <summary>A place on the travel, as if the axis got from one end to the other.</summary>
	/// <param name="travel">As the device reports it, from -1 to 1.</param>
	/// <returns>From -1 to 1.</returns>
	public double Stretch(double travel)
	{
		if (travel <= Lowest)
		{
			return -1.0;
		}

		if (travel >= Highest)
		{
			return 1.0;
		}

		if (!HasCenter)
		{
			return (travel - Lowest) / (Highest - Lowest) * 2.0 - 1.0;
		}

		var rest = Rest!.Value;
		return travel < rest ? (travel - rest) / (rest - Lowest) : (travel - rest) / (Highest - rest);
	}
}

public static class AxisEndsExtensions
{
	/// <summary>
	/// Says where the axis really ends and rests: <c>pedals.BindAxis(Axis.X).WithEnds(-0.93, -0.9, 0.88)</c>. What is left of its travel is then
	/// all of it.
	/// </summary>
	/// <param name="binding">The axis.</param>
	/// <param name="lowest">The lowest place it gets to, from -1 to 1.</param>
	/// <param name="rest">Where it is when nobody touches it, see <see cref="AxisEnds.Rest"/>.</param>
	/// <param name="highest">The highest place it gets to.</param>
	/// <exception cref="ArgumentException">They don't fit together.</exception>
	public static AxisBinding WithEnds(this AxisBinding binding, double lowest, double? rest, double highest)
	{
		var ends = new AxisEnds { Lowest = lowest, Rest = rest, Highest = highest };
		return ends.FindFault() is { } problem ? throw new ArgumentException(problem) : binding with { Ends = ends };
	}
}
