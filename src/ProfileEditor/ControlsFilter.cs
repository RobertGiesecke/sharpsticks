using Microsoft.AspNetCore.Components;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Type-to-filter as the prototype does it: the letters may have gaps, but a place where they stand
/// together wins, so the highlighted letters are the ones the user means.
/// </summary>
public static class ControlsFilter
{
	/// <summary>The positions of the filter's letters in the text. Null if it doesn't contain them.</summary>
	public static int[]? Match(string text, string filter)
	{
		if (filter.Length == 0)
		{
			return [];
		}

		var together = text.IndexOf(filter, StringComparison.OrdinalIgnoreCase);
		if (together >= 0)
		{
			return [.. Enumerable.Range(together, filter.Length)];
		}

		int[]? best = null;
		for (var start = Find(text, filter[0], 0); start >= 0; start = Find(text, filter[0], start + 1))
		{
			var positions = new int[filter.Length];
			positions[0] = start;
			for (var index = 1; index < filter.Length; index++)
			{
				positions[index] = Find(text, filter[index], positions[index - 1] + 1);
				if (positions[index] < 0)
				{
					return best;
				}
			}

			// A later place has to be clearly shorter, otherwise the first one stays.
			if (best is null || positions[^1] - start < best[^1] - best[0] - 3)
			{
				best = positions;
			}
		}

		return best;
	}

	/// <summary>The text with the found letters marked.</summary>
	public static RenderFragment Marked(string text, int[]? positions) => builder =>
	{
		if (positions is not { Length: > 0 })
		{
			builder.AddContent(0, text);
			return;
		}

		var start = 0;
		while (start < text.Length)
		{
			var isHit = positions.Contains(start);
			var end = start + 1;
			while (end < text.Length && positions.Contains(end) == isHit)
			{
				end++;
			}

			if (isHit)
			{
				builder.OpenElement(1, "mark");
				builder.AddContent(2, text[start..end]);
				builder.CloseElement();
			}
			else
			{
				builder.AddContent(3, text[start..end]);
			}

			start = end;
		}
	};

	private static int Find(string text, char letter, int from) =>
		from >= text.Length ? -1 : text.IndexOf(letter.ToString(), from, StringComparison.OrdinalIgnoreCase);
}
