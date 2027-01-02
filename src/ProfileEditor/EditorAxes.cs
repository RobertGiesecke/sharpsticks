using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// What the search offers for axes.
public partial class Editor
{
	/// <summary>An axis that stays where it is, and the modifiers that only the list in the details of a route has otherwise.</summary>
	private IEnumerable<SearchItem> AxisActions(Workspace work)
	{
		yield return Do("New axis that stays where it is…", MovedAxes.About, () => _Asker.Open(MovedAxes.Ask(work, picked =>
		{
			work.Edit(picked.Apply);
			GoToComputed(work, ComputedInputs.IdIn(picked.Value)!);
			return null;
		}), "controls")) with { Words = MovedAxes.Words };

		var shown = _Tab == EditorTab.Routes && work.Route is { } selected && IsOwn(selected) ? selected : null;
		if (shown is not null && ModifierStages.Resolve(work.Document, RouteModifier.Get(shown)).Modifier is not ModifierChainDto)
		{
			// The details have them as actions then.
			yield break;
		}

		var routes = work.Document.Routes.OrEmpty().Where(IsOwn).ToList();
		foreach (var (choice, name, action, _) in AxisModifierChoices.All)
		{
			yield return shown is not null
				? Do($"Add step: {char.ToLowerInvariant(name[0])}{name[1..]}", "after the other steps of this route", () => AddAxisStep(work, shown, choice)) with { IsHere = true, Words = WordsOf(choice) }
				: Do($"{action}…", $"to a route of {ModeTree.Name(work.Layer)}", () => _Asker.Open(AskForAxisRoute(work, choice), "routes-list")) with
				{
					Words = WordsOf(choice), Disabled = routes.Count == 0 ? "no route of this mode has an axis with a modifier" : null,
				};
		}

		bool IsOwn(RouteDto route) => RouteModifier.Has(route) && ProfileIds.Comparer.Equals(route.Layer, work.Layer.Id);
	}

	private static System.Collections.Immutable.ImmutableArray<string> WordsOf(string choice) => choice switch
	{
		AxisModifierChoices.AddPoints => ["response curve"],
		AxisModifierChoices.AddRound => ["deadzone", "radial"],
		_ => ["center"],
	};

	private static PickerPage AskForAxisRoute(Workspace work, string choice, Func<RouteDto, PickerPage?> done)
	{
		var text = new RouteText(work.Document);
		return new()
		{
			Title = "For which route?",
			Items =
			[
				..work.Document.Routes.OrEmpty().Where(route => RouteModifier.Has(route) && ProfileIds.Comparer.Equals(route.Layer, work.Layer.Id) && AxisModifierChoices.Of(RouteModifier.Get(route)) != choice)
					.Select(route => new PickerItem { Text = text.Name(route), Sub = $"from {text.Line(route).Input.Full}", Category = RouteModifier.Shape(work.Document, RouteModifier.Get(route)), Choose = () => done(route) }),
			],
		};
	}

	private PickerPage AskForAxisRoute(Workspace work, string choice) => AskForAxisRoute(work, choice, route => Choose(work, route, choice));

	private void AddAxisStep(Workspace work, RouteDto route, string choice)
	{
		if (Choose(work, route, choice) is { } question)
		{
			_Asker.Open(question, "routes-list");
		}
	}

	private PickerPage? Choose(Workspace work, RouteDto route, string choice) => AxisModifierChoices.Choose(work, choice, RouteModifier.Get(route), isStep: false, (modifier, step, prepare) =>
	{
		work.EndStep();
		work.Edit(document => RouteModifier.Replace(prepare?.Invoke(document) ?? document, route.Id, known => RouteModifier.Set(known, modifier)));
		_ = GoAsync(PlaceOf(work, EditorTab.Routes) with { Route = route.Id });
	});
}
