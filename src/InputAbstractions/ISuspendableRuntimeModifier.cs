namespace SharpSticks.InputAbstractions;

/// <summary>
/// Allows a runtime modifier to exclude inactive time without discarding its state. Such time passes while its route
/// belongs to a layer that isn't active, and while the runtime is paused. The runtime object of a computed source
/// (<see cref="IRuntimeAxisSource"/>, <see cref="IRuntimeButtonSource"/>) can have this too. For it, only a pause counts.
/// </summary>
public interface ISuspendableRuntimeModifier
{
	/// <summary>Called before the first frame after that time.</summary>
	/// <param name="elapsedTicks">How long it took, in ticks of <see cref="IRuntimeContext.TimeSource"/>.</param>
	void SkipInactiveTime(long elapsedTicks);
}