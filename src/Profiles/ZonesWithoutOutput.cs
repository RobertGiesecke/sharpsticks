namespace SharpSticks.Profiles;

/// <summary>Zones without an output, a split axis without one for any half, steps without one, and what was only noted by an importer are no routes in the runtime.</summary>
internal static class ZonesWithoutOutput
{
	/// <summary>
	/// Whether the route is one without any output. A route that sends nothing takes nothing over: the inherited routes of its axis go
	/// on, and those that it names in <see cref="RouteDto.Replaces"/> too, until its first zone gets an output.
	/// </summary>
	public static bool SendsNothing(this RouteDto route) =>
		route is ZonesRouteDto { Bound.IsEmpty: true } or SplitAxisRouteDto { Lower.Target: null, Upper.Target: null } or StepsRouteDto { More: null, Less: null } or UnsupportedRouteDto { Why: not null };

	/// <summary>The names that a route of the profile has in the runtime: its own, or those of its zones.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="id">Of a route or of a single zone.</param>
	public static IEnumerable<string> RuntimeIds(this ProfileDocument document, string id)
	{
		foreach (var route in document.Routes.OrEmpty())
		{
			if (route is ZonesRouteDto zones && ProfileIds.Comparer.Equals(route.Id, id))
			{
				return zones.Bound.Select(static zone => zone.Id);
			}

			if (route is SplitAxisRouteDto or StepsRouteDto or UnsupportedRouteDto && route.SendsNothing() && ProfileIds.Comparer.Equals(route.Id, id))
			{
				return [];
			}

			if ((route as ZonesRouteDto)?.Zones.OrEmpty().Any(zone => zone.Target is null && ProfileIds.Comparer.Equals(zone.Id, id)) == true)
			{
				return [];
			}
		}

		return [id];
	}
}
