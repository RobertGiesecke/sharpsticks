namespace SharpSticks.Profiles;

// Routes that replace single inherited ones, and blocks.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		/// <summary>Every id that a route replaces or a layer blocks. Only these routes need their id in the runtime.</summary>
		private readonly HashSet<string> _NamedRoutes = new(
			profile.Document.Routes.OrEmpty().SelectMany(static route => route.Replaces.OrEmpty())
				.Concat(profile.Document.Layers.OrEmpty().SelectMany(static layer => layer.Blocks.OrEmpty())
					.Select(static block => block.Route)
					.OfType<string>()),
			ProfileIds.Comparer);

		private IEnumerable<IConfigurableRoute> InLayer(RouteDto route, ImmutableArray<IConfigurableRoute> routes)
		{
			var isMain = ProfileIds.IsMain(route.Layer);
			ImmutableArray<RouteReference>? replaces = route.Replaces is null
				? null
				: [..route.Replaces.OrEmpty().SelectMany(References)];
			for (var index = 0; index < routes.Length; index++)
			{
				// Each zone is a route of its own in the runtime, and can be named alone.
				var id = route is ZonesRouteDto zones ? zones.Zones[index].Id : route.Id;
				var isNamed = _NamedRoutes.Contains(route.Id) || _NamedRoutes.Contains(id);
				yield return isMain && !isNamed
					? routes[index]
					: routes[index].In(isMain ? LayerDto.MainId : route.Layer) with { Id = isNamed ? id : null, Replaces = replaces };
			}
		}

		private IEnumerable<RouteReference> References(string id) =>
			_Document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is ZonesRouteDto zones
				? zones.Zones.OrEmpty().Select(static zone => (RouteReference)zone.Id)
				: [id];

		private IEnumerable<LayerBlock> ToBlocks(BlockDto block)
		{
			var output = block.Output switch
			{
				BlockedAxisBehavior.Keep => BlockedAxisOutput.Keep,
				BlockedAxisBehavior.Min => BlockedAxisOutput.Min,
				BlockedAxisBehavior.Max => BlockedAxisOutput.Max,
				BlockedAxisBehavior.Value => BlockedAxisOutput.At(block.Value!.Value),
				_ => BlockedAxisOutput.Center,
			};
			return block switch
			{
				{ Route: { } route } => References(route).Select(reference => LayerBlock.Of(reference, output)),
				// Only names the input: how it is read makes no difference, so there is nothing to choose either.
				{ Axis: { } axis } => [LayerBlock.Input(Source(axis, hasRouteSettings: false), output)],
				{ Button: { } button } => [LayerBlock.Input(Source(button))],
				_ => throw Unknown(block),
			};
		}
	}
}
