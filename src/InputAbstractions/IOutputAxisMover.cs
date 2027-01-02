namespace SharpSticks.InputAbstractions;

/// <summary>Moves one output axis for the steps of macros, from <see cref="IRuntimeContext.TryGetAxisMover"/>.</summary>
/// <remarks>
/// The axis stays where a step has put it until something else moves it: another step, a route whose input moves, or a mode that wants
/// it somewhere else. So what changed last counts.
/// </remarks>
public interface IOutputAxisMover
{
	/// <summary>Starts at where the axis is now.</summary>
	/// <param name="position">From -1 to 1.</param>
	/// <param name="durationTicks">How long it takes, in ticks of <see cref="IRuntimeContext.TimeSource"/>. 0: at once.</param>
	void MoveTo(double position, long durationTicks);
}