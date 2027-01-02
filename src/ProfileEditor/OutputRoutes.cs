using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The routes that drive an output axis, to find out what they want of it and where it is.</summary>
internal sealed class OutputRoutes
{
	// Each with the name that the running profile has for this output, if the route has two.
	private readonly ImmutableArray<(string Id, string? Part)> _Routes;

	public OutputRoutes(Workspace work, AxisTargetDto target)
	{
		var spot = ControlsModel.Find(work, new RouteText(work.Document).Target(target));
		_Routes = spot is null ? [] : [..work.Document.Routes.OrEmpty().Select(route => (Route: route, Index: ControlsModel.OutputIndex(work, route, spot.Group, spot.Origin))).Where(static found => found.Index >= 0)
			.Select(static found => (found.Route.Id, PartOf(found.Route, found.Index)))];
		Ids = [.._Routes.Select(static route => route.Id)];
	}

	public ImmutableArray<string> Ids { get; }

	/// <summary>What one of two outputs of a route is called in the live values. Null for a route with one.</summary>
	/// <param name="route">The route.</param>
	/// <param name="index">Among those that it has, see <see cref="ControlsModel.OutputIndex"/>: a split axis can have only that of its upper half.</param>
	public static string? PartOf(RouteDto route, int index) => (route, index) switch
	{
		(FineAxisRouteDto, 0) => "coarse",
		(FineAxisRouteDto, 1) => "fine",
		(AbsoluteRelativeRouteDto, 0) => "increase",
		(AbsoluteRelativeRouteDto, 1) => "decrease",
		(SplitAxisRouteDto { Lower.Target: not null }, 0) => SplitAxisRouteDto.LowerPath,
		(SplitAxisRouteDto, 0 or 1) => SplitAxisRouteDto.UpperPath,
		_ => null,
	};

	/// <summary>What the route of the running mode wants, from -1 to 1. Null if none drives it, or if nothing is live.</summary>
	public double? Wanted(LiveValues values)
	{
		foreach (var (id, part) in _Routes)
		{
			if (values.Of(id) is { IsLive: true } sample && (part is null ? sample.Output : sample.Part(part) is { Active: true } of ? of.Output : null) is { } output)
			{
				return output;
			}
		}

		return null;
	}
}
