namespace SharpSticks.ProfileEditor;

/// <summary>
/// The words of the search that mean the same for an action. The page says "Delete zone" and "Remove picture" as it
/// fits each place, and nobody remembers which: who types one of the words finds them all.
/// </summary>
public static class ActionWords
{
	// Fewer letters than this are the start of too many other words.
	private const int Least = 3;

	private static readonly string[][] Same = [["remove", "delete", "drop", "clear"]];

	/// <summary>What other programs call something, and the words that the page has for it.</summary>
	private static readonly (string Typed, string[] Here)[] Called =
	[
		("double tap", ["pressed twice"]), ("double press", ["pressed twice"]), ("double click", ["pressed twice"]),
		("tempo", ["held longer", "a longer press"]), ("long press", ["held longer", "a longer press"]),
		("smart toggle", ["switched by a tap"]), ("toggle", ["switched by"]),
	];

	/// <summary>
	/// The letters of an action's name that stand for what was typed, if a word that means the same as one of the typed
	/// words is put in its place. Null if the name has none of them, or no typed word has other words for it.
	/// </summary>
	/// <param name="title">The name of the action.</param>
	/// <param name="query">What was typed. A word that isn't finished counts as the word it starts.</param>
	public static int[]? Find(string title, string query)
	{
		var typed = string.Join(' ', query.Split(' ', StringSplitOptions.RemoveEmptyEntries));
		foreach (var other in Others(query).Concat(typed.Length < Least ? [] : Called.Where(called => called.Typed.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).SelectMany(static called => called.Here)))
		{
			var at = title.IndexOf(other, StringComparison.OrdinalIgnoreCase);
			if (at >= 0)
			{
				return [..Enumerable.Range(at, other.Length)];
			}
		}

		return null;
	}

	/// <summary>What was typed, with each word that has others in their place, one at a time.</summary>
	public static IEnumerable<string> Others(string query)
	{
		var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		for (var index = 0; index < words.Length; index++)
		{
			var word = words[index];
			if (word.Length < Least)
			{
				continue;
			}

			foreach (var same in Same)
			{
				if (!same.Any(known => known.StartsWith(word, StringComparison.OrdinalIgnoreCase)))
				{
					continue;
				}

				foreach (var other in same)
				{
					if (!other.StartsWith(word, StringComparison.OrdinalIgnoreCase))
					{
						yield return string.Join(' ', words.Select((typed, place) => place == index ? other : typed));
					}
				}
			}
		}
	}
}
