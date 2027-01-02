namespace SharpSticks.InputAbstractions;

/// <summary>How two axes become one, in the one place that the game and every preview of it call.</summary>
public static class MergeMath
{
	public static double Combine(MergeMode mode, double first, double second) => mode switch
	{
		MergeMode.Average => (first + second) * 0.5,
		MergeMode.Min => Math.Min(first, second),
		MergeMode.Max => Math.Max(first, second),
		MergeMode.Multiply => first * second,
		// If both are as far, it's the first one. So the output doesn't jump between the sides while nobody moves.
		MergeMode.FartherFromCenter => Math.Abs(second) > Math.Abs(first) ? second : first,
		MergeMode.CloserToCenter => Math.Abs(second) < Math.Abs(first) ? second : first,
		_ => first + second,
	};
}
