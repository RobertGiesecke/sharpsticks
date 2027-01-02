using System.Collections.Immutable;

namespace SharpSticks.ProfileEditor;

/// <summary>Notes of an import with the same text, which the lists show as one: the text once, and under it what it is about.</summary>
/// <param name="Text">Null for a note that stands alone, with its text in its own line.</param>
public sealed record NoteGroup<T>(string? Text, ImmutableArray<T> Notes)
{
	/// <summary>Those that are shown, until the user wants to see all.</summary>
	/// <param name="open">The texts of the groups that are open.</param>
	public ImmutableArray<T> Shown(IReadOnlySet<string> open) => Text is null || open.Contains(Text) || Notes.Length <= NoteGroups.First ? Notes : Notes[..NoteGroups.First];
}

/// <summary>Makes the groups of a list. A profile can have the same note for each of its 30 conditions.</summary>
public static class NoteGroups
{
	/// <summary>How many of a group are shown at first.</summary>
	public const int First = 3;

	/// <summary>In the order of the list. Each group is where its first note was.</summary>
	/// <param name="textOf">Null for a note that always stands alone.</param>
	public static ImmutableArray<NoteGroup<T>> Of<T>(ImmutableArray<T> notes, Func<T, string?> textOf)
	{
		var groups = new List<(string? Text, List<T> Notes)>();
		var places = new Dictionary<string, int>(StringComparer.Ordinal);
		foreach (var note in notes)
		{
			var text = textOf(note);
			if (text is not null && !places.TryAdd(text, groups.Count))
			{
				groups[places[text]].Notes.Add(note);
				continue;
			}

			groups.Add((text, [note]));
		}

		return [..groups.Select(static group => new NoteGroup<T>(group.Notes.Count > 1 ? group.Text : null, [..group.Notes]))];
	}
}
