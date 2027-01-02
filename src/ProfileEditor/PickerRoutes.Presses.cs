using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// A button that does one thing when it is tapped, and another when it is held longer.
public static partial class PickerRoutes
{
	/// <summary>The button that a route waits for, with the way it counts. Null for the routes of an axis.</summary>
	public static ButtonSourceDto? ButtonOf(RouteDto route) => SourceOf(route) as ButtonSourceDto;

	private static RouteDto WithButton(RouteDto route, ButtonSourceDto source) => route switch
	{
		ButtonRouteDto button => button with { Source = source },
		MacroRouteDto macro => macro with { Source = source },
		_ => route,
	};

	/// <summary>Another way for the button of a route to count.</summary>
	public static void SetPress(Workspace work, RouteDto route, PressEdit edit) =>
		work.Edit(document => RouteModifier.Replace(edit.Apply(document), route.Id, current => WithButton(current, edit.Source)), edit.Key is { } key ? $"{key}:{route.Id}" : null);

	/// <summary>Whether there can be another route for a longer press of the same button. Not if the button counts in another way already, or if the mode has such a route.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="route">The route.</param>
	/// <param name="isInherited">The route is set in another mode.</param>
	public static bool CanAddLonger(Workspace work, RouteDto route, bool isInherited)
	{
		if (isInherited || ButtonOf(route) is not { } source || !PressWays.IsUsual(source) || PressWays.HowOf(source) is not (null or PressHow.Tapped))
		{
			return false;
		}

		var button = PressWays.Button(source);
		return !work.Document.Routes.OrEmpty().Any(other => ProfileIds.Comparer.Equals(other.Layer, route.Layer) && ButtonOf(other) is PressSourceDto { How: PressHow.HeldFor } longer && longer.Source.Equals(button));
	}

	/// <summary>Asks what a longer press does. This route then only counts a tap, and a new one below it the longer press.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="route">The route of the button, see <see cref="CanAddLonger"/>.</param>
	public static PickerPage AddLonger(Workspace work, RouteDto route) => Output(work, "What does a longer press do?", isAxis: false, target =>
	{
		var id = ModeEdits.NewId(work.Document, "r");
		work.Edit(document =>
		{
			document = target.Apply(document);
			var routes = document.Routes.OrEmpty();
			var at = routes.IndexOf(routes.FirstOrDefault(other => ProfileIds.Comparer.Equals(other.Id, route.Id))!);
			if (at < 0 || ButtonOf(routes[at]) is not { } source)
			{
				return document;
			}

			var longer = PressWays.With(source, PressHow.HeldFor);
			RouteDto added = target.Value is ButtonTargetDto sent
				? new ButtonRouteDto { Id = id, Layer = route.Layer, Source = longer, Target = sent }
				: new MacroRouteDto { Id = id, Layer = route.Layer, Source = longer };
			return document with { Routes = routes.SetItem(at, WithButton(routes[at], PressWays.With(source, PressHow.Tapped))).Insert(at + 1, added) };
		});
		work.SelectRoute(id);
		return null;
	}, static (document, _) => document);
}
