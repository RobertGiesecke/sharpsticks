using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Keeps what modes override and block right when a route goes away or a mode gets another parent. A route
/// that is left with nothing to override loses its list, so that its mode's own rule counts again. An empty
/// list would mean something else, "add it next to the inherited routes", and is only ever set on purpose.
/// </summary>
public static class OverrideReferences
{
	/// <summary>
	/// Removes a route. Modes below that override or block it do that to the routes it had hidden instead:
	/// otherwise those would work there again.
	/// </summary>
	public static ProfileDocument WithoutRoute(ProfileDocument document, string routeId)
	{
		var routes = document.Routes.OrEmpty();
		if (routes.FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, routeId)) is not { } gone)
		{
			return document;
		}

		var goneIds = Ids(gone).ToHashSet(ProfileIds.Comparer);
		ImmutableArray<string> instead =
		[
			..gone.Replaces.OrEmpty()
				.Concat(document.Layers.OrEmpty().FirstOrDefault(layer => ProfileIds.Comparer.Equals(layer.Id, gone.Layer)) is { } home
					? LayerReport.For(document, home).Routes
						.Where(status => status.HiddenBy.Any(reason => ReferenceEquals(reason.By, gone)))
						.Select(static status => status.Route.Id)
					: [])
				.Distinct(ProfileIds.Comparer),
		];
		return Change(document with { Routes = routes.Remove(gone, ReferenceEqualityComparer.Instance) },
			(id, _) => goneIds.Contains(id) ? instead : null);
	}

	/// <summary>Removes the routes of a mode, each as <see cref="WithoutRoute"/> does.</summary>
	public static ProfileDocument WithoutRoutesOf(ProfileDocument document, string layerId) => document.Routes.OrEmpty()
		.Where(route => ProfileIds.Comparer.Equals(route.Layer, layerId))
		.Aggregate(document, static (current, route) => WithoutRoute(current, route.Id));

	/// <summary>Takes out what modes override or block but no longer inherit, after a mode got another parent.</summary>
	public static ProfileDocument WithoutForeign(ProfileDocument document)
	{
		var homes = new Dictionary<string, string>(ProfileIds.Comparer);
		foreach (var route in document.Routes.OrEmpty())
		{
			foreach (var id in Ids(route))
			{
				homes[id] = route.Layer;
			}
		}

		var inherited = document.Layers.OrEmpty()
			.DistinctBy(static layer => layer.Id, ProfileIds.Comparer)
			.ToDictionary(
				static layer => layer.Id,
				layer => LayerReport.For(document, layer).Ancestry.Skip(1).Select(static parent => parent.Id).ToHashSet(ProfileIds.Comparer),
				ProfileIds.Comparer);

		// One that doesn't exist at all is left for the checks to report.
		return Change(document, (id, layerId) =>
			homes.TryGetValue(id, out var home) && inherited.TryGetValue(layerId, out var parents) && !parents.Contains(home) ? [] : null);
	}

	/// <summary>Says what the change did to overrides and blocks besides what the user asked for. Null if nothing.</summary>
	public static string? Describe(ProfileDocument before, ProfileDocument after)
	{
		var routesBefore = before.Routes.OrEmpty().ToLookup(static route => route.Id, ProfileIds.Comparer);
		var routes = after.Routes.OrEmpty().Count(route =>
			routesBefore[route.Id].FirstOrDefault() is { } old && !old.Replaces.OrEmpty().SequenceEqual(route.Replaces.OrEmpty()));
		var layersBefore = before.Layers.OrEmpty().ToLookup(static layer => layer.Id, ProfileIds.Comparer);
		var blocks = after.Layers.OrEmpty().Sum(layer => layersBefore[layer.Id].FirstOrDefault() is { } old
			? Math.Max(0, old.Blocks.OrEmpty().Length - layer.Blocks.OrEmpty().Length)
			: 0);
		string?[] parts =
		[
			routes == 0 ? null : $"Adjusted {Count(routes, "route")} that overrode something no longer inherited.",
			blocks == 0 ? null : $"Removed {Count(blocks, "block")} of something no longer inherited.",
		];
		return routes + blocks == 0 ? null : string.Join(' ', parts.OfType<string>());

		static string Count(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";
	}

	/// <param name="document">The profile.</param>
	/// <param name="instead">
	/// Gets the id of a route and the mode that names it. Returns the ids to name in its place, or null to keep it.
	/// </param>
	private static ProfileDocument Change(ProfileDocument document, Func<string, string, ImmutableArray<string>?> instead)
	{
		return document with
		{
			Routes = document.Routes is null
				? null
				:
				[
					..document.Routes.OrEmpty().Select(route => route.Replaces.OrEmpty().Any(id => instead(id, route.Layer) is not null)
						? route with { Replaces = Listed([..route.Replaces.OrEmpty().SelectMany(id => Of(id, route.Layer)).Distinct(ProfileIds.Comparer)]) }
						: route),
				],
			Layers = document.Layers is null
				? null
				:
				[
					..document.Layers.OrEmpty().Select(layer => layer.Blocks.OrEmpty().Any(block => block.Route is { } id && instead(id, layer.Id) is not null)
						? layer with
						{
							Blocks = Listed(
							[
								..layer.Blocks.OrEmpty()
									.SelectMany(block => block.Route is { } id && instead(id, layer.Id) is { } others
										? others.Select(other => block with { Route = other })
										: [block])
									.DistinctBy(static block => block.Route is { } route ? (object)ProfileIds.Normalize(route) : block),
							]),
						}
						: layer),
				],
		};

		ImmutableArray<string> Of(string id, string layerId) => instead(id, layerId) ?? [id];
	}

	private static IEnumerable<string> Ids(RouteDto route) =>
		route is ZonesRouteDto zones ? [route.Id, ..zones.Zones.OrEmpty().Select(static zone => zone.Id)] : [route.Id];

	private static ImmutableArray<T>? Listed<T>(ImmutableArray<T> items) => items.IsEmpty ? null : items;
}
