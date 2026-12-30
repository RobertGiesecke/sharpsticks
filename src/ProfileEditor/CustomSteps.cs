using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

public enum StepsOf
{
	Press,
	Release,
	Activated,
	Deactivated,
}

/// <summary>A step of a macro or of entering or leaving a mode.</summary>
/// <param name="Owner">The id of the route or of the mode.</param>
/// <param name="Action">The index in the profile, where a tap is three actions.</param>
public sealed record StepPlace(string Owner, StepsOf List, int Action)
{
	public bool IsOfMode => List is StepsOf.Activated or StepsOf.Deactivated;
}

/// <summary>Finds and changes steps that are written in C# outside the library.</summary>
public static class CustomSteps
{
	private static readonly (StepsOf List, string Name)[] Names =
	[
		(StepsOf.Press, "onPress"), (StepsOf.Release, "onRelease"), (StepsOf.Activated, "onActivated"), (StepsOf.Deactivated, "onDeactivated"),
	];

	public static ImmutableArray<MacroActionDto> Actions(ProfileDocument document, string owner, StepsOf list) => (list switch
	{
		StepsOf.Press => Route(document, owner)?.OnPress,
		StepsOf.Release => Route(document, owner)?.OnRelease,
		StepsOf.Activated => ModeTree.Find(document.Layers.OrEmpty(), owner)?.OnActivated,
		_ => ModeTree.Find(document.Layers.OrEmpty(), owner)?.OnDeactivated,
	}).OrEmpty();

	/// <summary>A step from custom code, or one that presses or releases an output from there. Null if there is no such step there.</summary>
	internal static ICustomDto? Find(ProfileDocument document, StepPlace place) =>
		Actions(document, place.Owner, place.List) is var actions && place.Action < actions.Length ? actions[place.Action] as ICustomDto : null;

	/// <summary>What has the settings of the step: the step itself or its output.</summary>
	internal static string CategoryOf(ICustomDto step) => step is CustomActionDto ? CustomCategories.MacroAction : CustomCategories.Output;

	/// <summary>Shows the settings of a step whose output has just been chosen, if it has some to set.</summary>
	/// <param name="step">The place of the step in its list, as the user sees it.</param>
	public static void ShowNewOutput(Workspace work, string owner, StepsOf list, int step)
	{
		var actions = Actions(work.Document, owner, list);
		var place = new StepPlace(owner, list, ModeSteps.ActionOf(ModeSteps.Read(work.Document, actions), step));
		if (Find(work.Document, place) is { Values.Count: 0 } and not CustomActionDto and var chosen && work.Kinds.Find(chosen.Type, chosen.Package)?.Schema.Properties.OrEmpty().IsEmpty == false)
		{
			work.SelectStep(place);
		}
	}

	/// <summary>Where the problems of the step are.</summary>
	public static string Path(ProfileDocument document, StepPlace place)
	{
		var index = place.IsOfMode
			? document.Layers.OrEmpty().TakeWhile(layer => !ProfileIds.Comparer.Equals(layer.Id, place.Owner)).Count()
			: document.Routes.OrEmpty().TakeWhile(route => route.Id != place.Owner).Count();
		return string.Create(CultureInfo.InvariantCulture, $"{(place.IsOfMode ? "layers" : "routes")}[{index}].{NameOf(place.List)}[{place.Action}]");
	}

	/// <summary>What the list is called in the profile.</summary>
	public static string NameOf(StepsOf list) => Names.First(entry => entry.List == list).Name;

	/// <summary>The step a problem lies in, if it is one from custom code.</summary>
	public static StepPlace? Of(ProfileDocument document, ProfileProblem problem)
	{
		if (problem.Ids.IsDefaultOrEmpty)
		{
			return null;
		}

		foreach (var (list, name) in Names)
		{
			var part = $"].{name}[";
			var start = problem.Path.IndexOf(part, StringComparison.Ordinal) + part.Length;
			if (start >= part.Length
			    && problem.Path.IndexOf(']', start) is > 0 and var end
			    && int.TryParse(problem.Path.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out var action))
			{
				var place = new StepPlace(problem.Ids[0], list, action);
				return Find(document, place) is null ? null : place;
			}
		}

		return null;
	}

	public static ProfileDocument WithValues(ProfileDocument document, StepPlace place, JsonObject values)
	{
		var before = Actions(document, place.Owner, place.List);
		if (Find(document, place) is not { } step)
		{
			return document;
		}

		ImmutableArray<MacroActionDto>? actions = step switch
		{
			CustomActionDto custom => before.SetItem(place.Action, custom with { Values = values }),
			ReleaseCustomDto release => before.SetItem(place.Action, release with { Values = values }),
			// A tap lets go of the same output again.
			PressCustomDto press when ModeSteps.IsTap(before, place.Action) =>
				before.SetItem(place.Action, press with { Values = values }).SetItem(place.Action + 2, ((ReleaseCustomDto)before[place.Action + 2]) with { Values = values }),
			PressCustomDto press => before.SetItem(place.Action, press with { Values = values }),
			_ => before,
		};
		return place.List switch
		{
			StepsOf.Press => RouteModifier.Replace(document, place.Owner, route => ((MacroRouteDto)route) with { OnPress = actions }),
			StepsOf.Release => RouteModifier.Replace(document, place.Owner, route => ((MacroRouteDto)route) with { OnRelease = actions }),
			StepsOf.Activated => ModeEdits.Change(document, place.Owner, layer => layer with { OnActivated = actions }),
			_ => ModeEdits.Change(document, place.Owner, layer => layer with { OnDeactivated = actions }),
		};
	}

	/// <summary>Where a selected step is after a change. Null if it is gone.</summary>
	public static StepPlace? Follow(ProfileDocument before, ProfileDocument after, StepPlace place)
	{
		if (Find(before, place) is not { } step)
		{
			return null;
		}

		// A step that was moved is still the same object.
		foreach (var list in place.IsOfMode ? new[] { StepsOf.Activated, StepsOf.Deactivated } : [StepsOf.Press, StepsOf.Release])
		{
			var actions = Actions(after, place.Owner, list);
			for (var index = 0; index < actions.Length; index++)
			{
				if (ReferenceEquals(actions[index], step))
				{
					return place with { List = list, Action = index };
				}
			}
		}

		// One whose settings were changed is at its old place.
		var length = Actions(before, place.Owner, place.List).Length;
		return Actions(after, place.Owner, place.List).Length == length && Find(after, place)?.Type == step.Type ? place : null;
	}

	private static MacroRouteDto? Route(ProfileDocument document, string id) =>
		document.Routes.OrEmpty().FirstOrDefault(route => route.Id == id) as MacroRouteDto;
}
