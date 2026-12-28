namespace SharpSticks.InputAbstractions;

/// <summary>A runtime modifier that mixes two curves, or that can hold one that does. For live values.</summary>
public interface IBlendingRuntimeModifier
{
	/// <summary>
	/// The share of the second curve in the last <see cref="ApplyMode.Update"/>. Null if nothing was
	/// mixed. Not meaningful before the first one.
	/// </summary>
	double? Blend { get; }
}
