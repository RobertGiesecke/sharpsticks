using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where the zones of a route are.</summary>
public static class ZoneEdits
{
	// One step of the fields for the edges. Nobody could see a zone in less.
	private const double Least = 0.01;

	/// <summary>
	/// The zones and a new one without an output. It fills the widest part of the axis that has none. Where all of it has one, the
	/// widest zone gives its upper half to the new one. One that follows a state only does so if no other one has room, and then
	/// follows it no more: the state stays as it is.
	/// </summary>
	/// <param name="zones">Those that are there.</param>
	/// <param name="id">For the new one.</param>
	/// <param name="strip">The range that the route reads.</param>
	public static ImmutableArray<ZoneDto> Add(ImmutableArray<ZoneDto> zones, string id, ZoneStrip strip)
	{
		var (from, to, end) = (strip.Lowest, strip.Lowest, strip.Lowest);
		foreach (var (min, max) in zones.Select(static zone => (zone.Min, zone.Max)).Append((strip.Highest, strip.Highest)).OrderBy(static zone => zone.Item1))
		{
			if (Math.Min(min, strip.Highest) - end > to - from)
			{
				(from, to) = (end, Math.Min(min, strip.Highest));
			}

			end = Math.Max(end, max);
		}

		if (to - from >= Least)
		{
			return zones.Add(new() { Id = id, Min = from, Max = to });
		}

		var widest = zones.OrderBy(static zone => zone.State is not null || zone.Max - zone.Min < 2.0 * Least).ThenByDescending(static zone => zone.Max - zone.Min).First();
		var middle = (widest.Min + widest.Max) / 2.0;
		var rounded = Math.Round(middle, 2) + 0.0;
		var half = rounded > widest.Min && rounded < widest.Max ? rounded : middle;
		return zones.Replace(widest, widest with { Max = half, IncludeMax = null, State = null }).Add(new() { Id = id, Min = half, Max = widest.Max, IncludeMax = widest.IncludeMax });
	}
}
