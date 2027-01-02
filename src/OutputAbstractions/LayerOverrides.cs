namespace SharpSticks.OutputAbstractions;

/// <summary>
/// Where a runtime route comes from. Equal routes are merged and combined ones expanded, so one runtime
/// route can have several origins, and one origin several runtime routes.
/// </summary>
/// <param name="Index">The place in the routes that were passed to the builder.</param>
/// <param name="IsFineHalf">It is the second output of a <see cref="FineAxisRoute"/>.</param>
internal readonly record struct LayerRouteOrigin(int Index, bool IsFineHalf = false);

/// <summary>What drives an output axis in a layer, or where it rests if nothing does.</summary>
/// <param name="Route">The active axis route, or -1.</param>
internal readonly record struct AxisOutputState(int Route, BlockedAxisOutput Rest);

/// <summary>
/// Routes that replace single inherited ones, and layers that block some. Only exists if a profile uses
/// either. Everything is worked out while the layers' selections are built; a frame knows nothing of it.
/// </summary>
internal sealed class LayerOverrides(ImmutableArray<IConfigurableRoute> routes, int[] routeLayers)
{
	private sealed record Block(HashSet<int>? Routes, object? Source, BlockedAxisOutput Output);

	/// <summary>By layer: the routes that it replaces or blocks one by one.</summary>
	private HashSet<int>[] _TakenOut = [];

	/// <summary>By layer. Those of inputs first, because a block of a route wins over them.</summary>
	private Block[][] _Blocks = [];

	private ImmutableArray<int>[] _Ancestries = [];

	/// <summary>By layer: whether nothing below it works in it, see <see cref="Layer.TakesOverNothing"/>.</summary>
	private bool[] _IsAlone = [];

	/// <summary>By layer: which runtime routes work in it.</summary>
	private bool[][] _Active = [];

	/// <summary>By layer: the runtime routes that stay hidden although the route that hid them was taken out.</summary>
	private HashSet<int>[] _StillHidden = [];

	public static bool AreUsed(ImmutableArray<IConfigurableRoute> routes, IReadOnlyList<Layer> layers) =>
		routes.Any(static route => route is LayeredRoute { Replaces: not null })
		|| layers.Any(static layer => !layer.Blocks.IsDefaultOrEmpty);

	/// <summary>
	/// Merges equal routes and expands combined ones, as the builder does for a profile without
	/// overrides, and keeps track of where each came from.
	/// </summary>
	public static IEnumerable<LayerRoute<IRoute>> Normalize(IEnumerable<(IRoute Route, int Index)> group, int layerId)
	{
		var merged = Merge(group.Select(static entry => (entry.Route, new List<LayerRouteOrigin> { new(entry.Index) })));
		var expanded = merged.SelectMany(static entry => entry.Route is ICombinedRoute
			? entry.Route.Expand().Select((child, part) => (child, entry.Origins
				.Select(origin => origin with { IsFineHalf = entry.Route is FineAxisRoute && part > 0 }).ToList()))
			: [entry]);
		return Merge(expanded).Select(entry => new LayerRoute<IRoute>(entry.Route, layerId, entry.Origins));
	}

	private static List<(IRoute Route, List<LayerRouteOrigin> Origins)> Merge(
		IEnumerable<(IRoute Route, List<LayerRouteOrigin> Origins)> entries)
	{
		var all = entries.ToList();
		ImmutableArray<IRoute> routes = [..all.Select(static entry => entry.Route)];
		routes = routes.MergeOrGetAll();
		using var places = new PooledDictionary<IRoute, int>();
		var result = new List<(IRoute Route, List<LayerRouteOrigin> Origins)>(all.Count);
		for (var index = 0; index < all.Count; index++)
		{
			if (places.TryGetValue(routes[index], out var place))
			{
				result[place].Origins.AddRange(all[index].Origins);
			}
			else
			{
				places.Add(routes[index], result.Count);
				result.Add((routes[index], all[index].Origins));
			}
		}

		return result;
	}

	/// <summary>Finds the routes that are named, and checks that each is inherited where it is named.</summary>
	/// <param name="layers">All layers.</param>
	/// <param name="ancestries">By layer: the main layer first, the layer itself last.</param>
	public void Resolve(IReadOnlyList<Layer> layers, IReadOnlyList<ImmutableArray<int>> ancestries)
	{
		_Ancestries = [..ancestries];
		_TakenOut = new HashSet<int>[layers.Count];
		_Blocks = new Block[layers.Count][];
		_Active = new bool[layers.Count][];
		_StillHidden = new HashSet<int>[layers.Count];
		_IsAlone = [..layers.Select(static layer => layer.TakesOverNothing)];
		for (var layerId = 0; layerId < layers.Count; layerId++)
		{
			var takenOut = _TakenOut[layerId] = [];
			for (var index = 0; index < routes.Length; index++)
			{
				if (routeLayers[index] == layerId && routes[index] is LayeredRoute { Replaces: { IsDefault: false } replaces })
				{
					foreach (var reference in replaces)
					{
						takenOut.UnionWith(Find(reference, layerId, layers));
					}
				}
			}

			var blocks = new List<Block>();
			foreach (var block in layers[layerId].Blocks.IsDefault ? [] : layers[layerId].Blocks)
			{
				if (block.Route is { } reference)
				{
					var found = Find(reference, layerId, layers);
					takenOut.UnionWith(found);
					blocks.Add(new(found, null, block.AxisOutput));
				}
				else
				{
					blocks.Add(new(null, KeyOf(block.Source!), block.AxisOutput));
				}
			}

			_Blocks[layerId] = [..blocks.OrderBy(static block => block.Routes is null ? 0 : 1)];
		}
	}

	private static object KeyOf(object source) => source is IAxisSource axis ? AxisSourceEvent.KeyOf(axis) : source;

	private HashSet<int> Find(RouteReference reference, int layerId, IReadOnlyList<Layer> layers)
	{
		// The object that was passed in. Equality is only for a copy of it: two equal routes in different
		// layers are two routes.
		var found = Inherited((route, layered) => reference switch
		{
			string id => string.Equals(layered?.Id, id, StringComparison.OrdinalIgnoreCase),
			IConfigurableRoute other => ReferenceEquals(route, other) || ReferenceEquals(layered, other),
			_ => false,
		});
		if (found.Count == 0 && reference is IConfigurableRoute wanted)
		{
			found = Inherited((route, layered) => route.Equals(wanted) || layered?.Equals(wanted) == true);
		}

		return found.Count > 0
			? found
			: throw new InvalidOperationException(
				$"The layer '{layers[layerId].Name}' replaces or blocks the route '{Describe(reference)}', but does not inherit it.");

		HashSet<int> Inherited(Func<IConfigurableRoute, LayeredRoute?, bool> matches) =>
		[
			..Enumerable.Range(0, routes.Length).Where(index =>
				IsAbove(routeLayers[index], layerId)
				&& matches(routes[index] is LayeredRoute { Route: var inner } ? inner : routes[index], routes[index] as LayeredRoute)),
		];
	}

	private static string? Describe(RouteReference reference) => reference switch
	{
		string id => id,
		IConfigurableRoute route => route.ToString(),
		_ => null,
	};

	private bool IsAbove(int ancestor, int layerId) => ancestor != layerId && _Ancestries[layerId].Contains(ancestor);

	/// <summary>Whether the route still hides inherited ones from the same input by its layer's rule.</summary>
	public bool HidesSameSource(LayerRouteInfo info) =>
		info.Origins!.Any(origin => routes[origin.Index] is not LayeredRoute { Replaces: not null });

	/// <summary>Which routes can't work in the layer, whatever its other routes do. Its base has to be worked out before.</summary>
	public bool[] FindTakenOut(ReadOnlySpan<LayerRouteInfo> infos, IReadOnlyList<Layer> layers, int layerId)
	{
		var takenOut = new bool[infos.Length];
		HashSet<int> stillHidden = _StillHidden[layerId] = [];
		if (_Ancestries[layerId] is not [.., var baseId, _])
		{
			return takenOut;
		}

		stillHidden.UnionWith(_StillHidden[baseId]);
		for (var index = 0; index < infos.Length; index++)
		{
			takenOut[index] = IsTakenOut(infos[index], layerId);
			if (!takenOut[index] || !_Active[baseId][index])
			{
				continue;
			}

			// It worked in the base layer. What it hid there stays hidden. Otherwise blocking a route would
			// bring back the one that it took the place of.
			for (var other = 0; other < infos.Length; other++)
			{
				if (IsAbove(infos[other].LayerId, infos[index].LayerId) && Hides(infos[index], infos[other], layers[infos[index].LayerId]))
				{
					stillHidden.Add(other);
				}
			}
		}

		foreach (var index in stillHidden)
		{
			takenOut[index] = true;
		}

		return takenOut;
	}

	public void SetActive(int layerId, bool[] active) => _Active[layerId] = active;

	// The rules of LayerRoutingTable for two routes.
	private bool Hides(LayerRouteInfo route, LayerRouteInfo inherited, Layer layer) =>
		layer.HideSameSource && HidesSameSource(route) && route.Source is { } source && source.Equals(inherited.Source)
		|| route.Target is { } target && target.Equals(inherited.Target)
		&& (layer.HideSameTarget || route.ExclusiveTarget && inherited.ExclusiveTarget);

	/// <summary>
	/// Whether the selected layer or one between it and the route's own layer takes the route out. That
	/// stays so even if the route that replaces it is itself replaced or blocked further down.
	/// </summary>
	private bool IsTakenOut(LayerRouteInfo info, int selectedLayer)
	{
		return _Blocks.Where((_, layerId) => IsBetween(layerId))
			       .Any(blocks => blocks.Any(block => block.Source is { } source && source.Equals(info.Source)))
		       || info.Origins!.All(origin =>
			       _TakenOut.Where((_, layerId) => IsBetween(layerId)).Any(takenOut => takenOut.Contains(origin.Index)));

		bool IsBetween(int layerId) =>
			IsAbove(info.LayerId, layerId) && _Ancestries[selectedLayer].Contains(layerId);
	}

	/// <summary>Where the blocks of the selected layer and its bases leave the output axes.</summary>
	/// <param name="axes">The axis routes.</param>
	/// <param name="selectedLayer">The layer to work out.</param>
	/// <param name="isActive">Whether an axis route works in a layer.</param>
	/// <param name="setRest">Gets an axis route and what its output does. The last call for an output counts.</param>
	public void FindRests(ReadOnlySpan<LayerRouteInfo> axes, int selectedLayer, Func<int, int, bool> isActive,
		Action<int, BlockedAxisOutput> setRest)
	{
		using var blocked = new PooledSet<int>();
		var ancestry = _Ancestries[selectedLayer];

		var first = 1;
		for (var depth = 1; depth < ancestry.Length; depth++)
		{
			// What is below it has no part in this. Its own blocks still say where an axis stays.
			first = _IsAlone[ancestry[depth]] ? depth : first;
		}

		// From the main layer down, so that the nearest layer has the last word.
		for (var depth = first; depth < ancestry.Length; depth++)
		{
			var layerId = ancestry[depth];
			foreach (var block in _Blocks[layerId])
			{
				for (var axis = 0; axis < axes.Length; axis++)
				{
					if (IsAbove(axes[axis].LayerId, layerId) && Covers(block, axes[axis], axis, ancestry[depth - 1]))
					{
						blocked.Add(axis);
						// The two halves share one setting, and it is meant for the coarse one.
						setRest(axis, axes[axis].Origins!.All(static origin => origin.IsFineHalf) && !block.Output.IsKept
							? BlockedAxisOutput.Center
							: block.Output);
					}
				}
			}
		}

		return;

		// A block of an input is only about the outputs that the input was driving.
		bool Covers(Block block, LayerRouteInfo info, int axis, int baseLayer) => block.Routes is { } named
			? info.Origins!.Any(origin => named.Contains(origin.Index))
			: block.Source!.Equals(info.Source) && (isActive(baseLayer, axis) || blocked.Contains(axis));
	}
}
