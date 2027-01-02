using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A zone on the bar of its axis.</summary>
/// <param name="Id">That of the zone in its route, or of the state.</param>
/// <param name="Number">The one it has in the list.</param>
/// <param name="Name">What the list calls it.</param>
public sealed record BarZone(string Id, string Number, string Name, double Min, double Max)
{
	/// <summary>It has only its outline then.</summary>
	public bool DoesNothing { get; init; }

	/// <summary>Whether the upper edge belongs to it.</summary>
	public bool HasEnd { get; init; } = true;

	/// <summary>A state that is true outside of its edges.</summary>
	public bool IsInverted { get; init; }

	/// <summary>It only counts when the axis comes in from there. Null for both sides.</summary>
	public ComesFrom? From { get; init; }

	public bool IsInside(double value) => value >= Min && (HasEnd ? value <= Max : value < Max);
}

/// <summary>What a zone has on the bar in place of its number.</summary>
/// <param name="Colors">From its lower edge to the upper one. Empty if it has none.</param>
/// <param name="Text">In place of colors, if there is room for it.</param>
public readonly record struct ZoneFill(ImmutableArray<string?> Colors, string? Text);

/// <summary>New edges of a zone.</summary>
public readonly record struct ZoneEdges(string Id, double Min, double Max);

/// <summary>Which zones on a bar are selected: none, one, or all from one to another as they lie on the axis.</summary>
public sealed class ZoneChoice
{
	// Where the selection started, and the end that Shift moves.
	private string? _Anchor;

	public ImmutableArray<string> Ids { get; private set; } = [];

	/// <summary>The one that was selected last.</summary>
	public string? Head { get; private set; }

	public bool IsSeveral => Ids.Length > 1;
	public bool Has(string id) => Ids.Contains(id);

	public void Clear() => (Ids, _Anchor, Head) = ([], null, null);

	/// <param name="zones">All of them, in any order.</param>
	/// <param name="id">The one that was clicked.</param>
	/// <param name="extends">Selects everything up to it.</param>
	public void Select(IReadOnlyCollection<BarZone> zones, string id, bool extends = false)
	{
		var order = Order(zones);
		if (!extends || _Anchor is null || order.IndexOf(_Anchor) is var from && from < 0)
		{
			(Ids, _Anchor, Head) = ([id], id, id);
			return;
		}

		var to = order.IndexOf(id);
		(Ids, Head) = ([..order.Skip(Math.Min(from, to)).Take(Math.Abs(to - from) + 1)], id);
	}

	public void SelectAll(IReadOnlyCollection<BarZone> zones)
	{
		var order = Order(zones);
		if (!order.IsEmpty)
		{
			(Ids, _Anchor, Head) = (order, order[0], order[^1]);
		}
	}

	/// <summary>Goes to the next zone along the axis.</summary>
	/// <returns>False if there is no zone.</returns>
	public bool Step(IReadOnlyCollection<BarZone> zones, int by, bool extends)
	{
		var order = Order(zones);
		if (order.IsEmpty)
		{
			return false;
		}

		var at = Head is null ? -1 : order.IndexOf(Head);
		Select(zones, order[at < 0 ? by > 0 ? 0 : order.Length - 1 : Math.Clamp(at + by, 0, order.Length - 1)], extends);
		return true;
	}

	/// <summary>Zones can go away, for example with undo.</summary>
	public void Keep(IReadOnlyCollection<BarZone> zones)
	{
		if (Ids.All(id => zones.Any(zone => zone.Id == id)))
		{
			return;
		}

		ImmutableArray<string> left = [..Ids.Where(id => zones.Any(zone => zone.Id == id))];
		(Ids, _Anchor, Head) = left.IsEmpty ? ([], null, null) : (left, left[0], left[^1]);
	}

	/// <summary>From the low end of the axis to the high one.</summary>
	public static ImmutableArray<string> Order(IEnumerable<BarZone> zones) => [..Sort(zones).Select(static zone => zone.Id)];

	internal static IEnumerable<BarZone> Sort(IEnumerable<BarZone> zones) => zones.OrderBy(static zone => zone.Min).ThenBy(static zone => zone.Max);
}

/// <summary>Where the zones of an axis go.</summary>
public static class AxisZoneEdits
{
	public const int Most = 32;

	// How near to the edge of another zone a moved one holds on to it, as a share of the axis.
	private const double Near = 0.012;

	/// <summary>
	/// Makes zones equally wide, without gaps between them. Several selected ones share what lies between their first and
	/// their last edge. Otherwise all of them share the whole axis.
	/// </summary>
	/// <returns>Only those that change. None if there are fewer whole numbers than zones.</returns>
	public static ImmutableArray<ZoneEdges> Equal(IReadOnlyCollection<BarZone> zones, ZoneChoice choice, ZoneStrip strip)
	{
		List<BarZone> some = [..ZoneChoice.Sort(choice.IsSeveral ? zones.Where(zone => choice.Has(zone.Id)) : zones)];
		if (some.Count == 0)
		{
			return [];
		}

		var (from, to) = choice.IsSeveral ? (some.Min(static zone => zone.Min), some.Max(static zone => zone.Max)) : (strip.Lowest, strip.Highest);
		if (strip.IsWhole && to - from < some.Count)
		{
			return [];
		}

		return
		[
			..some.Select((zone, index) => (Old: zone, New: new ZoneEdges(zone.Id, Edge(index), Edge(index + 1))))
				.Where(static zone => (zone.Old.Min, zone.Old.Max) != (zone.New.Min, zone.New.Max)).Select(static zone => zone.New),
		];

		// The first ones get one more if whole numbers don't come out even.
		double Edge(int index) => index == some.Count ? to : strip.IsWhole ? WholeEdge(from, to, index, some.Count) : strip.Round(from + (to - from) * index / some.Count, isFine: true);
	}

	/// <summary>Where a part of whole numbers starts, if they are shared out. The first parts get one more if they don't come out even.</summary>
	private static double WholeEdge(double from, double to, int index, int count)
	{
		var numbers = to - from;
		return from + index * Math.Floor(numbers / count) + Math.Min(index, numbers % count);
	}

	/// <summary>Moves zones by the same distance. They keep their widths and stop at the ends of the axis.</summary>
	/// <param name="zones">As they were when the drag began.</param>
	/// <param name="moved">Those that are moved.</param>
	/// <param name="by">How far the pointer is.</param>
	/// <param name="strip">The range of the axis.</param>
	/// <param name="isFine">Finer steps, and no holding on to the edges of other zones.</param>
	public static ImmutableArray<ZoneEdges> Move(IReadOnlyCollection<BarZone> zones, IReadOnlyCollection<string> moved, double by, ZoneStrip strip, bool isFine)
	{
		List<BarZone> some = [..zones.Where(zone => moved.Contains(zone.Id))];
		if (some.Count == 0)
		{
			return [];
		}

		var (from, to) = (some.Min(static zone => zone.Min), some.Max(static zone => zone.Max));
		by = strip.Round(by, isFine);
		if (!isFine && !strip.IsWhole)
		{
			var nearest = Near * (strip.Highest - strip.Lowest);
			foreach (var other in zones.Where(zone => !moved.Contains(zone.Id)).SelectMany(static zone => new[] { zone.Min, zone.Max }).ToList())
			{
				foreach (var own in new[] { from, to })
				{
					if (Math.Abs(own + by - other) is var distance && distance < nearest)
					{
						(nearest, by) = (distance, other - own);
					}
				}
			}
		}

		// One that is wider than the axis stays where it is.
		by = strip.Lowest - from <= strip.Highest - to ? Math.Clamp(by, strip.Lowest - from, strip.Highest - to) : 0.0;
		return [..some.Select(zone => new ZoneEdges(zone.Id, Round(zone.Min + by, 4), Round(zone.Max + by, 4)))];
	}

	/// <summary>
	/// Where new zones go: they share the widest free part of the axis. If nothing is free, the widest zone is divided, and keeps
	/// the first part.
	/// </summary>
	/// <param name="zones">Their edges, and whether one should only make room if no other one can.</param>
	/// <param name="count">How many new ones.</param>
	/// <param name="strip">The range of the axis.</param>
	/// <returns>The zones that make room, with their new upper edges. Then the new ones: fewer than wanted if each whole number has its zone.</returns>
	internal static (ImmutableArray<(int Zone, double End)> Divided, ImmutableArray<(double Min, double Max)> Added) Share(IReadOnlyList<(double Min, double Max, bool IsHeld)> zones, int count, ZoneStrip strip)
	{
		if (strip.IsWhole)
		{
			return ShareNumbers(zones, count, strip);
		}

		var (from, to, end) = (strip.Lowest, strip.Lowest, strip.Lowest);
		foreach (var (min, max, _) in zones.Append((strip.Highest, strip.Highest, false)).OrderBy(static zone => zone.Item1))
		{
			if (Math.Min(min, strip.Highest) - end > to - from)
			{
				(from, to) = (end, Math.Min(min, strip.Highest));
			}

			end = Math.Max(end, max);
		}

		// One step of the fields for the edges. Nobody could see a zone in less.
		var least = strip.Least;
		if (to - from >= least)
		{
			var edges = Edges(from, to, count, strip);
			return ([], [..Enumerable.Range(0, count).Select(index => (edges[index], edges[index + 1]))]);
		}

		var widest = Enumerable.Range(0, zones.Count).OrderBy(index => zones[index].IsHeld || zones[index].Max - zones[index].Min < 2.0 * least)
			.ThenByDescending(index => zones[index].Max - zones[index].Min).First();
		var parts = Edges(zones[widest].Min, zones[widest].Max, count + 1, strip);
		return ([(widest, parts[1])], [..Enumerable.Range(1, count).Select(index => (parts[index], parts[index + 1]))]);
	}

	/// <summary>The same for whole numbers. Where one part has too few of them, the next widest one helps out.</summary>
	private static (ImmutableArray<(int Zone, double End)> Divided, ImmutableArray<(double Min, double Max)> Added) ShareNumbers(IReadOnlyList<(double Min, double Max, bool IsHeld)> zones, int count, ZoneStrip strip)
	{
		var ends = zones.Select(static zone => zone.Max).ToArray();
		var added = new List<(double Min, double Max)>();
		while (added.Count < count)
		{
			// Each free part, and then each zone without its first number.
			var free = Gaps([..zones.Select((zone, index) => (zone.Min, ends[index])), ..added]).OrderByDescending(static gap => gap.Max - gap.Min).ToList();
			var left = count - added.Count;
			if (free.Count > 0)
			{
				Fill(free[0].Min, free[0].Max, (int)Math.Min(left, free[0].Max - free[0].Min));
				continue;
			}

			var widest = Enumerable.Range(0, zones.Count).Where(index => ends[index] - zones[index].Min >= 2.0).OrderBy(index => zones[index].IsHeld).ThenByDescending(index => ends[index] - zones[index].Min)
				.Select(static index => (int?)index).FirstOrDefault();
			if (widest is not { } zone)
			{
				break;
			}

			var (min, max) = (zones[zone].Min, ends[zone]);
			var parts = (int)Math.Min(left + 1, max - min);
			ends[zone] = WholeEdge(min, max, 1, parts);
			Fill(ends[zone], max, parts - 1);
		}

		return ([..Enumerable.Range(0, zones.Count).Where(index => ends[index] != zones[index].Max).Select(index => (index, ends[index]))], [..added.Order()]);

		void Fill(double from, double to, int parts)
		{
			for (var index = 0; index < parts; index++)
			{
				added.Add((WholeEdge(from, to, index, parts), WholeEdge(from, to, index + 1, parts)));
			}
		}

		IEnumerable<(double Min, double Max)> Gaps(IEnumerable<(double Min, double Max)> taken)
		{
			var end = strip.Lowest;
			foreach (var (min, max) in taken.Append((strip.Highest, strip.Highest)).Order())
			{
				if (min > end)
				{
					yield return (end, min);
				}

				end = Math.Max(end, max);
			}
		}
	}

	internal static double[] Edges(double from, double to, int count, ZoneStrip strip)
	{
		var edges = new double[count + 1];
		(edges[0], edges[count]) = (from, to);
		for (var index = 1; index < count; index++)
		{
			if (strip.IsWhole)
			{
				edges[index] = WholeEdge(from, to, index, count);
				continue;
			}

			var exact = from + (to - from) * index / count;
			// A half is easier to read with two digits.
			var rounded = strip.Round(exact, isFine: count != 2);
			edges[index] = rounded > edges[index - 1] && rounded < to ? rounded : exact;
		}

		return edges;
	}

	// Adding zero turns -0 into 0.
	private static double Round(double value, int digits) => Math.Round(value, digits) + 0.0;

	/// <summary>Such as "0.2 to 0.5".</summary>
	public static string Text(double min, double max) => string.Create(CultureInfo.InvariantCulture, $"{min:0.###} to {max:0.###}").Replace('-', '−');
}
