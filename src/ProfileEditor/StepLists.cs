using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One of the lists of steps of a profile: of a macro route, or of a mode.</summary>
/// <param name="RouteId">The macro route, or null for a mode.</param>
/// <param name="LayerId">The mode, or null for a route.</param>
/// <param name="IsSecond">On release of a route, or on leaving a mode. Otherwise on press, or on entering.</param>
public readonly record struct StepListRef(string? RouteId, string? LayerId, bool IsSecond)
{
	public static StepListRef OfRoute(string routeId, bool isRelease) => new(routeId, null, isRelease);
	public static StepListRef OfMode(string layerId, bool isLeave) => new(null, layerId, isLeave);
}

/// <summary>Moving a step from one list of steps into another, wherever the two are.</summary>
public static class StepLists
{
	public static ImmutableArray<MacroActionDto>? Get(ProfileDocument document, StepListRef list)
	{
		if (list.RouteId is { } routeId)
		{
			return document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, routeId)) is MacroRouteDto macro
				? list.IsSecond ? macro.OnRelease : macro.OnPress
				: null;
		}

		return ModeTree.Find(document.Layers.OrEmpty(), list.LayerId) is { } layer ? list.IsSecond ? layer.OnDeactivated : layer.OnActivated : null;
	}

	public static bool Exists(ProfileDocument document, StepListRef list) => list.RouteId is { } routeId
		? document.Routes.OrEmpty().Any(route => route is MacroRouteDto && ProfileIds.Comparer.Equals(route.Id, routeId))
		: ModeTree.Find(document.Layers.OrEmpty(), list.LayerId) is not null;

	public static ProfileDocument Set(ProfileDocument document, StepListRef list, ImmutableArray<MacroActionDto>? actions) => list.RouteId is { } routeId
		? RouteModifier.Replace(document, routeId, route => route is not MacroRouteDto macro ? route
			: list.IsSecond ? macro with { OnRelease = actions }
			: macro with { OnPress = actions })
		: ModeEdits.Change(document, list.LayerId!, layer => list.IsSecond ? layer with { OnDeactivated = actions } : layer with { OnActivated = actions });

	/// <summary>Takes a step out of one list and puts it into another one. Nothing changes if one of the two is not there.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="from">The list the step is in.</param>
	/// <param name="index">Which step of it, counted as the lists show them: a tap is one step.</param>
	/// <param name="to">Another list.</param>
	/// <param name="toIndex">Before which step of that one. Its length or more for the end.</param>
	/// <param name="copy">The step also stays where it was.</param>
	public static ProfileDocument Move(ProfileDocument document, StepListRef from, int index, StepListRef to, int toIndex, bool copy)
	{
		var steps = ModeSteps.Read(document, Get(document, from));
		if (from == to || index < 0 || index >= steps.Length || !Exists(document, from) || !Exists(document, to))
		{
			return document;
		}

		var step = steps[index];
		if (!copy)
		{
			document = Set(document, from, ModeSteps.Write(steps.RemoveAt(index)));
		}

		var target = ModeSteps.Read(document, Get(document, to));
		return Set(document, to, ModeSteps.Write(target.Insert(Math.Clamp(toIndex, 0, target.Length), step)));
	}
}
