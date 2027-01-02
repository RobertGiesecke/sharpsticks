using System.Runtime.CompilerServices;

namespace SharpSticks.InputAbstractions;

/// <summary>When a rule of an <see cref="OutputTarget{T}"/> holds: while a button or state is on, or while a layer is active.</summary>
/// <remarks>A layer is also active while one that is based on it is.</remarks>
public union OutputCondition(IButtonSource, Layer);

/// <summary>What an output shows as long as a condition holds.</summary>
public readonly record struct OutputRule<T>(OutputCondition When, T Value) where T : struct
{
	/// <summary>Goes from one value to another along an axis. That needs <see cref="FollowsAxisAttribute"/> in what the output shows.</summary>
	/// <remarks>
	/// While the axis has no data, such as that of a stick that isn't connected, the rule doesn't hold, and the next one gets its turn.
	/// </remarks>
	/// <param name="along">The axis, as it is read: inverted ones and those from 0 to 1 too.</param>
	/// <param name="lowEnd">What it shows where the axis reads the lowest.</param>
	/// <param name="highEnd">What it shows where the axis reads 1.</param>
	public OutputRule(IAxisSource along, T lowEnd, T highEnd) : this(default(OutputCondition), lowEnd)
	{
		Along = along ?? throw new ArgumentNullException(nameof(along));
		HighEnd = highEnd;
	}

	/// <summary>
	/// Each part of an axis has its own value, which can also go over into another one there. Only that needs <see cref="FollowsAxisAttribute"/>.
	/// </summary>
	/// <remarks>Where the axis is in none of the zones, the rule doesn't hold, and the next one gets its turn.</remarks>
	/// <param name="along">The axis, as it is read: inverted ones and those from 0 to 1 too. Or a value, such as a speed in a game.</param>
	/// <param name="zones">From the lowest to the highest.</param>
	public OutputRule(INumberSource along, ImmutableArray<OutputZone<T>> zones) : this(default(OutputCondition), zones.IsDefaultOrEmpty ? default : zones[0].Value)
	{
		Along = along ?? throw new ArgumentNullException(nameof(along));
		Zones = zones.IsDefaultOrEmpty ? throw new ArgumentException("There has to be at least one zone.", nameof(zones)) : zones;
		HighEnd = zones[^1].FadeTo ?? zones[^1].Value;
	}

	/// <summary>An axis or a value. Null if it shows the same all the time.</summary>
	public INumberSource? Along { get; }

	/// <summary>What it shows where the axis reads 1. <see cref="Value"/> is the other end. Only with <see cref="Along"/>.</summary>
	public T HighEnd { get; }

	/// <summary>The parts of the axis, if they have values of their own. Default if it goes from one end to the other, which a value never does: it has no ends.</summary>
	public ImmutableArray<OutputZone<T>> Zones { get; }

	/// <summary>When a rule along an axis counts. Without it, it always does.</summary>
	public OutputCondition OnlyWhile
	{
		get => When;
		init => When = value;
	}
}

/// <summary>A part of an axis or of a value, and what an output shows there. See <see cref="OutputRule{T}(INumberSource,ImmutableArray{OutputZone{T}})"/>.</summary>
/// <param name="From">The lower edge, in the range that the axis reads, or the lowest number of the value in its own unit.</param>
/// <param name="To">The upper edge. For a single whole number the same as <paramref name="From"/>.</param>
/// <param name="Value">What it shows, or what it shows at the lower edge.</param>
public readonly record struct OutputZone<T>(double From, double To, T Value) where T : struct
{
	/// <summary>It goes over into this one, up to the upper edge.</summary>
	public T? FadeTo { get; init; }
}

/// <summary>How far past an edge of its zone an axis has to be before another zone counts, so that nothing flickers there.</summary>
internal static class OutputZones
{
	public const double Margin = AxisZoneState.DefaultMargin;

	/// <summary>The edges with the margin. It is less beside something narrow, which could be skipped otherwise, and for a narrow zone.</summary>
	/// <param name="zones">From the lowest to the highest.</param>
	/// <param name="along">What they are on.</param>
	public static (double Low, double High)[] Outer(ReadOnlySpan<(double From, double To)> zones, INumberSource along) =>
		along is IComputedValueSource { IsWhole: var isWhole } ? Outer(zones, double.NegativeInfinity, double.PositiveInfinity, edge => ValueZones.MarginAt(edge, isWhole))
			: Outer(zones, AxisArithmetic.Lowest((IAxisSource)along), 1.0, static _ => Margin);

	/// <param name="zones">From the lowest to the highest.</param>
	/// <param name="lowest">The end of what they are on.</param>
	/// <param name="highest">The other end.</param>
	/// <param name="marginAt">For an edge with much room beside it.</param>
	public static (double Low, double High)[] Outer(ReadOnlySpan<(double From, double To)> zones, double lowest, double highest, Func<double, double> marginAt)
	{
		var outer = new (double, double)[zones.Length];
		for (var index = 0; index < outer.Length; index++)
		{
			var (from, to) = zones[index];
			var (before, after) = (index == 0 ? lowest : zones[index - 1].To, index == outer.Length - 1 ? highest : zones[index + 1].From);
			outer[index] = (
				from - Math.Min(Beside(from, from - before, index == 0 ? 0.0 : Width(zones[index - 1])), RangeState.MostMargin(from, to)),
				to + Math.Min(Beside(to, after - to, index == outer.Length - 1 ? 0.0 : Width(zones[index + 1])), RangeState.MostMargin(from, to)));
		}

		return outer;

		static double Width((double From, double To) zone) => zone.To - zone.From;
		double Beside(double edge, double gap, double zone) => Math.Min(marginAt(edge), (gap > 0.0 ? gap : zone) / 2.0);
	}
}

/// <summary>An <see cref="OutputZone{T}"/> for whoever knows the values only as objects.</summary>
internal readonly record struct AnyOutputZone(double From, double To, object Value, object? FadeTo = null);

/// <summary>A rule for whoever knows the values only as objects, such as a profile.</summary>
/// <param name="When">Empty for one along an axis that always counts.</param>
/// <param name="Value">What it shows, or what it shows at the low end.</param>
/// <param name="Along">Null if it shows the same value all the time.</param>
/// <param name="HighEnd">Only with <paramref name="Along"/>.</param>
internal readonly record struct AnyOutputRule(OutputCondition When, object Value, INumberSource? Along = null, object? HighEnd = null)
{
	/// <summary>If it has any, they count, and not the two ends.</summary>
	public ImmutableArray<AnyOutputZone> Zones { get; init; } = [];

	/// <summary>All the values that are written in it.</summary>
	public IEnumerable<object> Values => Zones.IsDefaultOrEmpty
		? HighEnd is null ? [Value] : [Value, HighEnd]
		: Zones.SelectMany(static zone => zone.FadeTo is null ? (object[])[zone.Value] : [zone.Value, zone.FadeTo]);
}

/// <summary>
/// An output that isn't just on or off, such as a light with a color. SharpSticks knows nothing about its values: whoever writes
/// the output also defines their type. Derive from <see cref="OutputTarget{T}"/>.
/// </summary>
public abstract record OutputTarget
{
	/// <summary>Only <see cref="OutputTarget{T}"/> derives from this.</summary>
	private protected OutputTarget()
	{
	}

	/// <summary>What its values are.</summary>
	internal abstract Type ValueType { get; }

	/// <summary>For whoever knows the values only as objects, such as a profile. Each has to be a <see cref="ValueType"/>.</summary>
	internal abstract OutputRules WithRules(IEnumerable<AnyOutputRule> rules);

	/// <summary>The state outside that one of its values sets, see <see cref="INamesOutsideState{T}"/>. Null if it names none.</summary>
	/// <param name="value">A <see cref="ValueType"/>.</param>
	internal abstract CircleControl? OutsideOf(object value);
}

/// <typeparam name="T">
/// A small record struct or an enum. What it shows is compared all the time, and a struct without an <c>Equals</c> of its own takes
/// new memory for each comparison. For something that is only on or off, a <see cref="ButtonTarget"/> can do more: routes, zones and
/// macros press it.
/// </typeparam>
public abstract record OutputTarget<T> : OutputTarget where T : struct
{
	/// <summary>
	/// Makes what sets the values. Called once when a runtime is built, and only by one that really runs, so this is where it may
	/// open its device. See <see cref="IOutputSink{T}"/> for what it has to do.
	/// </summary>
	public abstract IOutputSink<T> CreateRuntimeSink(IOutputSinkContext context);

	/// <summary>What it shows, and when. The first rule that holds counts. If none does, the device decides again.</summary>
	public OutputRules<T> Show(params ImmutableArray<OutputRule<T>> rules) => new() { Target = this, Rules = rules };

	/// <summary>Shows one value as long as the condition holds. If it doesn't, the device decides again.</summary>
	public OutputRules<T> ShowWhile(OutputCondition when, T value) => new() { Target = this, Rules = [new(when, value)] };

	/// <summary>Goes from one value to another along an axis, see <see cref="OutputRule{T}(IAxisSource,T,T)"/>.</summary>
	/// <param name="axis">The axis.</param>
	/// <param name="lowEnd">What it shows where the axis reads the lowest.</param>
	/// <param name="highEnd">What it shows where the axis reads 1.</param>
	/// <param name="onlyWhile">When it does. Without it, always. If it doesn't, the device decides again.</param>
	// "new()" could be zones too.
	[OverloadResolutionPriority(1)]
	public OutputRules<T> ShowAlong(IAxisSource axis, T lowEnd, T highEnd, OutputCondition onlyWhile = default) =>
		new() { Target = this, Rules = [new(axis, lowEnd, highEnd) { OnlyWhile = onlyWhile }] };

	/// <summary>Each part of an axis or of a value shows something of its own, see <see cref="OutputRule{T}(INumberSource,ImmutableArray{OutputZone{T}})"/>.</summary>
	/// <param name="axis">The axis or the value.</param>
	/// <param name="zones">From the lowest to the highest. Where there is none, the device decides again.</param>
	/// <param name="onlyWhile">When it does. Without it, always.</param>
	public OutputRules<T> ShowAlong(INumberSource axis, ImmutableArray<OutputZone<T>> zones, OutputCondition onlyWhile = default) =>
		new() { Target = this, Rules = [new(axis, zones) { OnlyWhile = onlyWhile }] };

	internal sealed override Type ValueType => typeof(T);

	internal sealed override OutputRules WithRules(IEnumerable<AnyOutputRule> rules) => new OutputRules<T>
	{
		Target = this,
		Rules =
		[
			..rules.Select(static rule => rule switch
			{
				{ Along: { } axis, Zones: { IsDefaultOrEmpty: false } zones } => new OutputRule<T>(axis, [..zones.Select(static zone => new OutputZone<T>(zone.From, zone.To, (T)zone.Value) { FadeTo = (T?)zone.FadeTo })]) { OnlyWhile = rule.When },
				{ Along: IAxisSource axis } => new OutputRule<T>(axis, (T)rule.Value, (T)rule.HighEnd!) { OnlyWhile = rule.When },
				_ => new OutputRule<T>(rule.When, (T)rule.Value),
			}),
		],
	};

	internal sealed override CircleControl? OutsideOf(object value) =>
		this is INamesOutsideState<T> names ? CircleControl.OfOutsideName(names.OutsideStateOf((T)value)) : CircleControl.OfOutside(this);
}

/// <summary>Given to <see cref="OutputTarget{T}.CreateRuntimeSink"/>. What is added later doesn't change the classes that get it.</summary>
public interface IOutputSinkContext
{
	/// <summary>
	/// The client of a connection, which everything with equal settings shares. Whoever has opened the output gives the client back after it has
	/// closed the output, so don't dispose it.
	/// </summary>
	TClient Open<TClient>(Connection<TClient> connection) where TClient : class, IDisposable =>
		throw new NotSupportedException("There are no connections here.");

	/// <inheritdoc cref="IRuntimeContext.Follow{T}"/>
	FollowedSettings<T> Follow<T>(T? chosen = null) where T : SharedSettings<T>, new() => new(chosen ?? new());
}

/// <summary>The side of an <see cref="OutputTarget{T}"/> that a running setup uses.</summary>
/// <remarks>
/// <para>
/// One that opens something also implements <see cref="IDisposable"/>. The runtime calls <see cref="Release"/> before it closes it, so
/// closing changes nothing at the device, but waits until the last value has reached it. It can also implement
/// <see cref="IReportsProblem"/>, to say why it doesn't work.
/// </para>
/// <para>
/// When a profile is applied anew, the sinks of the new version are made while the old ones are still open, so for the same device they
/// should share one connection and count who uses it. If both versions have an equal output, the old one isn't released, and the new one
/// is told its value even if that is the same. The device shouldn't be told twice.
/// </para>
/// </remarks>
public interface IOutputSink<in T> where T : struct
{
	/// <summary>
	/// Called on the frame loop, only when the value changes. It must not wait for a device, and shouldn't allocate: a slow device gets
	/// a thread of its own, which writes the newest value.
	/// </summary>
	void Set(T value);

	/// <summary>
	/// No rule holds anymore, or nothing runs: the device decides again what it shows. Also called once if nothing was set before, after a
	/// crash. A device that can't decide by itself is told a value here, see <see cref="ShownWithoutRuleAttribute"/>.
	/// </summary>
	void Release();
}

/// <summary>All that one output shows. See <see cref="OutputTarget{T}.Show"/>.</summary>
public abstract record OutputRules
{
	private protected OutputRules()
	{
	}

	internal abstract OutputTarget Of { get; }

	internal abstract int Count { get; }

	/// <summary>A new object each time, so not for the frame loop.</summary>
	internal abstract AnyOutputRule this[int rule] { get; }

	/// <summary>Everything that is wrong with the rules along an axis, or null.</summary>
	internal abstract string? WhyNotAlong { get; }

	/// <summary>Opens the output. Written here and not in the runtime, because only here its type of values is known.</summary>
	internal abstract RuntimeOutput Open(IOutputSinkContext context);
}

/// <inheritdoc cref="OutputRules"/>
public sealed record OutputRules<T> : OutputRules where T : struct
{
	public required OutputTarget<T> Target { get; init; }

	/// <summary>The first one that holds counts.</summary>
	public required ImmutableArray<OutputRule<T>> Rules { get; init; }

	internal override OutputTarget Of => Target;
	internal override int Count => Rules.Length;
	internal override AnyOutputRule this[int rule] => Rules[rule] is var one ? new(one.When, one.Value, one.Along, one.Along is null ? null : one.HighEnd)
	{
		Zones = one.Zones.IsDefault ? [] : [..one.Zones.Select(static zone => new AnyOutputZone(zone.From, zone.To, zone.Value, zone.FadeTo))],
	} : default;

	internal override string? WhyNotAlong
	{
		get
		{
			var between = AxisBlends.Find(Target);
			foreach (var rule in Rules)
			{
				if (rule.Along is null)
				{
					continue;
				}

				if (rule.Along is MouseAxisBinding { Mode: MouseAxisMode.Delta })
				{
					return $"The output {Target} can't follow the movement of the mouse. It needs a position, which the mouse only has as a virtual stick.";
				}

				if (!rule.Zones.IsDefault)
				{
					if (WhyNotZones(rule, between) is { } wrong)
					{
						return wrong;
					}

					continue;
				}

				if (between is null)
				{
					return $"The output {Target} can't follow an axis, because nothing in what it shows has [FollowsAxis].";
				}

				if (!EqualityComparer<T>.Default.Equals(between(rule.Value, rule.HighEnd, 1.0), rule.HighEnd))
				{
					return $"The output {Target} can't go from {rule.Value} to {rule.HighEnd}. Only what has [FollowsAxis] can be different at the two ends.";
				}
			}

			return null;
		}
	}

	private string? WhyNotZones(in OutputRule<T> rule, Func<T, T, double, T>? between)
	{
		var value = rule.Along as IComputedValueSource;
		var (end, highest) = value is null ? (AxisArithmetic.Lowest((IAxisSource)rule.Along!), 1.0) : (double.MinValue, double.MaxValue);
		var isWhole = value?.IsWhole == true;
		var isFirst = true;
		foreach (var zone in rule.Zones)
		{
			// A whole number is in one zone only, so the next one begins above it.
			var isInPlace = isWhole ? (isFirst || zone.From > end) && zone.To >= zone.From && double.IsInteger(zone.From) && double.IsInteger(zone.To) : zone.From >= end && zone.To > zone.From;
			isFirst = false;
			if (!isInPlace || !(zone.To <= highest))
			{
				return FormattableString.Invariant($"The output {Target} has a zone from {zone.From} to {zone.To} that can't be there. They go from the lowest to the highest{(value is null ? ", within what the axis reads" : isWhole ? ", with whole numbers as their edges" : null)}, and not over each other.");
			}

			end = zone.To;
			if (zone.FadeTo is not { } to)
			{
				continue;
			}

			if (between is null)
			{
				return $"The output {Target} can't go over from one value to another, because nothing in what it shows has [FollowsAxis].";
			}

			if (!EqualityComparer<T>.Default.Equals(between(zone.Value, to, 1.0), to))
			{
				return $"The output {Target} can't go from {zone.Value} to {to}. Only what has [FollowsAxis] can change within a zone.";
			}
		}

		return null;
	}

	internal override RuntimeOutput Open(IOutputSinkContext context) => new Output(Target.CreateRuntimeSink(context), Rules, AxisBlends.Find(Target));

	private sealed class Output(IOutputSink<T> sink, ImmutableArray<OutputRule<T>> rules, Func<T, T, double, T>? between) : RuntimeOutput
	{
		/// <summary>An axis always moves a little. What it does within this much changes nothing.</summary>
		private const double Still = 0.002;

		/// <summary>How far the axis has to be past the border of a step. Otherwise a light would flicker where somebody leaves the axis there.</summary>
		private const double Past = 0.01;

		private T? _Set;

		/// <summary>The rule along an axis that has set it, or -1.</summary>
		private int _Along = -1;

		/// <summary>Where the axis was then.</summary>
		private double _At;

		/// <summary>The zone of that rule.</summary>
		private int _Zone;

		public override object Sink => sink;

		public override void Set(int rule)
		{
			_Along = -1;
			SetTo(rules.ItemRef(rule).Value);
		}

		public override void SetAlong(int rule, in AxisPlace place)
		{
			ref readonly var one = ref rules.ItemRef(rule);
			var at = place.At;
			var isNew = _Along != rule || _Zone != place.Zone;
			var (low, high) = (one.Value, one.HighEnd);
			if (!one.Zones.IsDefault)
			{
				ref readonly var zone = ref one.Zones.ItemRef(place.Zone);
				low = zone.Value;
				if (zone.FadeTo is not { } to)
				{
					if (!isNew)
					{
						return;
					}

					(_Along, _Zone, _At) = (rule, place.Zone, at);
					SetTo(low);
					return;
				}

				high = to;
			}

			if (isNew)
			{
				(_Along, _Zone, _At) = (rule, place.Zone, at);
				SetTo(between!(low, high, at));
				return;
			}

			// The ends count at once, or a light could stay a little on.
			var isEnd = at is <= 0.0 or >= 1.0;
			if (at == _At || (!isEnd && Math.Abs(at - _At) < Still / place.Share))
			{
				return;
			}

			var value = between!(low, high, at);
			var past = Math.Min(Past / place.Share, 0.25);
			if (Shows(value) || (!isEnd && Shows(between(low, high, at > _At ? at - past : at + past))))
			{
				return;
			}

			_At = at;
			SetTo(value);
		}

		private bool Shows(T value) => _Set is { } set && EqualityComparer<T>.Default.Equals(set, value);

		private void SetTo(T value)
		{
			// Two rules can show the same.
			if (!Shows(value))
			{
				_Set = value;
				sink.Set(value);
			}
		}

		public override void SetFirstOf(OutputRules other)
		{
			_Along = -1;
			_Set = ((OutputRules<T>)other).Rules[0].Value;
			sink.Set(_Set.Value);
		}

		public override void Release()
		{
			_Along = -1;
			_Set = null;
			sink.Release();
		}
	}
}

/// <summary>Where the axis of a rule is.</summary>
/// <param name="At">From 0 to 1 within the zone.</param>
/// <param name="Zone">0 for a rule without zones.</param>
/// <param name="Share">How much of the axis the zone takes, up to 1.</param>
internal readonly record struct AxisPlace(double At, int Zone = 0, double Share = 1.0);

/// <summary>An open output that only knows its values by the place of their rule. So the frame loop needs nothing for each type.</summary>
internal abstract class RuntimeOutput
{
	/// <summary>What the class of somebody else has made.</summary>
	public abstract object Sink { get; }

	/// <summary>Shows the value of a rule.</summary>
	public abstract void Set(int rule);

	/// <summary>Shows what a rule along an axis has there.</summary>
	/// <param name="rule">The place of the rule.</param>
	/// <param name="place">Where the axis is.</param>
	public abstract void SetAlong(int rule, in AxisPlace place);

	/// <summary>Shows the first value of other rules for an equal output, whether or not they hold.</summary>
	public abstract void SetFirstOf(OutputRules other);

	public abstract void Release();
}
