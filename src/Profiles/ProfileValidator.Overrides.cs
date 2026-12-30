namespace SharpSticks.Profiles;

// Routes that replace single inherited ones, and blocks.
public static partial class ProfileValidator
{
	private sealed partial class Walker
	{
		private readonly Dictionary<LayerDto, LayerReport> _Reports = new(ReferenceEqualityComparer.Instance);

		private LayerReport Report(LayerDto layer)
		{
			if (!_Reports.TryGetValue(layer, out var report))
			{
				_Reports.Add(layer, report = LayerReport.For(_Document, layer));
			}

			return report;
		}

		/// <summary>The route with this id, or the one with this zone.</summary>
		private RouteDto? FindRoute(string id) => _Routes.FirstOrDefault(route =>
			ProfileIds.Comparer.Equals(route.Id, id)
			|| (route is ZonesRouteDto zones && zones.Zones.OrEmpty().Any(zone => ProfileIds.Comparer.Equals(zone.Id, id))));

		private static string NameOf(LayerDto layer) => layer.Name ?? (ProfileIds.IsMain(layer.Id) ? "Main" : layer.Id);

		private void CheckReplaces()
		{
			var replaced = new HashSet<string>();
			for (var index = 0; index < _Routes.Length; index++)
			{
				var route = _Routes[index];
				if (FindLayer(route.Layer) is not { } layer)
				{
					continue;
				}

				var replaces = route.Replaces.OrEmpty();
				for (var entry = 0; entry < replaces.Length; entry++)
				{
					var path = $"routes[{index}].replaces[{entry}]";
					if (!CheckInherited(replaces[entry], layer, "route.replaces", "overrides", path))
					{
						continue;
					}

					// It counts with the first output.
					if (route.SendsNothing())
					{
						continue;
					}

					if (!replaced.Add($"{ProfileIds.Normalize(layer.Id)}/{ProfileIds.Normalize(replaces[entry])}"))
					{
						Error("route.replaces.twice", path, $"An inherited route is overridden twice in '{NameOf(layer)}'.");
					}
					else if (Report(layer).Routes
						         .Where(status => IsNamed(status, replaces[entry]))
						         .SelectMany(static status => status.HiddenBy)
						         .FirstOrDefault(static reason => reason is { Kind: HideKind.Replaced, Distance: > 0 }) is { } earlier)
					{
						Warning("route.replaces.gone", path,
							$"The route that this one overrides in '{NameOf(layer)}' is already overridden in '{NameOf(earlier.Layer)}'. Both overrides may work at the same time.");
					}
				}
			}
		}

		private static bool IsNamed(RouteStatus status, string id) =>
			ProfileIds.Comparer.Equals(status.Route.Id, id) || ProfileIds.Comparer.Equals(status.Zone?.Id, id);

		private void CheckBlocks(LayerDto layer, string path)
		{
			var blocks = layer.Blocks.OrEmpty();
			var blocked = new HashSet<string>(ProfileIds.Comparer);
			for (var index = 0; index < blocks.Length; index++)
			{
				var block = blocks[index];
				var blockPath = $"{path}.blocks[{index}]";
				switch (block)
				{
					case { Route: { } route, Axis: null, Button: null }:
						if (CheckInherited(route, layer, "block.route", "blocks", $"{blockPath}.route") && !blocked.Add(route))
						{
							Error("block.route.twice", $"{blockPath}.route", $"'{NameOf(layer)}' blocks the same route twice.");
						}

						break;
					case { Route: null, Axis: { } axis, Button: null }:
						CheckSource(axis, $"{blockPath}.axis");
						CheckHasBase(layer, blockPath);
						break;
					case { Route: null, Axis: null, Button: { } button }:
						CheckSource(button, $"{blockPath}.button");
						CheckHasBase(layer, blockPath);
						break;
					default:
						Error("block.target", blockPath, "A block is for one route, one axis or one button.");
						break;
				}

				switch (block)
				{
					case { Output: BlockedAxisBehavior.Value, Value: null }:
						Error("value.missing", blockPath, "A blocked output with a custom value needs that value.");
						break;
					case { Output: BlockedAxisBehavior.Value, Value: { } value }:
						CheckRange(value, -1, 1, $"{blockPath}.value");
						break;
					case { Value: not null }:
						Error("value.unexpected", $"{blockPath}.value", "Only a blocked output with a custom value has a value.");
						break;
				}
			}
		}

		private void CheckHasBase(LayerDto layer, string path)
		{
			if (ProfileIds.IsMain(layer.Id))
			{
				Error("block.main", path, "The main mode inherits nothing that it could block.");
			}
		}

		private bool CheckInherited(string id, LayerDto layer, string code, string verb, string path)
		{
			if (FindRoute(id) is not { } target)
			{
				Error($"{code}.unknown", path, $"'{NameOf(layer)}' {verb} a route that does not exist anymore.");
				return false;
			}

			if (ProfileIds.Comparer.Equals(target.Layer, layer.Id))
			{
				Error($"{code}.not-inherited", path, $"'{NameOf(layer)}' {verb} one of its own routes. Only inherited ones can be named here.");
				return false;
			}

			if (!Report(layer).Ancestry.Any(ancestor => ProfileIds.Comparer.Equals(ancestor.Id, target.Layer)))
			{
				var from = FindLayer(target.Layer) is { } other ? NameOf(other) : target.Layer;
				Error($"{code}.not-inherited", path, $"'{NameOf(layer)}' {verb} a route of '{from}', but does not inherit from it.");
				return false;
			}

			return true;
		}

		/// <summary>The pairs of which only one half works in a layer.</summary>
		private HashSet<RouteDto> FindHalved(LayerDto layer, RouteDto[] pairs) =>
		[
			..Report(layer).Routes
				.Where(static status => status.IsActive)
				.GroupBy(static status => status.Route, ReferenceEqualityComparer.Instance)
				.Where(group => group.Count() == 1 && pairs.Contains((RouteDto)group.Key!, ReferenceEqualityComparer.Instance))
				.Select(static group => (RouteDto)group.Key!),
		];
	}
}
