using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Components;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Type-to-filter as the prototype does it: the letters may have gaps, but a place where they stand
/// together wins, so the highlighted letters are the ones the user means.
/// </summary>
public static class ControlsFilter
{
	/// <summary>"b14" and "h2 down" as they are written in the lists: "Button 14", "Hat 2 down". Null if there is nothing short in it.</summary>
	public static string? Spelled(string filter)
	{
		StringBuilder? spelled = null;
		var copied = 0;
		for (var at = 0; at + 1 < filter.Length; at++)
		{
			if (filter[at] is not ('b' or 'B' or 'h' or 'H') || at > 0 && filter[at - 1] != ' ' || !char.IsAsciiDigit(filter[at + 1]))
			{
				continue;
			}

			var end = at + 1;
			while (end < filter.Length && char.IsAsciiDigit(filter[end]))
			{
				end++;
			}

			if (end == filter.Length || filter[end] == ' ')
			{
				(spelled ??= new()).Append(filter, copied, at - copied).Append(filter[at] is 'b' or 'B' ? "Button " : "Hat ").Append(filter, at + 1, end - at - 1);
				copied = end;
			}
		}

		return spelled?.Append(filter, copied, filter.Length - copied).ToString();
	}

	/// <summary>Where the letters of the filter stand together in the text, or those that it is short for. Null if nowhere.</summary>
	public static (int At, int Length)? Together(string text, string filter) =>
		text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? (at, filter.Length)
		: Spelled(filter) is { } spelled && text.IndexOf(spelled, StringComparison.OrdinalIgnoreCase) is >= 0 and var other ? (other, spelled.Length)
		: null;

	/// <summary>The positions of the filter's letters in the text. Null if it doesn't contain them.</summary>
	public static int[]? Match(string text, string filter)
	{
		if (filter.Length == 0)
		{
			return [];
		}

		if (Together(text, filter) is var (together, length))
		{
			return [.. Enumerable.Range(together, length)];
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

	/// <summary>The same, and of a name that has to be cut, the end stays.</summary>
	/// <param name="keptEnd">Where that end begins, see <see cref="TextWidth.KeptEnd"/>. Null for a text that is cut at its end.</param>
	/// <param name="size">The size of the text, for example <see cref="TextWidth.Plain"/>.</param>
	public static RenderFragment Marked(string text, int[]? positions, int? keptEnd, double size) => keptEnd is not { } at || at <= 0 || at >= text.Length ? Marked(text, positions) : builder =>
	{
		builder.OpenElement(0, "span");
		builder.AddAttribute(1, "class", "ctl-begin");
		builder.AddAttribute(2, "style", string.Create(CultureInfo.InvariantCulture, $"--end:{TextWidth.Of(text[at..], size):0.#}px"));
		builder.AddContent(3, Marked(text[..at], Part(positions, 0, at)));
		builder.CloseElement();
		builder.AddContent(4, Marked(text[at..], Part(positions, at, text.Length)));
	};

	/// <summary>The positions that lie in a part of the text, counted from where it begins.</summary>
	public static int[]? Part(int[]? positions, int from, int to) => positions is not { Length: > 0 } ? null : [..positions.Where(at => at >= from && at < to).Select(at => at - from)];

	private static int Find(string text, char letter, int from) =>
		from >= text.Length ? -1 : text.IndexOf(letter.ToString(), from, StringComparison.OrdinalIgnoreCase);
}
