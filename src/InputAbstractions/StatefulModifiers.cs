namespace SharpSticks.InputAbstractions;

/// <summary>A runtime modifier whose whole state is in its base class, which can therefore hand it on.</summary>
internal interface IStatefulRuntimeModifier
{
	/// <summary>Goes on from where another modifier of the same type is.</summary>
	/// <returns>False if that isn't possible. Nothing has changed then.</returns>
	bool TryTakeState(IStatefulRuntimeModifier previous);
}

/// <summary>
/// Finds the stateful modifiers that are made while something is built, also those inside others. The
/// profile editor needs them to change a setting without losing the state. While nobody collects, a new
/// modifier pays one null check.
/// </summary>
internal static class StatefulModifiers
{
	[ThreadStatic]
	private static List<IStatefulRuntimeModifier>? _Created;

	public static void Add(IStatefulRuntimeModifier modifier) => _Created?.Add(modifier);

	/// <param name="create">Makes them, on this thread.</param>
	/// <param name="created">In the order in which they were made.</param>
	public static T Collect<T>(Func<T> create, out ImmutableArray<IStatefulRuntimeModifier> created)
	{
		var outer = _Created;
		var list = _Created = [];
		try
		{
			var result = create();
			created = [..list];
			return result;
		}
		finally
		{
			_Created = outer;
		}
	}
}
