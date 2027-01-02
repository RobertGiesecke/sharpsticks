using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using Setting = SharpSticks.Profiles.BuiltInSources.Settings;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Zones of routes that are states too (<see cref="ZoneDto.State"/>). The state has the edges, because it belongs to the
/// whole profile and a route only to a mode. The zone keeps its own as well, so nothing but the editor has to know about it.
/// </summary>
public static class ZoneLinks
{
	/// <summary>The state that a zone follows. Null if it follows none, or one that isn't there anymore.</summary>
	public static StateEntry? Of(ProfileDocument document, ZoneDto zone) =>
		zone.State is { } id && Find(document, id) is not null ? States.All(document).FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Id, id)) : null;

	/// <summary>How many zones of a route are states.</summary>
	public static int Count(ProfileDocument document, ZonesRouteDto route) => route.Zones.OrEmpty().Count(zone => Find(document, zone.State) is not null);

	/// <summary>The routes with a zone that follows the state, in all modes. They have no other end: which axis they read is what the state says too.</summary>
	public static List<ControlUse> Routes(Workspace work, string stateId)
	{
		var text = new RouteText(work.Document);
		var ofState = Find(work.Document, stateId) is { } state && Edges(state) is var (from, to) ? RouteRowsBuilder.Edges(from, to) : null;
		return
		[
			..work.Layers.SelectMany(layer => work.Document.Routes.OrEmpty().OfType<ZonesRouteDto>()
				.Where(route => ProfileIds.Comparer.Equals(route.Layer, layer.Id) && route.Zones.OrEmpty().Any(IsLinked))
				.Select(route => new ControlUse(route.Id, $"{RouteRowsBuilder.ModeName(layer)}: {text.Line(route).Input.Name}", new() { Profile = work.ProfileId, Mode = layer.Id, Route = route.Id })
				{
					Route = route,
					Detail = Here(route.Zones.First(IsLinked)),
				})),
		];

		bool IsLinked(ZoneDto zone) => ProfileIds.Comparer.Equals(zone.State, stateId);

		// A route with another range has other numbers for the same place.
		string? Here(ZoneDto zone) => RouteRowsBuilder.Edges(zone.Min, zone.Max) is var ofRoute && ofRoute != ofState ? ofRoute : null;
	}

	/// <summary>What a state says that nothing has as its input. Zones that follow it are no such use, but not nothing either.</summary>
	public static string NotUsed(ProfileDocument document, string stateId) =>
		Linked(document).Any(entry => ProfileIds.Comparer.Equals(entry.Zone.State, stateId)) ? "No route has it as its input." : ControlUses.NotUsed;

	/// <summary>Makes the zone a state that is listed. One that is there already with the same edges on this axis is taken, whichever way round it is.</summary>
	public static ProfileDocument Link(ProfileDocument document, string routeId, string zoneId, CustomKinds? kinds)
	{
		if (document.Routes.OrEmpty().FirstOrDefault(route => route.Id == routeId) is not ZonesRouteDto route || route.Zones.OrEmpty().FirstOrDefault(zone => zone.Id == zoneId) is not { } zone
		    || States.OfRoute(document, route, zone, kinds) is not { } place)
		{
			return document;
		}

		if (Linked(document).Any(entry => entry.Zone.Id == zoneId && ProfileIds.Comparer.Equals(entry.Zone.State, zone.State)) && States.Find(document, zone.State!) is not null)
		{
			return States.SetListed(document, [zone.State!], true);
		}

		(document, var id) = States.FindZone(document, place with { Inverted = true }) is { } inverted && States.FindZone(document, place) is null
			? (document, inverted.Id)
			: States.CopyZone(document, place);
		return Change(States.SetListed(document, [id], true), (at, other) => at.Id == routeId && other.Id == zoneId ? other with { State = id } : other);
	}

	/// <summary>The profile without anything that follows a state. The zones keep their edges.</summary>
	public static ProfileDocument Unlink(ProfileDocument document, string stateId) =>
		Change(document, (_, zone) => ProfileIds.Comparer.Equals(zone.State, stateId) ? zone with { State = null } : zone);

	/// <summary>
	/// After any change of a profile: an edge that was moved in a state or in one of the zones that follow it moves in all of
	/// them. If both were moved, that of the state counts. A zone whose state is gone or on another axis now follows it no more.
	/// </summary>
	/// <returns>The same document if there is nothing to do.</returns>
	public static ProfileDocument Follow(ProfileDocument before, ProfileDocument after, CustomKinds? kinds)
	{
		if (!Linked(after).Any())
		{
			return after;
		}

		after = Change(after, (route, zone) => zone.State is null || IsOnAxis(after, route, zone.State) ? zone : zone with { State = null });

		var known = Linked(before).ToLookup(static entry => (entry.Route.Id, entry.Zone.Id));
		foreach (var id in Linked(after).Select(static entry => entry.Zone.State!).Distinct(ProfileIds.Comparer).ToList())
		{
			var state = Find(after, id)!;
			if (Edges(state) is null || Find(before, id) is not { } old || Edges(old) != Edges(state))
			{
				continue;
			}

			// Another range of the route moves the numbers of its zones, but no edge.
			var moved = Linked(after).FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Zone.State, id)
				&& known[(entry.Route.Id, entry.Zone.Id)].FirstOrDefault() is { Zone: { } was } then && ProfileIds.Comparer.Equals(was.State, id)
				&& (was.Min, was.Max) != (entry.Zone.Min, entry.Zone.Max)
				&& IsSameRange(RouteReading.Source(before, then.Route, kinds), RouteReading.Source(after, entry.Route, kinds)));
			if (moved.Zone is not null && Ranges(after, moved.Route, state, kinds) is var (ofRoute, ofState))
			{
				var (min, max) = Move((moved.Zone.Min, moved.Zone.Max), ofRoute, ofState);
				after = ComputedInputs.Change(after, id, current => States.With(States.With(current, Setting.Min, min), Setting.Max, max));
			}
		}

		return Change(after, (route, zone) =>
		{
			if (Find(after, zone.State) is not { } state || Edges(state) is not { } edges || Ranges(after, route, state, kinds) is not var (ofRoute, ofState)
			    // Not only the same after rounding: 0.12345 of a route from 0 to 1 stays what it is.
			    || Move((zone.Min, zone.Max), ofRoute, ofState) == edges)
			{
				return zone;
			}

			var (min, max) = Move(edges, ofState, ofRoute);
			return (zone.Min, zone.Max) == (min, max) ? zone : zone with { Min = min, Max = max };
		});
	}

	private static ComputedSourceDto? Find(ProfileDocument document, string? id) => States.Find(document, id) is { Type: BuiltInSources.AxisZone } state ? state : null;

	private static (double Min, double Max)? Edges(ComputedSourceDto state) =>
		States.Number(state, Setting.Min) is { } min && States.Number(state, Setting.Max) is { } max ? (min, max) : null;

	private static IEnumerable<(ZonesRouteDto Route, ZoneDto Zone)> Linked(ProfileDocument document) =>
		document.Routes.OrEmpty().OfType<ZonesRouteDto>().SelectMany(static route => route.Zones.OrEmpty().Where(static zone => zone.State is not null).Select(zone => (route, zone)));

	private static bool IsOnAxis(ProfileDocument document, ZonesRouteDto route, string stateId) =>
		Find(document, stateId) is { } state && BuiltInSources.AxisIn(state) is { } axis && Alone(axis) == Alone(route.Source);

	/// <summary>Whether both read the same axis or value, in whatever range.</summary>
	public static bool IsSameAxis(AxisSourceDto one, AxisSourceDto other) => Alone(one) == Alone(other);

	/// <summary>
	/// A zone that reads the axis like this, with its edges and its margin in that range. The same one if that is its own range. Null if it isn't on
	/// this axis, or if it has no exact place there: a deadzone makes one place of many.
	/// </summary>
	public static ComputedSourceDto? As(ProfileDocument document, ComputedSourceDto zone, AxisSourceDto axis, CustomKinds? kinds)
	{
		if (BuiltInSources.AxisIn(zone) is not { } own || !IsSameAxis(own, axis))
		{
			return null;
		}

		var (from, to) = (States.Reading(document, own, kinds), States.Reading(document, axis, kinds));
		return zone.Type == BuiltInSources.ValueZone || IsSameRange(from, to) ? zone
			: from is not DeviceAxisSourceDto { Deadzone: null or 0.0 } || to is not DeviceAxisSourceDto { Deadzone: null or 0.0 } || Edges(zone) is not { } edges ? null
			: States.With(ZoneFrom.With(Put(zone, Move(edges, from, to), States.Number(zone, Setting.Margin) * Width(to) / Width(from)), Side(BuiltInSources.EntryOf(zone), from, to)), Setting.Axis, States.Node(axis));
	}

	/// <summary>The axis of a zone in the range that it has now, as the list of inputs shows it. If the zone has no exact place there, in its own.</summary>
	public static AxisSourceDto? AxisNow(ProfileDocument document, ComputedSourceDto zone, CustomKinds? kinds) =>
		BuiltInSources.AxisIn(zone) is not { } own ? null : Alone(own) is { } plain && As(document, zone, plain, kinds) is not null ? plain : own;

	/// <summary>The opposite: a zone in its own range again. What wasn't changed stays exactly as it was.</summary>
	/// <param name="before">As the profile has it.</param>
	/// <param name="shown">The same from <see cref="As"/>.</param>
	/// <param name="changed">What became of that.</param>
	public static ComputedSourceDto Back(ProfileDocument document, ComputedSourceDto before, ComputedSourceDto shown, ComputedSourceDto changed, AxisSourceDto axis, CustomKinds? kinds)
	{
		var (own, here) = (States.Reading(document, BuiltInSources.AxisIn(before)!, kinds), States.Reading(document, axis, kinds));
		if (Edges(before) is not { } edges || Edges(shown) is not { } was || Edges(changed) is not { } now)
		{
			return before;
		}

		var (old, next) = (Move(was, here, own), Move(now, here, own));
		var side = BuiltInSources.EntryOf(changed);
		before = side == BuiltInSources.EntryOf(shown) ? before : ZoneFrom.With(before, Side(side, here, own));
		return Put(before, (next.Min == old.Min ? edges.Min : next.Min, next.Max == old.Max ? edges.Max : next.Max),
			States.Number(changed, Setting.Margin) is var margin && margin == States.Number(shown, Setting.Margin) ? States.Number(before, Setting.Margin) : margin * Width(own) / Width(here));
	}

	/// <summary>How much of the numbers of its own range a zone has in this one: half of them if the axis goes from 0 to 1 here, and from -1 to 1 there.</summary>
	public static double Share(ProfileDocument document, ComputedSourceDto zone, AxisSourceDto axis, CustomKinds? kinds) =>
		zone.Type == BuiltInSources.ValueZone || BuiltInSources.AxisIn(zone) is not { } own ? 1.0 : Width(States.Reading(document, axis, kinds)) / Width(States.Reading(document, own, kinds));

	/// <summary>A range the other way round has the other side.</summary>
	private static ComesFrom? Side(ComesFrom? side, AxisSourceDto from, AxisSourceDto to) =>
		(from as DeviceAxisSourceDto)?.Invert == true == ((to as DeviceAxisSourceDto)?.Invert == true) ? side : ZoneFrom.Turned(side);

	private static double Width(AxisSourceDto reading) => reading is DeviceAxisSourceDto { Mode: AxisMode.Unsigned } ? 1.0 : 2.0;

	private static ComputedSourceDto Put(ComputedSourceDto zone, (double Min, double Max) edges, double? margin) =>
		States.With(States.With(States.With(zone, Setting.Min, edges.Min), Setting.Max, edges.Max), Setting.Margin, margin is { } some ? System.Text.Json.Nodes.JsonValue.Create(Math.Round(some, 6)) : null);

	/// <summary>Only which axis it is, however it is read.</summary>
	private static AxisSourceDto? Alone(AxisSourceDto? source) => source switch
	{
		DeviceAxisSourceDto axis => new DeviceAxisSourceDto { Device = axis.Device, Axis = axis.Axis },
		ComputedAxisSourceDto computed => new ComputedAxisSourceDto { Source = computed.Source },
		_ => source,
	};

	/// <summary>The axis as the route reads it, and as the state does.</summary>
	private static (AxisSourceDto OfRoute, AxisSourceDto OfState)? Ranges(ProfileDocument document, ZonesRouteDto route, ComputedSourceDto state, CustomKinds? kinds) =>
		RouteReading.Source(document, route, kinds) is { } used && BuiltInSources.AxisIn(state) is { } axis ? (used, States.Reading(document, axis, kinds)) : null;

	private static bool IsSameRange(AxisSourceDto? one, AxisSourceDto? other) => one is DeviceAxisSourceDto first && other is DeviceAxisSourceDto second
		? (first.Mode == AxisMode.Unsigned, first.Invert == true, first.Deadzone ?? 0.0) == (second.Mode == AxisMode.Unsigned, second.Invert == true, second.Deadzone ?? 0.0)
		: one == other;

	private static (double Min, double Max) Move((double Min, double Max) edges, AxisSourceDto from, AxisSourceDto to)
	{
		if (IsSameRange(from, to))
		{
			return edges;
		}

		// A range the other way round swaps the two ends.
		var (one, other) = (MoveOne(edges.Min), MoveOne(edges.Max));
		return (Math.Min(one, other), Math.Max(one, other));

		double MoveOne(double position) => Math.Round(AxisMath.Normalize(DetailsInput.Raw(position, from), to), 4) + 0.0;
	}

	private static ProfileDocument Change(ProfileDocument document, Func<ZonesRouteDto, ZoneDto, ZoneDto> change)
	{
		var routes = document.Routes.OrEmpty();
		var changed = routes;
		for (var index = 0; index < routes.Length; index++)
		{
			if (routes[index] is ZonesRouteDto route && route.Zones.OrEmpty() is var zones
			    && zones.Select(zone => change(route, zone)).ToImmutableArray() is var next && !next.SequenceEqual(zones))
			{
				changed = changed.SetItem(index, route with { Zones = next });
			}
		}

		return changed == routes ? document : document with { Routes = changed };
	}
}
