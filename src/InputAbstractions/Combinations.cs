namespace SharpSticks.InputAbstractions;

/// <summary>How the parts of a <see cref="CombinedState"/> go together.</summary>
public enum CombinationKind
{
	/// <summary>On while every part is.</summary>
	All,

	/// <summary>On while at least one part is.</summary>
	Any,

	/// <summary>On while no part is.</summary>
	None,

	/// <summary>On while at least one part isn't.</summary>
	NotAll,
}

/// <summary>
/// A button that is made from others, such as "gear up and the brake pulled". Make one with <c>&amp;</c>, <c>|</c> and <c>!</c>, or with
/// <see cref="State"/>.
/// </summary>
/// <remarks>
/// A part without data, such as one of a stick that isn't connected, is neither on nor off. If the others don't decide it
/// alone, the whole has no data either and isn't pressed, inverted or not.
/// </remarks>
public sealed record CombinedState : IButtonSource
{
	public required CombinationKind Kind { get; init; }
	public required ImmutableArray<IButtonSource> Parts { get; init; }

	public void FillDevices(ICollection<int> deviceIds)
	{
		foreach (var part in Parts)
		{
			part.FillDevices(deviceIds);
		}
	}

	/// <summary>The one that is on while the other one is off.</summary>
	public static CombinationKind Opposite(CombinationKind kind) => kind switch
	{
		CombinationKind.All => CombinationKind.NotAll,
		CombinationKind.NotAll => CombinationKind.All,
		CombinationKind.Any => CombinationKind.None,
		_ => CombinationKind.Any,
	};

	/// <summary>Works one out of its parts.</summary>
	/// <param name="kind">How they go together.</param>
	/// <param name="hasOn">A part is on.</param>
	/// <param name="hasOff">A part is off.</param>
	/// <param name="hasUnknown">A part has no data.</param>
	/// <returns>Null without data.</returns>
	public static bool? Evaluate(CombinationKind kind, bool hasOn, bool hasOff, bool hasUnknown)
	{
		bool? plain = kind is CombinationKind.All or CombinationKind.NotAll
			? hasOff ? false : hasUnknown ? null : true
			: hasOn ? true : hasUnknown ? null : false;
		return kind is CombinationKind.All or CombinationKind.Any ? plain : !plain;
	}

	public bool Equals(CombinedState? other) => other is not null && Kind == other.Kind && Parts.AsSpan().SequenceEqual(other.Parts.AsSpan());

	public override int GetHashCode()
	{
		var hash = new HashCode();
		hash.Add(Kind);
		foreach (var part in Parts)
		{
			hash.Add(part);
		}

		return hash.ToHashCode();
	}

	public override string ToString() => $"{Kind}({string.Join(", ", Parts)})";
}

public enum CompareSign
{
	Less,
	LessOrEqual,
	Greater,
	GreaterOrEqual,

	/// <summary>Only for whole numbers. An axis is hardly ever exactly at a place, so it can't be compared like this.</summary>
	Equal,

	/// <inheritdoc cref="Equal"/>
	NotEqual,
}

/// <summary>
/// A button that is pressed while an axis or a value is, for example, below a number or below another one: <c>brake &lt; 0.2</c>.
/// </summary>
/// <remarks>
/// A value counts as it was measured, in its own unit: <c>speed &gt; 200</c>. It changes back 1 % of the other number past it, and at once if
/// it <see cref="IComputedValueSource.IsWhole"/>. The axis counts as it is read, from 0 to 1 or from -1 to 1. So that it doesn't flicker, it changes back only
/// <see cref="Margin"/> past the number, or halfway to the end of the axis if that is nearer. For another margin, take <see cref="StateExtensions.InZone(IAxisSource, double, double, double?, ZoneEntry, ZoneSettings?)"/>.
/// </remarks>
public sealed record ComparedState : IButtonSource
{
	public required INumberSource Value { get; init; }
	public required CompareSign Sign { get; init; }

	/// <summary>What it is compared with, if <see cref="Other"/> is null.</summary>
	public double Number { get; init; }

	/// <summary>How far past the other number the value has to go before it changes back.</summary>
	public const double Margin = AxisZoneState.DefaultMargin;

	/// <summary>Compares with another axis instead of <see cref="Number"/>, or a value with another value.</summary>
	public INumberSource? Other { get; init; }

	public void FillDevices(ICollection<int> deviceIds)
	{
		Value.FillDevices(deviceIds);
		Other?.FillDevices(deviceIds);
	}

	public static CompareSign Opposite(CompareSign sign) => sign switch
	{
		CompareSign.Less => CompareSign.GreaterOrEqual,
		CompareSign.LessOrEqual => CompareSign.Greater,
		CompareSign.Greater => CompareSign.LessOrEqual,
		CompareSign.GreaterOrEqual => CompareSign.Less,
		CompareSign.Equal => CompareSign.NotEqual,
		_ => CompareSign.Equal,
	};

	/// <summary>How far past the other number it has to go: never as far as the end of the axis, where it couldn't get past.</summary>
	/// <param name="sign">How it is compared.</param>
	/// <param name="other">What it is compared with.</param>
	/// <param name="lowest">See <see cref="AxisArithmetic.Lowest"/>.</param>
	/// <param name="margin">The most that it is, see <see cref="ZoneSettings.Margin"/>.</param>
	public static double MarginAt(CompareSign sign, double other, double lowest, double margin = Margin) =>
		Math.Min(margin, Math.Max(0.0, sign is CompareSign.Less or CompareSign.LessOrEqual ? 1.0 - other : other - lowest) / 2.0);

	/// <summary>The same for a value, which has no end.</summary>
	/// <param name="other">What it is compared with.</param>
	/// <param name="isWhole">See <see cref="IComputedValueSource.IsWhole"/>.</param>
	/// <param name="share">See <see cref="ZoneSettings.ValueMargin"/>.</param>
	public static double MarginAt(double other, bool isWhole, double share = ValueMargin) => isWhole ? 0.0 : Math.Abs(other) * share;

	/// <summary>How far past the other number a value has to go, as a share of that number.</summary>
	public const double ValueMargin = 0.01;

	/// <param name="value">What is compared.</param>
	/// <param name="sign">How.</param>
	/// <param name="other">What it is compared with.</param>
	/// <param name="margin">See <see cref="Margin"/>.</param>
	/// <param name="wasOn">Whether it has held until now.</param>
	public static bool Holds(double value, CompareSign sign, double other, double margin, bool wasOn)
	{
		// Without one it is as if it had been off: "> 0" has to end at 0.
		if (wasOn && margin > 0)
		{
			return sign is CompareSign.Less or CompareSign.LessOrEqual ? value <= other + margin : value >= other - margin;
		}

		return sign switch
		{
			CompareSign.Less => value < other,
			CompareSign.LessOrEqual => value <= other,
			CompareSign.Greater => value > other,
			CompareSign.GreaterOrEqual => value >= other,
			CompareSign.Equal => value.Equals(other),
			_ => !value.Equals(other),
		};
	}
}

/// <summary>One end of a <see cref="RangeState"/>.</summary>
public readonly record struct RangeLimit
{
	/// <summary>Where it is, if <see cref="Other"/> is null.</summary>
	public double Number { get; init; }

	/// <summary>The place of this axis instead of <see cref="Number"/>, or the number of this value.</summary>
	public INumberSource? Other { get; init; }

	/// <summary>Whether the value may also be exactly there.</summary>
	public required bool IsIncluded { get; init; }

	internal CompareSign Sign(bool isLower) => (isLower, IsIncluded) switch
	{
		(true, true) => CompareSign.GreaterOrEqual, (true, _) => CompareSign.Greater, (_, true) => CompareSign.LessOrEqual, _ => CompareSign.Less,
	};
}

/// <summary>
/// A button that is pressed while an axis or a value is between two others or two numbers: <c>brake.InRange(0.2, 0.6, includeLower: false)</c>.
/// At each end, it changes back like a <see cref="ComparedState"/>, but at the latest a quarter of its own width past it. Without data of any of them, it has none either.
/// </summary>
public sealed record RangeState : IButtonSource
{
	public required INumberSource Value { get; init; }
	public required RangeLimit Lower { get; init; }
	public required RangeLimit Upper { get; init; }

	/// <summary>It is one of the parts that a value is divided into, see <see cref="StateExtensions.InZone(IComputedValueSource, double, double)"/>. It works the same: an editor shows it with the others.</summary>
	public bool IsZone { get; init; }

	public void FillDevices(ICollection<int> deviceIds)
	{
		Value.FillDevices(deviceIds);
		Lower.Other?.FillDevices(deviceIds);
		Upper.Other?.FillDevices(deviceIds);
	}

	/// <summary>How far past one of its ends a value may still be at most. Otherwise a narrow range would stay on far outside. Nothing for a single number.</summary>
	public static double MostMargin(double lower, double upper) => Math.Max(0.0, upper - lower) / 4.0;

	/// <summary>Whether no number can be in it.</summary>
	/// <param name="isWhole">Only whole numbers count: there is none between 1 and 2.</param>
	public static bool IsEmpty(double lower, double upper, bool isLowerIncluded, bool isUpperIncluded, bool isWhole = false) => isWhole
		? (isLowerIncluded ? Math.Ceiling(lower) : Math.Floor(lower) + 1.0) > (isUpperIncluded ? Math.Floor(upper) : Math.Ceiling(upper) - 1.0)
		: lower > upper || lower.Equals(upper) && !(isLowerIncluded && isUpperIncluded);
}

/// <summary>A button that is pressed while a layer is active, also while one is that is based on it. See <see cref="Layer.IsActive"/>.</summary>
/// <param name="Layer">The layer, or its name.</param>
public sealed record LayerState(LayerReference Layer) : IButtonSource
{
	public void FillDevices(ICollection<int> deviceIds)
	{
	}

	public bool Equals(LayerState? other) => other is not null && LayerReference.LayerNameComparer.Equals(Layer, other.Layer);
	public override int GetHashCode() => LayerReference.LayerNameComparer.GetHashCode(Layer);
	public override string ToString() => $"{Layer.LayerName} is active";
}

/// <summary>
/// States that are made from others. The operators say the same:
/// <code>
/// var ready = !gearDown &amp; (brake &lt; 0.2 | landing.IsActive);
/// var same = State.AllOf(!gearDown, State.AnyOf(brake &lt; 0.2, landing.IsActive));
/// </code>
/// </summary>
public static class State
{
	public static CombinedState AllOf(params ImmutableArray<IButtonSource> parts) => Of(CombinationKind.All, parts);
	public static CombinedState AnyOf(params ImmutableArray<IButtonSource> parts) => Of(CombinationKind.Any, parts);
	public static CombinedState NoneOf(params ImmutableArray<IButtonSource> parts) => Of(CombinationKind.None, parts);
	public static CombinedState NotAllOf(params ImmutableArray<IButtonSource> parts) => Of(CombinationKind.NotAll, parts);

	private static CombinedState Of(CombinationKind kind, ImmutableArray<IButtonSource> parts) => new() { Kind = kind, Parts = parts };
}

/// <summary>Combines and compares inputs, see <see cref="State"/>.</summary>
public static class CombinationExtensions
{
	extension(IButtonSource)
	{
		/// <summary>Pressed while both are. <c>a &amp; b &amp; c</c> is one group of three.</summary>
		public static IButtonSource operator &(IButtonSource left, IButtonSource right) => Join(CombinationKind.All, left, right);

		/// <summary>Pressed while at least one is. <c>a | b | c</c> is one group of three.</summary>
		public static IButtonSource operator |(IButtonSource left, IButtonSource right) => Join(CombinationKind.Any, left, right);

		/// <summary>The same as <see cref="StateExtensions.Inverted"/>.</summary>
		public static IButtonSource operator !(IButtonSource source) => source.Inverted();
	}

	extension(IAxisSource)
	{
		public static IButtonSource operator <(IAxisSource value, double number) => Compare(value, CompareSign.Less, number);
		public static IButtonSource operator >(IAxisSource value, double number) => Compare(value, CompareSign.Greater, number);
		public static IButtonSource operator <=(IAxisSource value, double number) => Compare(value, CompareSign.LessOrEqual, number);
		public static IButtonSource operator >=(IAxisSource value, double number) => Compare(value, CompareSign.GreaterOrEqual, number);
		public static IButtonSource operator <(IAxisSource value, IAxisSource other) => Compare(value, CompareSign.Less, other);
		public static IButtonSource operator >(IAxisSource value, IAxisSource other) => Compare(value, CompareSign.Greater, other);
		public static IButtonSource operator <=(IAxisSource value, IAxisSource other) => Compare(value, CompareSign.LessOrEqual, other);
		public static IButtonSource operator >=(IAxisSource value, IAxisSource other) => Compare(value, CompareSign.GreaterOrEqual, other);
	}

	extension(IAxisSource value)
	{
		/// <summary>Pressed while the axis is from <paramref name="lower"/> to <paramref name="upper"/>, as it is read. See <see cref="RangeState"/>.</summary>
		/// <param name="lower">A number, or another axis.</param>
		/// <param name="upper">A number, or another axis.</param>
		/// <param name="includeLower">Whether it may also be exactly at <paramref name="lower"/>.</param>
		/// <param name="includeUpper">Whether it may also be exactly at <paramref name="upper"/>.</param>
		public RangeState InRange(double lower, double upper, bool includeLower = true, bool includeUpper = true) =>
			Between(value, new() { Number = lower, IsIncluded = includeLower }, new() { Number = upper, IsIncluded = includeUpper });

		/// <inheritdoc cref="InRange(IAxisSource, double, double, bool, bool)"/>
		public RangeState InRange(IAxisSource lower, double upper, bool includeLower = true, bool includeUpper = true) =>
			Between(value, new() { Other = lower, IsIncluded = includeLower }, new() { Number = upper, IsIncluded = includeUpper });

		/// <inheritdoc cref="InRange(IAxisSource, double, double, bool, bool)"/>
		public RangeState InRange(double lower, IAxisSource upper, bool includeLower = true, bool includeUpper = true) =>
			Between(value, new() { Number = lower, IsIncluded = includeLower }, new() { Other = upper, IsIncluded = includeUpper });

		/// <inheritdoc cref="InRange(IAxisSource, double, double, bool, bool)"/>
		public RangeState InRange(IAxisSource lower, IAxisSource upper, bool includeLower = true, bool includeUpper = true) =>
			Between(value, new() { Other = lower, IsIncluded = includeLower }, new() { Other = upper, IsIncluded = includeUpper });
	}

	// The same for values. An axis can't be compared with one: its place is no number in any unit.
	extension(IComputedValueSource)
	{
		public static IButtonSource operator <(IComputedValueSource value, double number) => Compare(value, CompareSign.Less, number);
		public static IButtonSource operator >(IComputedValueSource value, double number) => Compare(value, CompareSign.Greater, number);
		public static IButtonSource operator <=(IComputedValueSource value, double number) => Compare(value, CompareSign.LessOrEqual, number);
		public static IButtonSource operator >=(IComputedValueSource value, double number) => Compare(value, CompareSign.GreaterOrEqual, number);

		/// <summary>Only for a value that <see cref="IComputedValueSource.IsWhole"/>.</summary>
		public static IButtonSource operator ==(IComputedValueSource value, double number) => Compare(value, CompareSign.Equal, number);

		/// <inheritdoc cref="op_Equality(IComputedValueSource, double)"/>
		public static IButtonSource operator !=(IComputedValueSource value, double number) => Compare(value, CompareSign.NotEqual, number);

		public static IButtonSource operator <(IComputedValueSource value, IComputedValueSource other) => Compare(value, CompareSign.Less, other);
		public static IButtonSource operator >(IComputedValueSource value, IComputedValueSource other) => Compare(value, CompareSign.Greater, other);
		public static IButtonSource operator <=(IComputedValueSource value, IComputedValueSource other) => Compare(value, CompareSign.LessOrEqual, other);
		public static IButtonSource operator >=(IComputedValueSource value, IComputedValueSource other) => Compare(value, CompareSign.GreaterOrEqual, other);
	}

	extension(IComputedValueSource value)
	{
		/// <summary>Pressed while the value is the same as <paramref name="other"/>. C# takes <c>==</c> between two of them for the question whether it is the same object.</summary>
		public IButtonSource EqualTo(IComputedValueSource other) => Compare(value, CompareSign.Equal, other);

		/// <summary>Pressed while the value is from <paramref name="lower"/> to <paramref name="upper"/>, in its own unit. See <see cref="RangeState"/>.</summary>
		/// <param name="lower">A number, or another value.</param>
		/// <param name="upper">A number, or another value.</param>
		/// <param name="includeLower">Whether it may also be exactly <paramref name="lower"/>.</param>
		/// <param name="includeUpper">Whether it may also be exactly <paramref name="upper"/>.</param>
		public RangeState InRange(double lower, double upper, bool includeLower = true, bool includeUpper = true) =>
			Between(value, new() { Number = lower, IsIncluded = includeLower }, new() { Number = upper, IsIncluded = includeUpper });

		/// <inheritdoc cref="InRange(IComputedValueSource, double, double, bool, bool)"/>
		public RangeState InRange(IComputedValueSource lower, double upper, bool includeLower = true, bool includeUpper = true) =>
			Between(value, new() { Other = lower, IsIncluded = includeLower }, new() { Number = upper, IsIncluded = includeUpper });

		/// <inheritdoc cref="InRange(IComputedValueSource, double, double, bool, bool)"/>
		public RangeState InRange(double lower, IComputedValueSource upper, bool includeLower = true, bool includeUpper = true) =>
			Between(value, new() { Number = lower, IsIncluded = includeLower }, new() { Other = upper, IsIncluded = includeUpper });

		/// <inheritdoc cref="InRange(IComputedValueSource, double, double, bool, bool)"/>
		public RangeState InRange(IComputedValueSource lower, IComputedValueSource upper, bool includeLower = true, bool includeUpper = true) =>
			Between(value, new() { Other = lower, IsIncluded = includeLower }, new() { Other = upper, IsIncluded = includeUpper });
	}

	private static RangeState Between(INumberSource value, RangeLimit lower, RangeLimit upper) => new() { Value = value, Lower = lower, Upper = upper };
	private static ComparedState Compare(INumberSource value, CompareSign sign, double number) => new() { Value = value, Sign = sign, Number = number };
	private static ComparedState Compare(INumberSource value, CompareSign sign, INumberSource other) => new() { Value = value, Sign = sign, Other = other };

	// C# works from the left, so only a group on that side is the same one going on. One on the right was in brackets.
	private static CombinedState Join(CombinationKind kind, IButtonSource left, IButtonSource right) => new()
	{
		Kind = kind, Parts = left is CombinedState group && group.Kind == kind ? group.Parts.Add(right) : [left, right],
	};
}
