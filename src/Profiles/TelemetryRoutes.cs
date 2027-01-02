namespace SharpSticks.Profiles;

/// <summary>What runs for one route of a profile.</summary>
internal sealed record TelemetryRoute
{
	/// <summary>The numbers of the runtime's routes that are reported together, several only for zones.</summary>
	public required ImmutableArray<int> Numbers { get; init; }

	/// <summary>
	/// For a fine, absolute-relative, merged or split axis: one for each output axis, in the order in which the
	/// profile has them. The first is also in <see cref="Numbers"/>. Empty for every other route.
	/// </summary>
	public ImmutableArray<TelemetryPart> Parts { get; init; } = [];
}

/// <param name="Target">The property of the profile's route that names the output axis.</param>
/// <param name="Number">The runtime's route that drives it.</param>
internal readonly record struct TelemetryPart(string Target, int Number);

/// <summary>
/// Finds the runtime's routes for the ids of a profile. The runtime expands combined routes and merges
/// equal ones, so what runs are other objects than the compiled ones.
/// </summary>
/// <remarks>
/// One route of the profile can become several. A route with zones reports all of them together. A fine
/// axis reports its coarse output, and an absolute-relative axis its increase output; the other output
/// is in the parts.
/// </remarks>
internal static class TelemetryRoutes
{
	/// <returns>The routes in <paramref name="routes"/> for each profile route that runs.</returns>
	public static Dictionary<string, TelemetryRoute> Map(ImmutableArray<RouteOrigin> origins, ImmutableArray<RuntimeRoute> routes)
	{
		var found = new Dictionary<string, TelemetryRoute>(ProfileIds.Comparer);
		var taken = new HashSet<int>();
		foreach (var origin in origins)
		{
			if (Find(origin, routes, taken) is not { } number)
			{
				continue;
			}

			taken.Add(number);
			if (!found.TryGetValue(origin.Id, out var route))
			{
				found[origin.Id] = new() { Numbers = [number], Parts = PartsOf(origin, number, routes) };
			}
			else if (!route.Numbers.Contains(number))
			{
				found[origin.Id] = route with { Numbers = route.Numbers.Add(number) };
			}
		}

		return found;
	}

	private static ImmutableArray<TelemetryPart> PartsOf(RouteOrigin origin, int first, ImmutableArray<RuntimeRoute> routes)
	{
		return origin.Route switch
		{
			FineAxisRoute { Options: var options } => [new("coarse", first), ..Second("fine", options.FineAxis)],
			// The same axis for both directions is one output.
			AbsoluteRelativeAxisRoute { Options: var options } when options.IncreaseAxis == options.DecreaseAxis => [new("increase", first)],
			AbsoluteRelativeAxisRoute { Options: var options } => [new("increase", first), ..Second("decrease", options.DecreaseAxis)],
			SplitAxisRoute { Options: { Lower: null } } => [new(SplitAxisRouteDto.UpperPath, first)],
			SplitAxisRoute { Options: var options } => [new(SplitAxisRouteDto.LowerPath, first), ..options.Upper is { } upper ? Second(SplitAxisRouteDto.UpperPath, upper.OutputBinding) : []],
			AxisRoute { Modifier: MergeAxesModifier } => [new("target", first)],
			_ => [],
		};

		// A layer has at most one route for each output axis.
		IEnumerable<TelemetryPart> Second(string target, OutputAxisBinding axis) => routes.Index()
			.Where(route => ProfileIds.Comparer.Equals(route.Item.Layer, origin.Layer)
			                && route.Item.Route is AxisRoute running && running.OutputBinding == axis)
			.Select(route => new TelemetryPart(target, route.Index));
	}

	private static int? Find(RouteOrigin origin, ImmutableArray<RuntimeRoute> routes, HashSet<int> taken)
	{
		int? similar = null;
		for (var number = 0; number < routes.Length; number++)
		{
			var route = routes[number];
			if (!ProfileIds.Comparer.Equals(route.Layer, origin.Layer))
			{
				continue;
			}

			// Two equal routes run as one, and then both ids report it.
			if (origin.Route.Equals(route.Route))
			{
				return number;
			}

			// Merging can replace parts of a route by equal ones that don't compare as equal, such as a list of
			// macro steps. The order within a layer stays, so the first one that is left is the right one.
			if (similar is null && !taken.Contains(number) && IsSame(origin.Route, route.Route))
			{
				similar = number;
			}
		}

		return similar;
	}

	private static bool IsSame(IRoute compiled, IRoute running) => (compiled, running) switch
	{
		// A layer has at most one route for each output axis.
		(AxisRoute a, AxisRoute b) => a.OutputBinding == b.OutputBinding,
		(FineAxisRoute a, AxisRoute b) => a.Options.CoarseAxis == b.OutputBinding,
		(AbsoluteRelativeAxisRoute a, AxisRoute b) => a.Options.IncreaseAxis == b.OutputBinding,
		(SplitAxisRoute a, AxisRoute b) => (a.Options.Lower ?? a.Options.Upper)?.OutputBinding == b.OutputBinding,
		(AxisToMouseRoute a, AxisToMouseRoute b) => a.Source.Equals(b.Source) && a.Direction == b.Direction,
		(AxisToScrollRoute a, AxisToScrollRoute b) => a.Source.Equals(b.Source) && a.Axis == b.Axis && a.Unit == b.Unit,
		(AxisZoneRoute a, AxisZoneRoute b) => a.Source.Equals(b.Source) && a.Target.Equals(b.Target),
		(ButtonToTargetRoute a, ButtonToTargetRoute b) => a.Source.Equals(b.Source) && a.Target.Equals(b.Target),
		(ButtonMacroRoute a, ButtonMacroRoute b) => a.Binding.Equals(b.Binding),
		_ => false,
	};
}
