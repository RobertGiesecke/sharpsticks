using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where the zones of a route are.</summary>
public static class ZoneEdits
{
	/// <summary>
	/// The zones and new ones without an output. They share the widest part of the axis that has none. Where all of it has one,
	/// the widest zone is divided. One that follows a state only makes room if no other one can, and then follows it no more:
	/// the state stays as it is.
	/// </summary>
	/// <param name="zones">Those that are there.</param>
	/// <param name="ids">For the new ones.</param>
	/// <param name="strip">The range that the route reads.</param>
	public static ImmutableArray<ZoneDto> Add(ImmutableArray<ZoneDto> zones, IReadOnlyList<string> ids, ZoneStrip strip)
	{
		var (divided, added) = AxisZoneEdits.Share([..zones.Select(static zone => (zone.Min, zone.Max, zone.State is not null))], ids.Count, strip);
		bool? includesEnd = null;
		foreach (var (zone, end) in divided)
		{
			includesEnd = zones[zone].IncludeMax;
			zones = zones.SetItem(zone, zones[zone] with { Max = end, IncludeMax = null, State = null });
		}

		return [..zones, ..added.Select((zone, index) => new ZoneDto { Id = ids[index], Min = zone.Min, Max = zone.Max, IncludeMax = index == added.Length - 1 ? includesEnd : null })];
	}
}
