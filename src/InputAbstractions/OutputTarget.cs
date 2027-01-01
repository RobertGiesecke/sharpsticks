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

	/// <summary>Null if it shows the same value all the time.</summary>
	public IAxisSource? Along { get; }

	/// <summary>What it shows where the axis reads 1. <see cref="Value"/> is the other end. Only with <see cref="Along"/>.</summary>
	public T HighEnd { get; }

	/// <summary>When a rule along an axis counts. Without it, it always does.</summary>
	public OutputCondition OnlyWhile
	{
		get => When;
		init => When = value;
	}
}

/// <summary>A rule for whoever knows the values only as objects, such as a profile.</summary>
/// <param name="When">Empty for one along an axis that always counts.</param>
/// <param name="Value">What it shows, or what it shows at the low end.</param>
/// <param name="Along">Null if it shows the same value all the time.</param>
/// <param name="HighEnd">Only with <paramref name="Along"/>.</param>
internal readonly record struct AnyOutputRule(OutputCondition When, object Value, IAxisSource? Along = null, object? HighEnd = null);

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
/// A small struct or an enum. For something that is only on or off, a <see cref="ButtonTarget"/> can do more: routes, zones and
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
	public OutputRules<T> ShowAlong(IAxisSource axis, T lowEnd, T highEnd, OutputCondition onlyWhile = default) =>
		new() { Target = this, Rules = [new(axis, lowEnd, highEnd) { OnlyWhile = onlyWhile }] };

	internal sealed override Type ValueType => typeof(T);

	internal sealed override OutputRules WithRules(IEnumerable<AnyOutputRule> rules) => new OutputRules<T>
	{
		Target = this,
		Rules =
		[
			..rules.Select(static rule => rule.Along is { } axis
				? new OutputRule<T>(axis, (T)rule.Value, (T)rule.HighEnd!) { OnlyWhile = rule.When }
				: new OutputRule<T>(rule.When, (T)rule.Value)),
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
	internal override AnyOutputRule this[int rule] => Rules[rule] is var one ? new(one.When, one.Value, one.Along, one.Along is null ? null : one.HighEnd) : default;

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

		public override object Sink => sink;

		public override void Set(int rule)
		{
			_Along = -1;
			SetTo(rules.ItemRef(rule).Value);
		}

		public override void SetAlong(int rule, double at)
		{
			ref readonly var ends = ref rules.ItemRef(rule);
			if (_Along != rule)
			{
				_Along = rule;
				_At = at;
				SetTo(between!(ends.Value, ends.HighEnd, at));
				return;
			}

			// The ends count at once, or a light could stay a little on.
			var isEnd = at is <= 0.0 or >= 1.0;
			if (at == _At || (!isEnd && Math.Abs(at - _At) < Still))
			{
				return;
			}

			var value = between!(ends.Value, ends.HighEnd, at);
			if (Shows(value) || (!isEnd && Shows(between(ends.Value, ends.HighEnd, at > _At ? at - Past : at + Past))))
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

/// <summary>An open output that only knows its values by the place of their rule. So the frame loop needs nothing for each type.</summary>
internal abstract class RuntimeOutput
{
	/// <summary>What the class of somebody else has made.</summary>
	public abstract object Sink { get; }

	/// <summary>Shows the value of a rule.</summary>
	public abstract void Set(int rule);

	/// <summary>Shows what a rule along an axis has there.</summary>
	/// <param name="rule">The place of the rule.</param>
	/// <param name="at">Where the axis is, from 0 to 1.</param>
	public abstract void SetAlong(int rule, double at);

	/// <summary>Shows the first value of other rules for an equal output, whether or not they hold.</summary>
	public abstract void SetFirstOf(OutputRules other);

	public abstract void Release();
}
