namespace SharpSticks.Profiles;

/// <summary>What the runtime and a script are told in place of zones without an output, which are no routes there.</summary>
internal static class ZonesWithoutOutput
{
	/// <summary>The names that a route of the profile has in the runtime: its own, or those of its zones.</summary>
	/// <param name="id">Of a route or of a single zone.</param>
	public static IEnumerable<string> RuntimeIds(this ProfileDocument document, string id)
	{
		foreach (var route in document.Routes.OrEmpty())
		{
			if (route is ZonesRouteDto zones && ProfileIds.Comparer.Equals(route.Id, id))
			{
				return zones.Bound.Select(static zone => zone.Id);
			}

			if ((route as ZonesRouteDto)?.Zones.OrEmpty().Any(zone => zone.Target is null && ProfileIds.Comparer.Equals(zone.Id, id)) == true)
			{
				return [];
			}
		}

		return [id];
	}

	/// <summary>
	/// The blocks of a layer, and those that take the inherited routes out in place of its zones without an output. The layer has a
	/// route of that axis all the same, and <see cref="LayerReport"/> counts it as one.
	/// </summary>
	/// <param name="document">The profile.</param>
	/// <param name="layer">One of its layers.</param>
	/// <param name="isRead">Whether another route could read the axis. Without one there is nothing to take out, and a device isn't needed only for that.</param>
	public static IEnumerable<BlockDto> AllBlocks(this ProfileDocument document, LayerDto layer, Func<AxisSourceDto, bool>? isRead = null)
	{
		var routes = document.Routes.OrEmpty().OfType<ZonesRouteDto>()
			.Where(route => ProfileIds.Comparer.Equals(route.Layer, layer.Id) && route.Zones.OrEmpty().Any(static zone => zone.Target is null));
		return layer.Blocks.OrEmpty().Concat(routes.SelectMany(IEnumerable<BlockDto> (route) => route.Replaces switch
		{
			null => (layer.HideSameSource ?? true) && isRead?.Invoke(route.Source) != false ? [new() { Axis = route.Source }] : [],
			{ } replaces when route.Bound.IsEmpty => replaces.OrEmpty().Select(static id => new BlockDto { Route = id }),
			// Its other zones say it.
			_ => [],
		}));
	}
}
