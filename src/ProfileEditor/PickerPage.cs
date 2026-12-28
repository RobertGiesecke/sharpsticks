using System.Collections.Immutable;

namespace SharpSticks.ProfileEditor;

/// <summary>One line of a picker.</summary>
public sealed record PickerItem
{
	public required string Text { get; init; }

	/// <summary>Where it is, such as "Left stick, Button 5".</summary>
	public string Sub { get; init; } = string.Empty;

	/// <summary>The word at the right end.</summary>
	public string Category { get; init; } = string.Empty;

	/// <summary>Heading above the first line of the group. Headings only show if there is more than one.</summary>
	public string Group { get; init; } = string.Empty;

	/// <summary>
	/// Only listed while the user types, and then only if it contains every word: there are hundreds
	/// of these, and a loose match would take Enter away from "New input".
	/// </summary>
	public bool OnlyFiltered { get; init; }

	/// <summary>Creates something. Stands at the end and is never filtered out.</summary>
	public bool IsNew { get; init; }

	/// <summary>What the line stands for, for its card. Null if that has none.</summary>
	public CardSubject? Of { get; init; }

	/// <summary>Where the live values have the control. Only in the lines that <see cref="PickerPage.Listen"/> gives.</summary>
	public (string Group, ControlLine Line)? Live { get; init; }

	/// <summary>Does what the line stands for. Returns the next question, or null if that was the last.</summary>
	public required Func<PickerPage?> Choose { get; init; }
}

/// <summary>
/// One question with a list of answers. Pages follow each other through <see cref="PickerItem.Choose"/>.
/// Only the last one changes the profile, so that Escape leaves nothing behind and the whole choice
/// is one step for undo.
/// </summary>
public sealed record PickerPage
{
	public required string Title { get; init; }
	public ImmutableArray<PickerItem> Items { get; init; } = [];

	/// <summary>The lines that create something, from what the user typed.</summary>
	public Func<string, ImmutableArray<PickerItem>>? Create { get; init; }

	/// <summary>
	/// The line for a control that the user presses or moves while the question is open. It gets everything that is
	/// reported and the one that was used, and returns null if that is no answer. Not set: nothing is listened to.
	/// </summary>
	public Func<LiveControls, LiveControl, PickerItem?>? Listen { get; init; }

	/// <summary>The answer is what the user types, not a line of a list.</summary>
	public bool IsText { get; init; }

	/// <summary>What a text page says if the text is no answer.</summary>
	public string Hint { get; init; } = string.Empty;
}

/// <summary>A line as it is shown, with the letters that match what the user typed.</summary>
public sealed record PickerRow(PickerItem Item, int[] TextHits, int[] SubHits, string? Heading);

public static class PickerSearch
{
	/// <summary>The lines of the controls that were just used, as far as they fit what the user typed.</summary>
	public static List<PickerRow> Used(IEnumerable<PickerItem> items, string typed)
	{
		var filter = typed.Trim();
		var rows = new List<PickerRow>();
		foreach (var item in items)
		{
			if (Match(item with { OnlyFiltered = false }, filter) is var (_, text, sub))
			{
				rows.Add(new(item, text, sub, rows.Count == 0 ? "Just used" : null));
			}
		}

		return rows;
	}

	public static List<PickerRow> Rows(PickerPage page, string typed)
	{
		var filter = typed.Trim();
		var groups = page.Items.Select(static item => item.Group).Distinct().ToList();
		var found = new List<(PickerItem Item, int Score, int[] Text, int[] Sub)>();
		foreach (var item in page.Items)
		{
			if (Match(item, filter) is var (score, text, sub))
			{
				found.Add((item, score, text, sub));
			}
		}

		// OrderBy keeps the order of equal ones.
		found = [.. found.OrderBy(entry => groups.IndexOf(entry.Item.Group)).ThenBy(static entry => entry.Score)];
		var hasHeadings = found.Select(static entry => entry.Item.Group).Distinct().Count() > 1;
		var rows = new List<PickerRow>();
		foreach (var (item, _, text, sub) in found)
		{
			var isFirst = rows.Count == 0 || rows[^1].Item.Group != item.Group;
			rows.Add(new(item, text, sub, hasHeadings && isFirst ? item.Group : null));
		}

		rows.AddRange((page.Create?.Invoke(filter) ?? []).Select(static item => new PickerRow(item, [], [], null)));
		return rows;
	}

	private static (int Score, int[] Text, int[] Sub)? Match(PickerItem item, string filter)
	{
		if (filter.Length == 0)
		{
			return item.OnlyFiltered ? null : (0, [], []);
		}

		if (ControlsFilter.Match(item.Text, filter) is { } hits)
		{
			var span = hits[^1] - hits[0];
			var score = span >= filter.Length ? 3 + span
				: hits[0] == 0 ? 0
				: item.Text[hits[0] - 1] == ' ' ? 1
				: 2;
			if (score < 3 || !item.OnlyFiltered)
			{
				return (score, hits, []);
			}
		}

		// "left 5" finds button 5 of the left stick.
		var (text, sub) = (new SortedSet<int>(), new SortedSet<int>());
		foreach (var word in filter.Split(' ', StringSplitOptions.RemoveEmptyEntries))
		{
			if (item.Text.IndexOf(word, StringComparison.OrdinalIgnoreCase) is >= 0 and var inText)
			{
				text.UnionWith(Enumerable.Range(inText, word.Length));
			}
			else if (item.Sub.IndexOf(word, StringComparison.OrdinalIgnoreCase) is >= 0 and var inSub)
			{
				sub.UnionWith(Enumerable.Range(inSub, word.Length));
			}
			else
			{
				return null;
			}
		}

		return (1000, [.. text], [.. sub]);
	}
}
