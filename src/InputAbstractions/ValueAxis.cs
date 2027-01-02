namespace SharpSticks.InputAbstractions;

/// <summary>A number of a value, and where the axis is then.</summary>
/// <param name="Number">In the unit of the value.</param>
/// <param name="At">From 0 to 1, or from -1 to 1 for a <see cref="CenteredValueAxis"/>.</param>
public readonly record struct ValueAxisPoint(double Number, double At);

/// <summary>
/// An axis that follows a value, such as 0 to 5 of a crime level as 0 to 1. Between two points it goes straight, and outside of them it stays at
/// the end. Without data it rests at 0. Make one with <see cref="ValueAxisExtensions"/>.
/// </summary>
/// <remarks>Equal ones share one runtime object.</remarks>
public abstract record ValueAxisSource : IComputedAxisSource
{
	private protected ValueAxisSource()
	{
	}

	public required IComputedValueSource Value { get; init; }

	/// <summary>From the low end of the axis to the high one. The numbers rise or fall all the way, so an axis can also be the other way round.</summary>
	public required ImmutableArray<ValueAxisPoint> Points { get; init; }

	/// <summary>Softens the steps of a value that only comes a few times per second. Null: the axis follows at once.</summary>
	public Smoothing? Smoothing { get; init; }

	/// <summary>Where the axis is at its low end.</summary>
	internal abstract double Lowest { get; }

	public void FillDevices(ICollection<int> deviceIds) => Value.FillDevices(deviceIds);

	/// <exception cref="InvalidOperationException">The points don't fit together.</exception>
	public IRuntimeAxisSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice =>
		ValueAxisPoints.FaultOf(Points.AsSpan(), Lowest) is var (_, problem) ? throw new InvalidOperationException($"{this}: {problem}") : new ValueAxisRuntime(context.RegisterValueSource(Value), Points, Smoothing?.CreateRuntime(context, 1.0 - Lowest));

	public virtual bool Equals(ValueAxisSource? other) => other is not null && EqualityContract == other.EqualityContract && Value.Equals(other.Value) && Smoothing == other.Smoothing && Points.AsSpan().SequenceEqual(other.Points.AsSpan());

	public override int GetHashCode()
	{
		var hash = new HashCode();
		hash.Add(EqualityContract);
		hash.Add(Value);
		hash.Add(Smoothing);
		foreach (var point in Points.AsSpan())
		{
			hash.Add(point);
		}

		return hash.ToHashCode();
	}

	protected virtual bool PrintMembers(System.Text.StringBuilder builder)
	{
		builder.Append(System.Globalization.CultureInfo.InvariantCulture, $"{nameof(Value)} = {Value}, {nameof(Points)} = ");
		builder.AppendJoin(", ", (Points.IsDefault ? [] : Points).Select(static point => FormattableString.Invariant($"{point.Number} at {point.At}")));
		if (Smoothing is not null)
		{
			builder.Append($", {nameof(Smoothing)} = {Smoothing}");
		}

		return true;
	}
}

/// <summary>Goes from 0 to 1, like a lever. See <see cref="ValueAxisSource"/>.</summary>
public sealed record ValueAxis : ValueAxisSource, IUncenteredComputedAxisSource
{
	internal override double Lowest => 0.0;
}

/// <summary>Goes from -1 to 1. One of its points is the center, which is at 0. See <see cref="ValueAxisSource"/>.</summary>
public sealed record CenteredValueAxis : ValueAxisSource
{
	internal override double Lowest => -1.0;
}

/// <summary>What the points of a <see cref="ValueAxisSource"/> have to be like, for a runtime and for a profile, and how they are read.</summary>
internal static class ValueAxisPoints
{
	/// <summary>The first thing that is wrong.</summary>
	/// <param name="points">From the low end of the axis to the high one.</param>
	/// <param name="lowest">0, or -1 for an axis with a center.</param>
	/// <returns>Which point, and a sentence about it. Null if all is well.</returns>
	public static (int Index, string Problem)? FaultOf(ReadOnlySpan<ValueAxisPoint> points, double lowest)
	{
		if (points.Length < 2)
		{
			return (0, "An axis needs a number for each of its two ends.");
		}

		var hasCenter = false;
		for (var index = 0; index < points.Length; index++)
		{
			var (number, at) = points[index];
			if (!double.IsFinite(number) || !double.IsFinite(at))
			{
				return (index, "This is not a usable number.");
			}

			hasCenter |= at == 0.0;
			if (index > 0 && at <= points[index - 1].At)
			{
				return (index, "The places on the axis have to rise from point to point.");
			}
		}

		if (points[0].At != lowest || points[^1].At != 1.0)
		{
			return (points[0].At != lowest ? 0 : points.Length - 1, FormattableString.Invariant($"The axis goes from {lowest} to 1, so its first and its last point have to be there."));
		}

		if (!hasCenter)
		{
			return (0, "No point is the center of the axis, which is at 0.");
		}

		var rises = points[^1].Number > points[0].Number;
		for (var index = 1; index < points.Length; index++)
		{
			if (points[index].Number == points[index - 1].Number)
			{
				return (index, FormattableString.Invariant($"{points[index].Number} is there twice, and would be at two places of the axis."));
			}

			if (points[index].Number > points[index - 1].Number != rises)
			{
				return (index, "The numbers have to rise or fall all the way.");
			}
		}

		return null;
	}

	/// <summary>Where the axis is for a number.</summary>
	public static double PlaceOf(ReadOnlySpan<ValueAxisPoint> points, double number)
	{
		var rises = points[^1].Number > points[0].Number;
		if (rises ? number <= points[0].Number : number >= points[0].Number)
		{
			return points[0].At;
		}

		for (var index = 1; index < points.Length; index++)
		{
			var to = points[index];
			if (rises ? number < to.Number : number > to.Number)
			{
				var from = points[index - 1];
				return from.At + (to.At - from.At) * ((number - from.Number) / (to.Number - from.Number));
			}
		}

		return points[^1].At;
	}
}

internal sealed class ValueAxisRuntime(ValueSourceSlot value, ImmutableArray<ValueAxisPoint> points, IRuntimeAxisModifier? smoothing) : IRuntimeAxisSource, ISuspendableRuntimeModifier
{
	// The runtime doesn't ask while the value has no data, and lets the axis rest then.
	public double GetValue(InputFrame frame)
	{
		var place = ValueAxisPoints.PlaceOf(points.AsSpan(), frame.GetValue(value));
		return smoothing is null ? place : smoothing.Apply(place, frame);
	}

	public void SkipInactiveTime(long elapsedTicks) => (smoothing as ISuspendableRuntimeModifier)?.SkipInactiveTime(elapsedTicks);
}

/// <summary>
/// Makes an axis of a value, which then can do all that an axis can:
/// <code>
/// crime.AsAxis(0, 5).RouteTo(vJoy1.BindAxis(Axis.Z));
/// temperature.AsCenteredAxis(-2, 2, 12);
/// speed.AsAxis(new(0, 0), new(100, 0.8), new(400, 1));
/// </code>
/// </summary>
public static class ValueAxisExtensions
{
	/// <summary>An axis from 0 to 1. Without data it is at 0.</summary>
	/// <param name="value">The value.</param>
	/// <param name="from">The number that is the low end.</param>
	/// <param name="to">The number that is the high end. It can also be the lower number.</param>
	public static ValueAxis AsAxis(this IComputedValueSource value, double from, double to) => value.AsAxis(new(from, 0.0), new ValueAxisPoint(to, 1.0));

	/// <summary>The same with a line that bends at each point in between.</summary>
	/// <param name="value">The value.</param>
	/// <param name="points">From the low end, which is at 0, to the high one at 1.</param>
	public static ValueAxis AsAxis(this IComputedValueSource value, params ReadOnlySpan<ValueAxisPoint> points) => new() { Value = value, Points = [..points] };

	/// <summary>An axis from -1 to 1 whose center can be anywhere between the ends. Without data it is at the center.</summary>
	/// <param name="value">The value.</param>
	/// <param name="low">The number that is the low end.</param>
	/// <param name="center">The number that is the center.</param>
	/// <param name="high">The number that is the high end.</param>
	public static CenteredValueAxis AsCenteredAxis(this IComputedValueSource value, double low, double center, double high) =>
		value.AsCenteredAxis(new(low, -1.0), new(center, 0.0), new ValueAxisPoint(high, 1.0));

	/// <summary>Smooths this axis, as in <c>speed.AsAxis(0, 400).Smoothed(TimeSpan.FromMilliseconds(200))</c>.</summary>
	/// <param name="axis">The axis.</param>
	/// <param name="over"><see cref="Smoothing.Over"/>. Null: as usual.</param>
	/// <param name="ignoreSpikes"><see cref="Smoothing.IgnoreSpikes"/></param>
	/// <param name="followFastMoves"><see cref="Smoothing.FollowFastMoves"/></param>
	/// <param name="falling"><see cref="Smoothing.Falling"/></param>
	/// <param name="fullTravel"><see cref="Smoothing.FullTravel"/></param>
	public static TAxis Smoothed<TAxis>(this TAxis axis, TimeSpan? over = null, TimeSpan ignoreSpikes = default, double followFastMoves = 0.0, TimeSpan? falling = null, TimeSpan? fullTravel = null)
		where TAxis : ValueAxisSource => axis with { Smoothing = SmoothingExtensions.ToSmoothing(over, ignoreSpikes, followFastMoves, falling, fullTravel) };

	/// <inheritdoc cref="AsAxis(IComputedValueSource,ReadOnlySpan{ValueAxisPoint})"/>
	/// <param name="value">The value.</param>
	/// <param name="points">From the low end, which is at -1, to the high one at 1. One of them is the center, which is at 0.</param>
	public static CenteredValueAxis AsCenteredAxis(this IComputedValueSource value, params ReadOnlySpan<ValueAxisPoint> points) => new() { Value = value, Points = [..points] };
}
