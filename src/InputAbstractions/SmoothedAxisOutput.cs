namespace SharpSticks.InputAbstractions;

/// <summary>An output axis that is smoothed, whatever drives it. Made by <see cref="SmoothedAxisOutputExtensions.Smoothed"/>.</summary>
/// <remarks>
/// It also softens the way from one mode to another, where a smoothed route would begin anew. A pause, the end, and an input device that is
/// gone let the axis go at once.
/// </remarks>
public readonly record struct SmoothedAxisOutput
{
	public required OutputAxisBinding Output { get; init; }
	public required Smoothing Smoothing { get; init; }
}

public static class SmoothedAxisOutputExtensions
{
	/// <summary>Smooths this output axis, as in <c>SmoothedOutputs = [vJoy.BindAxis(Axis.X).Smoothed(TimeSpan.FromMilliseconds(80))]</c>.</summary>
	/// <param name="output">The axis.</param>
	/// <param name="over"><see cref="Smoothing.Over"/>. Null: as usual.</param>
	/// <param name="ignoreSpikes"><see cref="Smoothing.IgnoreSpikes"/></param>
	/// <param name="followFastMoves"><see cref="Smoothing.FollowFastMoves"/></param>
	/// <param name="falling"><see cref="Smoothing.Falling"/></param>
	/// <param name="fullTravel"><see cref="Smoothing.FullTravel"/></param>
	public static SmoothedAxisOutput Smoothed(this OutputAxisBinding output, TimeSpan? over = null, TimeSpan ignoreSpikes = default, double followFastMoves = 0.0, TimeSpan? falling = null, TimeSpan? fullTravel = null) =>
		new() { Output = output, Smoothing = SmoothingExtensions.ToSmoothing(over, ignoreSpikes, followFastMoves, falling, fullTravel) };
}
