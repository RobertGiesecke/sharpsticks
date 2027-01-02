namespace SharpSticks.InputAbstractions;

/// <summary>A runtime modifier that moves the center of an axis. For live values.</summary>
internal interface ITrimmingRuntimeModifier
{
	/// <summary>Where the center is after the last <see cref="ApplyMode.Update"/>. From the center to an end is 1.</summary>
	double Center { get; }
}

/// <summary>The one number that the live values have for what a modifier does inside, beside what goes in and what comes out.</summary>
internal static class ModifierReport
{
	/// <summary>The center of a trim, and the share of the second curve of everything that mixes two. Null for all others.</summary>
	public static double? Of(IRuntimeAxisModifier? modifier) =>
		modifier is ITrimmingRuntimeModifier trim ? trim.Center : (modifier as IBlendingRuntimeModifier)?.Blend;
}
