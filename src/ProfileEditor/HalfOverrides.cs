using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A mode in which only one of the two outputs of a route still works. The profile can't run like that.</summary>
/// <param name="LayerId">The mode.</param>
/// <param name="RouteId">The fine axis or the absolute from relative.</param>
public readonly record struct HalfOverride(string LayerId, string RouteId);

/// <summary>
/// The two outputs of a fine axis, or of an absolute from relative, are worked out together, so a mode has to
/// replace both or none. The validator refuses a profile where one does (axis.half-override). This finds the
/// same before a change is made, so that a list of choices can say which of them would lead there.
/// </summary>
public static class HalfOverrides
{
	public static bool IsPair(RouteDto route) => route is FineAxisRouteDto || route is AbsoluteRelativeRouteDto relative && relative.Increase != relative.Decrease;

	/// <summary>All of a profile, in the order of its modes.</summary>
	public static ImmutableArray<HalfOverride> Of(ProfileDocument document)
	{
		if (!document.Routes.OrEmpty().Any(IsPair))
		{
			return [];
		}

		return
		[
			..document.Layers.OrEmpty().SelectMany(layer => LayerReport.For(document, layer).Routes
				.Where(static status => status.IsActive)
				.GroupBy(static status => status.Route.Id, ProfileIds.Comparer)
				.Where(static group => group.Count() == 1 && IsPair(group.First().Route))
				.Select(group => new HalfOverride(layer.Id, group.Key))),
		];
	}

	/// <summary>What a change would break that works now. Null if nothing, which is also the case if it was broken before.</summary>
	/// <param name="before">The profile as it is.</param>
	/// <param name="after">The profile with the change.</param>
	public static HalfOverride? Added(ProfileDocument before, ProfileDocument after)
	{
		var halved = Of(after);
		if (halved.IsEmpty)
		{
			return null;
		}

		var known = Of(before);
		foreach (var half in halved)
		{
			if (!known.Contains(half))
			{
				return half;
			}
		}

		return null;
	}
}
