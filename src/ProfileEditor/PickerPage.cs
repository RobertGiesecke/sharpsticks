using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What a question takes where an axis is a possible answer. The profile stores a value like an axis, but it is a number without ends.</summary>
internal enum NumberKinds
{
	Axes, Values, Both,
}

/// <param name="Text">Such as "Take 2.1.0".</param>
/// <param name="Ask">The question before it happens.</param>
public sealed record PickerFix(string Text, Func<PickerPage> Ask);

/// <summary>Why a line can't be chosen.</summary>
public sealed record PickerRefusal(string Text)
{
	/// <summary>It has a line of its own, in full. Otherwise it is a few words behind where the line is.</summary>
	public bool IsSentence { get; init; }

	/// <summary>What can be done about it. Choosing the line does that then. Only with <see cref="IsSentence"/>.</summary>
	public PickerFix? Fix { get; init; }

	/// <summary>All of it, where nothing can be chosen.</summary>
	public string Whole => Fix is null ? Text : $"{Text} {Fix.Text}.";

	// What is left for it in the row, a little less for a scroll bar.
	private const double Width = 600.0;

	/// <summary>How many lines it has below the first one of its row. Worked out here, because the marks beside the rows need to know how high those are.</summary>
	public int Lines
	{
		get
		{
			if (!IsSentence)
			{
				return 0;
			}

			var (lines, used) = (1, 0.0);
			foreach (var word in Whole.Split(' '))
			{
				var width = TextWidth.Of(word + " ", TextWidth.Small);
				(lines, used) = used > 0.0 && used + width > Width ? (lines + 1, width) : (lines, used + width);
			}

			return lines;
		}
	}
}

/// <summary>One line of a picker.</summary>
public sealed record PickerItem
{
	public required string Text { get; init; }

	/// <summary>Where it is, such as "Left stick, Button 5".</summary>
	public string Sub { get; init; } = string.Empty;

	/// <summary>The device and the control, if <see cref="Sub"/> leaves the control out. It finds the line too: "Keyboard, F9" is all of the F9 key.</summary>
	public string? Origin { get; init; }

	/// <summary>The id of what an extension offers, if this line makes a condition read that at once, see <see cref="DirectOffers"/>.</summary>
	public string? Direct { get; init; }

	/// <summary>Why the line is offered, behind <see cref="Sub"/>. Nobody looks for that, so it finds nothing.</summary>
	public string? Reason { get; init; }

	/// <summary>Other names that find it, such as the device's word for a part of a group. Of them, only <see cref="Hardware"/> is shown.</summary>
	public ImmutableArray<string> Words { get; init; } = [];

	/// <summary>What it is called, where <see cref="Text"/> says more than that. Who types one of these means this line, and not one whose name only begins with it.</summary>
	public ImmutableArray<string> Called { get; init; } = [];

	/// <summary>What the device calls it, see <see cref="ControlLine.Hardware"/>. Dim behind the name of the part.</summary>
	public string? Hardware { get; init; }

	/// <summary>The name of the part is at the end of <see cref="Sub"/>, because the user has given it another one.</summary>
	public bool IsPartInSub { get; init; }

	/// <summary>The word at the right end.</summary>
	public string Category { get; init; } = string.Empty;

	/// <summary>What choosing it would break, said in the row before it is chosen. Null if nothing.</summary>
	public string? Warning { get; init; }

	/// <summary>
	/// Why it can't be chosen here, said in the row. It is listed all the same, because somebody who looks for it would otherwise
	/// not know what became of it. Null if it can.
	/// </summary>
	public PickerRefusal? Refusal { get; init; }

	/// <summary>Heading above the first line of the group. Headings only show if there is more than one.</summary>
	public string Group { get; init; } = string.Empty;

	/// <summary><see cref="Group"/> says something that the line itself doesn't, so it stands before <see cref="Sub"/> where there are no headings.</summary>
	public bool SaysGroup { get; init; }

	/// <summary>
	/// Only listed while the user types, and then only if it contains every word: there are hundreds
	/// of these, and a loose match would take Enter away from "New input".
	/// </summary>
	public bool OnlyFiltered { get; init; }

	/// <summary>
	/// Choosing it makes a problem that the line names, as an output axis that a route of this mode drives already.
	/// It can be chosen, but the highlight doesn't start on it while another line is free.
	/// </summary>
	public bool IsTaken { get; init; }

	/// <summary>
	/// Something else than the others, before them, such as "No output". It can be chosen, but Enter takes another line that
	/// fits what is typed as well.
	/// </summary>
	public bool IsAside { get; init; }

	/// <summary><see cref="Group"/> says what choosing it does, so its heading is there even if it is the only one.</summary>
	public bool KeepsHeading { get; init; }

	/// <summary>Which of <see cref="PickerPage.Filters"/> list it, by their <see cref="PickerFilter.Kind"/>.</summary>
	public ImmutableArray<string> Kinds { get; init; } = [];

	/// <summary>Creates something. Stands at the end and is never filtered out.</summary>
	public bool IsNew { get; init; }

	/// <summary>What was typed is this, such as a program, so nobody is told that nothing matches.</summary>
	public bool IsTyped { get; init; }

	/// <summary>Leads somewhere else. It is last, and stays in view below the list while that scrolls.</summary>
	public bool IsPinned { get; init; }

	/// <summary>The input or output that the line stands for, for its mark. Null for anything else.</summary>
	public MarkedControl? Mark { get; init; }

	/// <summary>What the line stands for, for its card. Null if that has none.</summary>
	public CardSubject? Of { get; init; }

	/// <summary>Where the live values have the control. Only in the lines that <see cref="PickerPage.Listen"/> and <see cref="PickerPage.Hear"/> give.</summary>
	public (string Group, ControlLine Line)? Live { get; init; }

	/// <summary>The same for the same control of a connected device that the profile doesn't have. Only in the lines that <see cref="PickerPage.Hear"/> gives.</summary>
	public string? Outside { get; init; }

	/// <summary>The last line of a question with <see cref="PickerPage.IsFixed"/>. Escape does the same.</summary>
	public static PickerItem Cancel { get; } = new() { Text = "Cancel", Choose = static () => null };

	/// <summary>Does what the line stands for. Returns the next question, or null if that was the last.</summary>
	public required Func<PickerPage?> Choose { get; init; }

	/// <summary>In place of <see cref="Choose"/>, for a line that goes on with what was typed.</summary>
	public Func<string, PickerPage?>? ChooseWith { get; init; }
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

	/// <summary>The heading above its lines while there is another one above theirs, such as for the controls that were just used.</summary>
	public string Heading { get; init; } = "All";

	/// <summary>
	/// A line above all others, also above the controls that react, whatever is typed. Enter only takes it if nothing else fits, or if
	/// its own name is typed.
	/// </summary>
	public PickerItem? Above { get; init; }

	/// <summary>Which line is the answer that there is already. The list opens with it, until something is typed or used.</summary>
	public Func<PickerItem, bool>? InUse { get; init; }

	/// <summary>The lines that create something, from what the user typed.</summary>
	public Func<string, ImmutableArray<PickerItem>>? Create { get; init; }

	/// <summary>
	/// The line for a control that the user presses or moves while the question is open. It gets everything that is
	/// reported and the one that was used, and returns null if that is no answer. Not set: nothing is listened to.
	/// </summary>
	public Func<LiveControls, LiveControl, PickerItem?>? Listen { get; init; }

	/// <summary>
	/// The line for a control that the app's listening has found on any connected device, also on one that the profile
	/// doesn't have. It gets everything that is listened to and the control, and returns null if that is no answer.
	/// A line of a device of the profile says with <see cref="PickerItem.Live"/> where the live values have the control.
	/// </summary>
	public Func<DeviceList, HeardControl, PickerItem?>? Hear { get; init; }

	/// <summary>The kinds of controls that are answers, as <c>listen.start</c> names them.</summary>
	public ImmutableArray<string> Hears { get; init; } = [];

	/// <summary>The answer is what the user types, not a line of a list.</summary>
	public bool IsText { get; init; }

	/// <summary>
	/// The answers are these few and no others, so there is nothing to type: the title stands above them as a line of its own,
	/// and the first one has the focus.
	/// </summary>
	public bool IsFixed { get; init; }

	/// <summary>
	/// What a question with <see cref="IsFixed"/> is about, such as a command, word for word on a line of its own. So nothing in it can look like
	/// a part of the question.
	/// </summary>
	public string? Quote { get; init; }

	/// <summary>In which folder that is done. Null for none.</summary>
	public string? QuoteFolder { get; init; }

	/// <summary>
	/// The last answer, <see cref="PickerItem.Cancel"/>, has the focus instead: the first one does something that nobody can bring
	/// back, and Enter is pressed before anybody has read that.
	/// </summary>
	public bool StartsOnCancel { get; init; }

	/// <summary>Which answer has the focus instead of the first one: the one that the user has clicked already.</summary>
	public int StartsOn { get; init; }

	/// <summary>What a text page says if the text is no answer, and a list if it has only lines that create something.</summary>
	public string Hint { get; init; } = string.Empty;

	/// <summary>What the text is at first. Typing replaces it. A list shows all of its lines until then, below the line for that text.</summary>
	public string Start { get; init; } = string.Empty;

	/// <summary>Says why the text can't be the answer, or null if it can. For what only the app knows.</summary>
	public Func<string, Task<string?>>? Check { get; init; }

	/// <summary>
	/// The answer can also be a package file that the user chooses in the browser. While nothing is typed, the first line does
	/// that. It gets the file as the app finds it, see <see cref="PackageSender"/>.
	/// </summary>
	public Func<ChosenPackage, Task<PickerAnswer>>? TakePackage { get; init; }

	/// <summary>The same for the file of a sound. It gets what the browser has chosen, and sends it itself, see <see cref="SoundSender"/>.</summary>
	public Func<Microsoft.JSInterop.IJSRuntime, Microsoft.AspNetCore.Components.Forms.InputFileChangeEventArgs, Task<PickerAnswer>>? TakeSound { get; init; }

	/// <summary>The first line chooses a file.</summary>
	public bool TakesFile => TakePackage is not null || TakeSound is not null;

	/// <summary>The id of the field that comes next after the last answer, if that isn't where the question was asked. Null: there is none.</summary>
	public Func<string?>? Next { get; init; }

	/// <summary>What is said if nothing fits what was typed. Null: that there is no match in the list.</summary>
	public string? NoMatch { get; init; }

	/// <summary>What the user should know before the answer.</summary>
	public string? Note { get; init; }

	/// <summary>
	/// Finds more lines somewhere else, which takes a moment. They stand after those of the page, in the order they came.
	/// It is asked when the page opens and after each pause in typing, and never throws.
	/// </summary>
	public Func<string, Task<PickerFound>>? Search { get; init; }

	/// <summary>Where <see cref="Search"/> looks, as the heading of its lines.</summary>
	public string SearchName { get; init; } = string.Empty;

	/// <summary>Buttons above the list that leave only some of its lines. The first one is for all of them, and is chosen at first.</summary>
	public ImmutableArray<PickerFilter> Filters { get; init; } = [];

	/// <summary>
	/// What comes after it is only asked in more detail: Escape there, or Backspace while nothing is typed, comes back to this question
	/// with what was typed in it.
	/// </summary>
	public bool IsReturnedTo { get; init; }

	/// <summary>Whether there is a column for the marks. It is there for the whole question, so that nothing moves to the side.</summary>
	public bool HasMarks => Listen is not null || Hear is not null || Items.Any(static item => item.Mark is not null);
}

/// <summary>One of <see cref="PickerPage.Filters"/>.</summary>
/// <param name="Name">What the button says.</param>
/// <param name="Kind">One of <see cref="PickerItem.Kinds"/>. Null: everything.</param>
/// <param name="Nothing">What is said if there is none. Empty: that is said as without a filter.</param>
/// <param name="Tip">What the button does.</param>
public sealed record PickerFilter(string Name, string? Kind, string Nothing, string Tip)
{
	public bool Has(PickerItem item) => Kind is null || item.Kinds.Contains(Kind);
}

/// <summary>What <see cref="PickerPage.Search"/> has found.</summary>
/// <param name="Note">Said below the lines, such as why there are none.</param>
public sealed record PickerFound(ImmutableArray<PickerItem> Items, string? Note = null);

/// <summary>What came of a file.</summary>
/// <param name="Problem">Why it is no answer. Null if it is one.</param>
/// <param name="Next">The next question. Null if that was the last.</param>
public sealed record PickerAnswer(string? Problem, PickerPage? Next = null);

/// <summary>A line as it is shown, with the letters that match what the user typed.</summary>
public sealed record PickerRow(PickerItem Item, int[] TextHits, int[] SubHits, string? Heading)
{
	/// <summary>The letters that match in <see cref="PickerItem.Hardware"/>.</summary>
	public int[] HardwareHits { get; init; } = [];
}

public static class PickerSearch
{
	/// <summary>The heading of the controls that reacted while the question was open.</summary>
	public const string Detected = "Detected";

	/// <summary>
	/// The line that Enter takes after the user has typed: that of the control just used, unless the text says that
	/// another one is meant. A button pressed by accident, or a noisy axis, must not take the place of a name typed in full.
	/// </summary>
	/// <param name="rows">All lines, those of the controls just used first.</param>
	/// <param name="used">How many of them there are.</param>
	/// <param name="typed">What the user typed.</param>
	public static int First(IReadOnlyList<PickerRow> rows, int used, string typed)
	{
		var filter = typed.Trim();
		var first = filter.Length > 0 && used > 0 && used < rows.Count && !rows[used].Item.IsNew && Looseness(rows[used].Item) < Looseness(rows[0].Item) ? used : 0;

		if (first < rows.Count && rows[first].Item.IsAside)
		{
			// Who types the name of one that is in use means it.
			var best = Enumerable.Range(used, rows.Count - used).Where(index => rows[index].Item is { IsAside: false, IsNew: false, Refusal: null } item && (filter.Length > 0 || !item.IsTaken))
				.OrderBy(index => filter.Length == 0 ? 0 : Looseness(rows[index].Item)).Append(first).First();
			first = filter.Length == 0 || Looseness(rows[best].Item) <= Looseness(rows[first].Item) ? best : first;
		}

		// "Hat 1 down" is that one, and not "Hat 1 down right", which comes before it.
		if (filter.Length > 0 && first < rows.Count && !IsAllOf(rows[first].Item) && Enumerable.Range(0, rows.Count).FirstOrDefault(index => IsAllOf(rows[index].Item), -1) is >= 0 and var exact)
		{
			return exact;
		}

		if (filter.Length == 0 || rows.Count == 0 || Looseness(rows[first].Item) is var looseness && looseness < 2)
		{
			return first;
		}

		// "space" is the space key, although its letters are also in "Move the mouse to a place", whose group comes first.
		var closest = first;
		for (var index = 0; index < rows.Count; index++)
		{
			if (!rows[index].Item.IsNew && Looseness(rows[index].Item) is var its && its < looseness)
			{
				(closest, looseness) = (index, its);
			}
		}

		return closest;

		bool IsAllOf(PickerItem item) => item is { IsNew: false, IsAside: false, Refusal: null } && item.Text.Equals(filter, StringComparison.CurrentCultureIgnoreCase);

		// "Button 2" is all of button 2, a part of button 27, has its words in "Button 5, Throttle 2", and only its letters in "Button 12".
		int Looseness(PickerItem item) =>
			IsAll(item, filter) ? 0
			: Match(item with { OnlyFiltered = false }, filter) is not var (score, _, _, _) ? 3
			: score < Gaps ? 1
			: score == InWords ? 2
			: 3;
	}

	/// <summary>Whether the text says that the line above all others is meant, see <see cref="PickerPage.Above"/>.</summary>
	/// <param name="other">The line that Enter would take without that one. Null if there is none.</param>
	public static bool IsAbove(PickerItem above, PickerItem? other, string typed)
	{
		var filter = typed.Trim();
		return other is null or { IsNew: true } or { Refusal: not null }
			|| filter.Length > 0 && ControlsFilter.Together(above.Text, filter) is not null && ControlsFilter.Together(other.Text, filter) is null && !IsAll(other, filter);
	}

	/// <summary>The text is all of a name of the item, not only a part of one: "b1" is Button 1, and not Button 14.</summary>
	private static bool IsAll(PickerItem item, string filter)
	{
		return Is(filter) || ControlsFilter.Spelled(filter) is { } spelled && Is(spelled);

		bool Is(string text) => item.Text.Equals(text, StringComparison.OrdinalIgnoreCase) || (item.Origin ?? item.Sub).EndsWith(" " + text, StringComparison.OrdinalIgnoreCase)
			|| item.Called.Contains(text, StringComparer.OrdinalIgnoreCase) || item.Hardware?.Split(", ").Contains(text, StringComparer.OrdinalIgnoreCase) == true;
	}

	/// <summary>The lines of the controls that reacted, as far as they fit what the user typed.</summary>
	public static List<PickerRow> Used(IEnumerable<PickerItem> items, string typed)
	{
		var filter = typed.Trim();
		var rows = new List<PickerRow>();
		foreach (var item in items)
		{
			if (Match(item with { OnlyFiltered = false }, filter) is var (_, text, sub, hardware))
			{
				rows.Add(new(item, text, sub, rows.Count == 0 ? Detected : null) { HardwareHits = hardware });
			}
		}

		return rows;
	}

	public static List<PickerRow> Rows(PickerPage page, string typed)
	{
		var filter = typed.Trim();
		var groups = page.Items.Select(static item => item.Group).Distinct().ToList();
		var found = new List<(PickerItem Item, int Score, int[] Text, int[] Sub, int[] Hardware)>();
		foreach (var item in page.Items)
		{
			if (Match(item, filter) is var (score, text, sub, hardware))
			{
				found.Add((item, score, text, sub, hardware));
			}
		}

		// "Hat 1" is in one piece in "Hat 1 up", and only in words in "Hat east, Button 18". So the group of the first one is above that of the other.
		var together = found.Where(static entry => entry.Score < Gaps && !entry.Item.IsNew).Select(static entry => entry.Item.Group).ToHashSet();

		// OrderBy keeps the order of equal ones.
		found = [.. found.OrderBy(entry => entry.Item.IsPinned ? 2 : together.Contains(entry.Item.Group) ? 0 : 1).ThenBy(entry => groups.IndexOf(entry.Item.Group)).ThenBy(static entry => entry.Score)];
		var hasHeadings = found.Select(static entry => entry.Item.Group).Distinct().Count() > 1 || found.Exists(static entry => entry.Item.KeepsHeading);
		var rows = new List<PickerRow>();
		foreach (var (listed, _, text, listedSub, hardware) in found)
		{
			var (item, sub) = (listed, listedSub);
			if (!hasHeadings && listed is { SaysGroup: true, Group.Length: > 0 })
			{
				item = listed with { Sub = CustomOffer.InGroup(listed.Group, listed.Sub) };
				sub = [..listedSub.Select(at => at + item.Sub.Length - listed.Sub.Length)];
			}

			var isFirst = rows.Count == 0 || rows[^1].Item.Group != item.Group;
			rows.Add(new(item, text, sub, hasHeadings && isFirst && item.Group.Length > 0 ? item.Group : null) { HardwareHits = hardware });
		}

		var made = (page.Create?.Invoke(filter) ?? []).Select(static item => new PickerRow(item, [], [], null));
		if (!page.IsText && page.Start.Length > 0 && typed == page.Start)
		{
			// Nobody has typed that. It is the answer for Enter, and the list is there all the same.
			return [..made, ..rows, ..page.Items.Where(item => !rows.Exists(row => ReferenceEquals(row.Item, item))).Select(static item => new PickerRow(item, [], [], null))];
		}

		rows.AddRange(made);
		return rows;
	}

	// The scores below this are of lines that have the text in one piece. From here on its letters have gaps.
	private const int Gaps = 3;

	// The score of a line that has each word somewhere.
	private const int InWords = 1000;

	/// <returns>The letters found in each of the texts.</returns>
	private static (int Score, int[] Text, int[] Sub, int[] Hardware)? Match(PickerItem item, string filter)
	{
		if (filter.Length == 0)
		{
			return item.OnlyFiltered ? null : (0, [], [], []);
		}

		if (ControlsFilter.Match(item.Text, filter) is { } hits)
		{
			var span = hits[^1] - hits[0];
			var score = span >= hits.Length ? Gaps + span
				: hits[0] == 0 ? 0
				: item.Text[hits[0] - 1] == ' ' ? 1
				: 2;
			if (score < Gaps || item is { OnlyFiltered: false, IsAside: false })
			{
				return (score, hits, [], []);
			}
		}

		var hardware = item.Hardware ?? string.Empty;
		foreach (var word in item.Words)
		{
			// Not with gaps: nothing in the line would show why it is there.
			if (ControlsFilter.Together(word, filter) is var (at, _))
			{
				var score = IsAll(item, filter) ? -1 : at == 0 ? 1 : 2;
				return ControlsFilter.Together(item.Sub, filter) is { } shown ? (score, [], Range(shown), [])
					: ControlsFilter.Together(hardware, filter) is { } said ? (score, [], [], Range(said))
					: (score, [], [], []);
			}
		}

		// "left 5" finds button 5 of the left stick.
		var (inText, inSub, inHardware) = (new SortedSet<int>(), new SortedSet<int>(), new SortedSet<int>());
		foreach (var word in filter.Split(' ', StringSplitOptions.RemoveEmptyEntries))
		{
			if (ControlsFilter.Together(item.Text, word) is { } text)
			{
				inText.UnionWith(Range(text));
			}
			else if (ControlsFilter.Together(item.Sub, word) is { } sub)
			{
				inSub.UnionWith(Range(sub));
			}
			else if (ControlsFilter.Together(hardware, word) is { } said)
			{
				inHardware.UnionWith(Range(said));
			}
			else if (!item.Words.Any(other => ControlsFilter.Together(other, word) is not null) && ControlsFilter.Together(item.Origin ?? string.Empty, word) is null)
			{
				return null;
			}
		}

		return (InWords, [.. inText], [.. inSub], [.. inHardware]);

		static int[] Range((int At, int Length) found) => [.. Enumerable.Range(found.At, found.Length)];
	}
}
