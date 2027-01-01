namespace SharpSticks.InputAbstractions;

/// <summary>When a rule of an <see cref="OutputTarget{T}"/> holds: while a button or state is on, or while a layer is active.</summary>
/// <remarks>A layer is also active while one that is based on it is.</remarks>
public union OutputCondition(IButtonSource, Layer);

/// <summary>What an output shows as long as a condition holds.</summary>
public readonly record struct OutputRule<T>(OutputCondition When, T Value) where T : struct;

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
	internal abstract OutputRules WithRules(IEnumerable<(OutputCondition When, object Value)> rules);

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

	internal sealed override Type ValueType => typeof(T);

	internal sealed override OutputRules WithRules(IEnumerable<(OutputCondition When, object Value)> rules) =>
		new OutputRules<T> { Target = this, Rules = [..rules.Select(static rule => new OutputRule<T>(rule.When, (T)rule.Value))] };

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

	/// <summary>By the place of the rule.</summary>
	internal abstract ImmutableArray<OutputCondition> Conditions { get; }

	/// <summary>By the place of the rule. Only for whoever writes them down.</summary>
	internal abstract ImmutableArray<object> Values { get; }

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
	internal override ImmutableArray<OutputCondition> Conditions => [..Rules.Select(static rule => rule.When)];
	internal override ImmutableArray<object> Values => [..Rules.Select(static rule => (object)rule.Value)];

	internal override RuntimeOutput Open(IOutputSinkContext context) => new Output(Target.CreateRuntimeSink(context), [..Rules.Select(static rule => rule.Value)]);

	private sealed class Output(IOutputSink<T> sink, ImmutableArray<T> values) : RuntimeOutput
	{
		private T? _Set;

		public override object Sink => sink;

		public override void Set(int rule)
		{
			var value = values[rule];
			// Two rules can show the same.
			if (_Set is { } set && EqualityComparer<T>.Default.Equals(set, value))
			{
				return;
			}

			_Set = value;
			sink.Set(value);
		}

		public override void SetFirstOf(OutputRules other)
		{
			_Set = ((OutputRules<T>)other).Rules[0].Value;
			sink.Set(_Set.Value);
		}

		public override void Release()
		{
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

	/// <summary>Shows the first value of other rules for an equal output, whether or not they hold.</summary>
	public abstract void SetFirstOf(OutputRules other);

	public abstract void Release();
}
