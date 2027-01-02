namespace SharpSticks.InputAbstractions;

/// <summary>Divides the numbers of a value into zones.</summary>
internal static class ValueZones
{
	/// <summary>Zones of the same width. Of whole numbers each belongs to one zone, and the first zones get one more if it doesn't come out even.</summary>
	/// <exception cref="ArgumentOutOfRangeException">There are fewer whole numbers than zones, or none at all.</exception>
	public static ImmutableArray<(double From, double To)> Share(double from, double to, int count, bool isWhole)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
		if (!isWhole)
		{
			ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(to, from);
			return [..Enumerable.Range(0, count).Select(index => (Edge(index), Edge(index + 1)))];
		}

		var first = Math.Ceiling(from);
		var numbers = Math.Floor(to) - first + 1.0;
		ArgumentOutOfRangeException.ThrowIfGreaterThan(count, numbers);
		var (each, more) = (Math.Floor(numbers / count), numbers % count);
		return [..Enumerable.Range(0, count).Select(index => (Start(index), Start(index + 1) - 1.0))];

		double Edge(int index) => index == count ? to : from + (to - from) * index / count;
		double Start(int index) => first + index * each + Math.Min(index, more);
	}

	/// <summary>How far past an edge a value has to be before another zone counts.</summary>
	public static double MarginAt(double edge, bool isWhole) => ComparedState.MarginAt(edge, isWhole);
}
