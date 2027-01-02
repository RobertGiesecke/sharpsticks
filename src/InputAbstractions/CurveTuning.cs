namespace SharpSticks.InputAbstractions;

/// <summary>
/// A runtime modifier whose numbers can change while it runs. It registers itself with
/// <see cref="CurveTuning.Add"/> while the runtime is built.
/// </summary>
public interface ITunableModifier
{
	/// <summary>Checks new parameters and makes of them what <see cref="Take"/> gets. On any thread.</summary>
	/// <param name="parameters">The modifier as it would be configured now, such as an <see cref="AxisCurve"/>.</param>
	/// <returns>Null if they are of another kind, or if they would need the runtime to be built again.</returns>
	object? Prepare(IAxisModifier parameters);

	/// <summary>Takes the new numbers. On the runtime's thread, between two frames, so it must not allocate.</summary>
	/// <param name="prepared">From <see cref="Prepare"/> of this modifier.</param>
	void Take(object prepared);
}

/// <summary>
/// The curves of one runtime that can be changed while it runs, by their ids. A runtime has one only when
/// it was built for live tuning: without it, curves are built as the fastest modifier for their numbers.
/// </summary>
public sealed class CurveTuning : IDisposable
{
	private sealed class Change
	{
		public required ITunableModifier Target { get; init; }
		public required object Prepared { get; init; }
		public Change? Next;
	}

	private readonly Dictionary<string, List<ITunableModifier>> _ById = new(StringComparer.OrdinalIgnoreCase);

	// Newest first. Only swapped as a whole.
	private Change? _Pending;

	/// <summary>Set when a change waits, to wake a loop that waits for its devices.</summary>
	public AutoResetEvent Changed { get; } = new(false);

	/// <summary>Only while the runtime is built.</summary>
	public void Add(string id, ITunableModifier modifier)
	{
		if (!_ById.TryGetValue(id, out var modifiers))
		{
			_ById[id] = modifiers = [];
		}

		modifiers.Add(modifier);
	}

	/// <summary>
	/// The one modifier of an id, for those that keep nothing per route: routes that share the curve then share
	/// its numbers too. Only while the runtime is built.
	/// </summary>
	/// <param name="id">The id of the curve.</param>
	/// <param name="make">Makes the modifier if the id has none of this type yet.</param>
	public TModifier GetOrAdd<TModifier>(string id, Func<TModifier> make)
		where TModifier : class, ITunableModifier
	{
		if (_ById.TryGetValue(id, out var modifiers))
		{
			foreach (var existing in modifiers)
			{
				if (existing is TModifier shared)
				{
					return shared;
				}
			}
		}

		var made = make();
		Add(id, made);
		return made;
	}

	public bool Has(string id) => _ById.ContainsKey(id);

	/// <summary>Queues new numbers for every modifier of a curve. They apply together at the start of the next frame. On any thread.</summary>
	/// <returns>False if no curve has the id, or if one of its modifiers can't take the parameters. Nothing changes then.</returns>
	public bool TryTune(string id, IAxisModifier parameters)
	{
		if (!_ById.TryGetValue(id, out var modifiers))
		{
			return false;
		}

		Change? first = null, last = null;
		foreach (var modifier in modifiers)
		{
			if (modifier.Prepare(parameters) is not { } prepared)
			{
				return false;
			}

			first = new() { Target = modifier, Prepared = prepared, Next = first };
			last ??= first;
		}

		if (first is null)
		{
			return false;
		}

		Queue(first, last!);
		return true;
	}

	/// <summary>Queues one change for something that has no id, among those of the curves.</summary>
	internal void Queue(ITunableModifier target, object prepared)
	{
		var change = new Change { Target = target, Prepared = prepared };
		Queue(change, change);
	}

	private void Queue(Change first, Change last)
	{
		Change? pending;
		do
		{
			pending = Volatile.Read(ref _Pending);
			last.Next = pending;
		}
		while (Interlocked.CompareExchange(ref _Pending, first, pending) != pending);

		Changed.Set();
	}

	/// <summary>Whether <see cref="ApplyPending"/> has something to do. One volatile read.</summary>
	public bool HasPending => Volatile.Read(ref _Pending) is not null;

	/// <summary>Gives the queued numbers to their modifiers, oldest first. On the runtime's thread, between two frames. Doesn't allocate.</summary>
	public void ApplyPending()
	{
		var newest = Interlocked.Exchange(ref _Pending, null);
		Change? oldest = null;
		while (newest is not null)
		{
			var next = newest.Next;
			newest.Next = oldest;
			oldest = newest;
			newest = next;
		}

		for (var change = oldest; change is not null; change = change.Next)
		{
			change.Target.Take(change.Prepared);
		}
	}

	public void Dispose() => Changed.Dispose();
}
