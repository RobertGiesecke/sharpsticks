using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the user does with something of another program that a profile doesn't have, see <see cref="NotImported"/>.</summary>
public static class NotImportedEdits
{
	/// <summary>All but those, because they have a list of their own.</summary>
	public static ImmutableArray<ProfileProblem> OthersOf(Workspace work) => [..work.Problems.Where(static problem => problem.Code != NotImported.Code)];

	/// <summary>"7 not imported".</summary>
	public static string Count(int number) => $"{number} not imported";

	/// <summary>Those with the same reason together.</summary>
	public static ImmutableArray<NoteGroup<NotImportedPart>> Groups(ImmutableArray<NotImportedPart> parts) =>
		NoteGroups.Of(parts, static part => part.Why.Length > 0 ? part.Why : null);

	/// <summary>The lines that the list has, from top to bottom.</summary>
	/// <param name="open">See <see cref="NoteGroup{T}.Shown"/>.</param>
	public static ImmutableArray<NotImportedPart> Shown(ImmutableArray<NoteGroup<NotImportedPart>> groups, IReadOnlySet<string> open) => [..groups.SelectMany(group => group.Shown(open))];

	/// <summary>Takes it out of the profile. The profile can have changed since it was drawn.</summary>
	public static ProfileDocument Done(ProfileDocument document, NotImportedPart part) =>
		NotImported.In(document).Contains(part) ? Without(document, part.Path) : document;

	public static ProfileDocument AllDone(ProfileDocument document)
	{
		// From the end, so that the others stay where they are.
		foreach (var part in NotImported.In(document).Reverse())
		{
			document = Without(document, part.Path);
		}

		return document;
	}

	private static ProfileDocument Without(ProfileDocument document, string path)
	{
		switch (ProblemPlace.Split(path))
		{
			case [{ Name: "origin" }, { Name: "notes", Index: { } note }]:
				return document with { Origin = document.Origin! with { Notes = document.Origin.Notes.OrEmpty().RemoveAt(note) } };
			case [{ Name: "layers", Index: { } index }, { Name: var list, Index: { } step }]:
				var layer = document.Layers.OrEmpty()[index];
				return document with { Layers = document.Layers.OrEmpty().SetItem(index, list == "onActivated" ? layer with { OnActivated = Steps(layer.OnActivated, step) } : layer with { OnDeactivated = Steps(layer.OnDeactivated, step) }) };
			case [{ Name: "routes", Index: { } index }]:
				return OverrideReferences.WithoutRoute(document, document.Routes.OrEmpty()[index].Id);
			case [{ Name: "routes", Index: { } index }, { Name: var list, Index: { } step }] when document.Routes.OrEmpty()[index] is MacroRouteDto macro:
				return document with { Routes = document.Routes.OrEmpty().SetItem(index, list == "onPress" ? macro with { OnPress = Steps(macro.OnPress, step) } : macro with { OnRelease = Steps(macro.OnRelease, step) }) };
			default:
				return document;
		}

		static ImmutableArray<MacroActionDto>? Steps(ImmutableArray<MacroActionDto>? steps, int index) => steps.OrEmpty().RemoveAt(index) is { IsEmpty: false } left ? left : null;
	}

	/// <summary>Where the page shows it: its route, its mode, or nowhere if it belongs to the whole profile.</summary>
	public static Place? PlaceOf(Workspace work, NotImportedPart part) =>
		!part.Path.StartsWith("origin.", StringComparison.Ordinal) ? PlaceText.OfPath(work, part.Path)?.Place
		: part.Layer is { } mode && ModeTree.Find(work.Layers, mode) is not null ? new() { Profile = work.ProfileId, Mode = mode }
		: null;

	/// <summary>The mode, or the macro that it was a step of.</summary>
	public static string WhereOf(Workspace work, NotImportedPart part) =>
		ProblemPlace.Split(part.Path) is [{ Name: "routes" }, { Name: not "" }, ..] ? ProblemPlace.Words(work, part.Path)
		: part.Layer is { } mode ? ModeTree.Name(work.Layers, mode)
		: "Whole profile";
}
