namespace SharpSticks.ProfileEditor;

public static class Fuzzy
{
	/// <summary>"abf" is found in "abcdef". Fills the positions of the letters found.</summary>
	public static bool Match(string text, string filter, Span<int> positions)
	{
		var found = 0;
		for (var index = 0; index < text.Length && found < filter.Length; index++)
		{
			if (char.ToUpperInvariant(text[index]) == char.ToUpperInvariant(filter[found]))
			{
				positions[found++] = index;
			}
		}

		return found == filter.Length;
	}
}
