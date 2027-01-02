namespace SharpSticks.InputAbstractions;

/// <summary>Where an output axis is until somebody moves it. Made by <see cref="StartAxisOutputExtensions.StartAt"/>.</summary>
/// <remarks>
/// <para>
/// It ends when the input of its route has really moved, so a trembling lever doesn't end it, and neither does another mode. From then on it is as
/// if it had never been. An axis that no route writes stays there.
/// </para>
/// <para>It counts when a profile starts, and not when it is changed while it runs.</para>
/// </remarks>
public readonly record struct StartAxisOutput
{
	/// <summary>How far a route has to want the axis elsewhere before it gets it, from -1 to 1.</summary>
	public const double Tolerance = 0.02;

	public required OutputAxisBinding Output { get; init; }

	/// <summary>From -1 to 1.</summary>
	public required double Position { get; init; }
}

public static class StartAxisOutputExtensions
{
	/// <summary>Puts this output axis there at the start, as in <c>AtStart = [vJoy.BindAxis(Axis.Z).StartAt(-1)]</c>.</summary>
	/// <param name="output">The axis.</param>
	/// <param name="position">From -1 to 1.</param>
	public static StartAxisOutput StartAt(this OutputAxisBinding output, double position) => position is >= -1.0 and <= 1.0
		? new() { Output = output, Position = position }
		: throw new ArgumentOutOfRangeException(nameof(position), position, "An output axis is from -1 to 1.");
}
