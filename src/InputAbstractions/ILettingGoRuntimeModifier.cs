namespace SharpSticks.InputAbstractions;

/// <summary>
/// A runtime modifier that takes time to follow its input, and can go without it. When the device of a route is gone, its axis goes to its
/// neutral position. Nobody has moved it there, so the output must not take its time.
/// </summary>
internal interface ILettingGoRuntimeModifier
{
	/// <summary>It is at once where its next input is.</summary>
	void LetGo();
}
