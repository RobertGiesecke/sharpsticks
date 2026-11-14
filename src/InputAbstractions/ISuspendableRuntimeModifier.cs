namespace SharpSticks.InputAbstractions;

/// <summary>Allows a runtime modifier to exclude inactive time without discarding its state.</summary>
public interface ISuspendableRuntimeModifier
{
	void SkipInactiveTime(long elapsedTicks);
}