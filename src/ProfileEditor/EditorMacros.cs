using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// What the search offers for macros.
public partial class Editor
{
	/// <summary>The steps that a list has only behind "Add step", by the words that somebody looks for.</summary>
	private IEnumerable<SearchItem> MacroActions(Workspace work)
	{
		if (_Tab == EditorTab.Routes && work.Route is MacroRouteDto macro && macro.Layer is var layer && ProfileIds.Comparer.Equals(layer ?? LayerDto.MainId, work.Layer.Id))
		{
			foreach (var step in PickerSteps.Offers(work, macro.Id))
			{
				yield return Do($"Add step: {char.ToLowerInvariant(step.Text[0])}{step.Text[1..]}", step.Sub, () =>
				{
					if (step.Choose() is { } question)
					{
						_Asker.Open(question, "macro-press-add");
					}
				}) with { IsHere = true, Words = step.Words };
			}
		}

		yield return Do("New macro…", "several steps, one after the other, once or again and again", () => AskForRoute(PickerRoutes.NewMacro)) with { Words = ["chain", "sequence", "record", "repeat", "turbo", "text to speech"] };
	}
}
