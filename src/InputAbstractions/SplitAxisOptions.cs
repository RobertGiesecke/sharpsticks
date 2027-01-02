namespace SharpSticks.InputAbstractions;

/// <summary>How far each output of a <see cref="SplitAxisRoute"/> moves.</summary>
public enum SplitTravel
{
	/// <summary>At rest it is at its lower end, and at its upper end when the input is at its end: a brake, a throttle.</summary>
	Whole,

	/// <summary>At rest it is in the center, and from there it only moves to one side: to its upper end, or to its lower one with <see cref="SplitHalfOptions.Invert"/>.</summary>
	FromCenter,
}

/// <summary>One half of an axis that is split, and the output that it moves. See <see cref="SplitAxisOptions"/>.</summary>
public sealed record SplitHalfOptions
{
	public required OutputAxisBinding OutputBinding { get; init; }

	/// <summary>
	/// Gets how far the input is pushed into this half, from 0 at the split to 1 at the end, whatever <see cref="SplitAxisOptions.Travel"/>
	/// says. So a curve bends the whole way from rest to the end. Each half has its own, also if both have the same one.
	/// </summary>
	public IAxisModifier? Modifier { get; init; }

	/// <summary>Turns the output around: with <see cref="SplitTravel.Whole"/> it rests at its upper end, with <see cref="SplitTravel.FromCenter"/> it moves to its lower one.</summary>
	public bool Invert { get; init; }
}

/// <summary>
/// Makes two outputs of one axis: a seesaw works the left brake with one half of its travel and the right brake with the
/// other. While the input is in one half, the output of the other one rests. Both rest at the split, and also while the
/// device of the input is gone. For a button at each end, take <see cref="BindingExtensions.RouteWhenInRange(IAxisSource,double,double,ButtonTarget,AxisZoneOptions?)"/>.
/// </summary>
public sealed record SplitAxisOptions
{
	/// <summary>From the split down to the lower end of the input. Null: nothing moves there.</summary>
	public SplitHalfOptions? Lower { get; init; }

	/// <summary>From the split up to the upper end of the input. Null: nothing moves there.</summary>
	public SplitHalfOptions? Upper { get; init; }

	/// <summary>
	/// Where the input is split, in the range in which it is read. Null is the middle of that: 0, or 0.5 for an axis that is
	/// read from 0 to 1.
	/// </summary>
	public double? SplitAt { get; init; }

	/// <summary>
	/// So far to each side of the split both outputs rest, so that a seesaw that isn't exactly in the middle presses no brake.
	/// The rest is stretched, so there is no step.
	/// </summary>
	public double Gap { get; init; }

	public SplitTravel Travel { get; init; } = SplitTravel.Whole;

	/// <summary>
	/// Names the split for <see cref="CurveTuning"/>: in a runtime that was built for live tuning, <see cref="SplitAt"/> and
	/// <see cref="Gap"/> can change while it runs, with what <see cref="SplitMath.Tuned"/> makes of them.
	/// </summary>
	public string? Id { get; init; }
}
