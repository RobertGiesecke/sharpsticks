namespace SharpSticks.ProfileEditor;

/// <summary>Orders texts as somebody reads them: "Lever 2" comes before "Lever 10".</summary>
public sealed class InOrder : IComparer<string>
{
	public static InOrder Comparer { get; } = new();

	/// <summary>
	/// What is at these places of the profile. Its lists keep their order, which is the one of the user. Everything that has an id in the file is
	/// there by its id, so those of one kind are ordered by their texts here.
	/// </summary>
	public static IEnumerable<T> OfPlaces<T>(IEnumerable<T> items, Func<T, string> path, Func<T, string> text) =>
		items.GroupBy(item => path(item) is var at && at.IndexOfAny(['.', '[']) is >= 0 and var end ? (at[..end], at[end] == '[') : (at, false))
			.SelectMany(group => group.Key.Item2 ? group : group.OrderBy(text, Comparer).AsEnumerable());

	public int Compare(string? one, string? other)
	{
		var first = one.AsSpan();
		var second = other.AsSpan();
		while (!first.IsEmpty && !second.IsEmpty)
		{
			int order;
			if (char.IsAsciiDigit(first[0]) && char.IsAsciiDigit(second[0]))
			{
				var number = Number(ref first);
				var than = Number(ref second);
				order = number.Length != than.Length ? number.Length.CompareTo(than.Length) : number.SequenceCompareTo(than);
			}
			else
			{
				order = first[..1].CompareTo(second[..1], StringComparison.OrdinalIgnoreCase);
				first = first[1..];
				second = second[1..];
			}

			if (order != 0)
			{
				return order;
			}
		}

		return first.Length.CompareTo(second.Length);
	}

	/// <summary>The digits at the start, without zeros before them.</summary>
	private static ReadOnlySpan<char> Number(ref ReadOnlySpan<char> text)
	{
		var end = text.IndexOfAnyExceptInRange('0', '9') is >= 0 and var at ? at : text.Length;
		var digits = text[..end].TrimStart('0');
		text = text[end..];
		return digits;
	}
}
