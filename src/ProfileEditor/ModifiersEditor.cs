using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// What can be done with the shared modifiers from every tab.
public partial class Editor
{
	/// <summary>The one whose details are shown, which are then no details of a route. Null on every other tab.</summary>
	private string? ShownModifier(Workspace work) => _Tab == EditorTab.Modifiers ? PaneSelection.Of(work).Modifier : null;

	private void AddModifier()
	{
		var work = _Work!;
		_Cards.Close();
		_Asker.Open(ModifierPages.New(work, id => _ = GoToModifierAsync(work, id)), _Tab == EditorTab.Modifiers ? "modifiers-list" : null);
	}

	/// <summary>The copy is selected, and its name can be typed over.</summary>
	private async Task DuplicateModifier(string id)
	{
		var work = _Work!;
		_Cards.Close();
		work.EndStep();
		var copy = ModeEdits.NewId(work.Document, "c");
		work.Edit(document => SharedModifiers.Duplicate(document, id, copy));
		ModifiersView.Of(work).Scope = ModifierScope.All;
		await GoToFieldAsync(PlaceText.OfModifier(work, copy), "shared-name", isName: true);
	}

	/// <summary>One that isn't used goes at once. For every other one the question is what takes its place.</summary>
	private void RemoveModifier(string id)
	{
		var work = _Work!;
		_Cards.Close();
		if (SharedReferences.Of(work.Document, id).IsNone)
		{
			Remove(document => SharedModifiers.Remove(document, id));
		}
		else
		{
			_Asker.Open(ModifierPages.Remove(work, id, Remove), "modifiers-list");
		}

		void Remove(Func<ProfileDocument, ProfileDocument> change)
		{
			// The next one in the list is selected then, so that several can go one after the other.
			var all = SharedModifiers.Of(work.Document);
			var at = all.Select(static entry => entry.Id).ToList().FindIndex(other => ProfileIds.Comparer.Equals(other, id));
			var next = all.Length < 2 ? null : all[at + 1 < all.Length ? at + 1 : at - 1].Id;
			work.EndStep();
			work.Edit(change);
			if (_Tab == EditorTab.Modifiers)
			{
				PaneSelection.Of(work).SelectModifier(next);
				FocusList();
			}
		}
	}

	private Task GoToModifierAsync(Workspace work, string id)
	{
		// Nothing uses a new one yet, so the other lists don't have it.
		ModifiersView.Of(work).Scope = ModifierScope.All;
		return GoAsync(PlaceText.OfModifier(work, id));
	}

	/// <summary>What the search offers for the selected one, and for a new one from every tab. Those with a button on the page come from there.</summary>
	private IEnumerable<SearchItem> ModifierActions(Workspace work)
	{
		if (_Tab != EditorTab.Modifiers)
		{
			yield return Do("New modifier…", "a curve, a blend or another one with a name", AddModifier, "Insert");
		}
		else if (RenameModifier() is { } rename)
		{
			yield return rename;
		}
	}

	private SearchItem? RenameModifier() => _Work is { } work && ShownModifier(work) is { } id && work.Document.Curves?.GetValueOrDefault(id) is { } modifier
		? Do("Rename modifier…", SharedModifiers.Name(work.Document, modifier), () => ModeDom.Focus(Js, "shared-name", select: true), "F2") with { IsHere = true }
		: null;
}
