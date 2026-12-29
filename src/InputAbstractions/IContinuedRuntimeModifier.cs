namespace SharpSticks.InputAbstractions;

/// <summary>
/// A runtime modifier that mirrors something outside, such as a value inside a game, and so has to go on where
/// the modifier before it was when its runtime is replaced by a new one. Only for a modifier that a route has directly.
/// </summary>
public interface IContinuedRuntimeModifier
{
	/// <summary>Says which modifier of the runtime before is this one. Null: it starts over.</summary>
	string? ContinuationKey { get; }

	/// <summary>Takes over what the other one kept. Before this one's first frame.</summary>
	/// <param name="previous">The modifier with the same key in the runtime that is replaced.</param>
	void ContinueFrom(IContinuedRuntimeModifier previous);
}
