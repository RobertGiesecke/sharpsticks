using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The zones of a rule along an axis. Every such rule has some here: one that goes from one end of the axis to the other is a single zone that
/// fades, and is stored as it always was. Zones never lie over each other. Between them the next rule counts.
/// </summary>
internal static class RuleZones
{
	private const int MostOfRule = 16;

	public static int Most(ZoneStrip strip) => Math.Min(MostOfRule, strip.Most);

	/// <summary>The range that the axis is read in. Its low end is always on the left, as in the closed row. Of a value, the usual range and all zones.</summary>
	public static ZoneStrip Strip(Workspace work, OutputRuleDto rule) => ComputedInputs.NumberOf(work, rule.Along) is { } number
		? ZoneStrip.Of(number, rule.Zones.OrEmpty().Select(static zone => (zone.From, zone.To)))
		: Strip(work, rule.Along!);

	/// <summary>The same for a rule that has no zones yet.</summary>
	public static ZoneStrip Strip(Workspace work, AxisSourceDto along) => ComputedInputs.NumberOf(work, along) is { } number ? ZoneStrip.Of(number, []) : new(ExpressionText.Range(work, along).Low, 1.0);

	/// <summary>Where they are on the strip, which isn't what is stored for whole numbers: see <see cref="ZoneStrip.IsWhole"/>.</summary>
	public static ImmutableArray<OutputZoneDto> Of(OutputRuleDto rule, ZoneStrip strip) => rule.Zones is { } zones
		? [..zones.Select(zone => strip.Place(zone.From, zone.To) is var (from, to) ? zone with { From = from, To = to } : zone)]
		: rule.Value is { } value ? [new() { From = strip.Lowest, To = strip.Highest, Value = value, FadeTo = rule.HighEnd ?? value }] : [];

	/// <summary>The opposite of <see cref="Of"/>. A value has no ends, so a rule along one always has zones.</summary>
	public static OutputRuleDto Store(OutputRuleDto rule, ImmutableArray<OutputZoneDto> zones, ZoneStrip strip) =>
		strip.Number is null && zones is [{ FadeTo: { } to } only] && only.From <= strip.Lowest && only.To >= strip.Highest
			? rule with { Value = only.Value, HighEnd = to, Zones = null }
			: rule with { Value = null, HighEnd = null, Zones = [..zones.Select(zone => strip.Stored(zone.From, zone.To) is var (from, max) ? zone with { From = from, To = max } : zone)] };

	/// <summary>The rule along something else. To or from a value, its zones go to the same parts of the other range.</summary>
	public static OutputRuleDto Onto(OutputRuleDto rule, AxisSourceDto along, ZoneStrip before, ZoneStrip after)
	{
		if (before.Number is null && after.Number is null)
		{
			return rule with { Along = along };
		}

		var zones = Of(rule, before);
		ImmutableArray<OutputZoneDto> moved = [..zones.Select(zone => zone with { From = At(zone.From), To = At(zone.To) })];
		if (moved.Any(zone => zone.To - zone.From < after.Least))
		{
			// Too few numbers for the parts they had.
			moved = [..moved.Take(Most(after))];
			var edges = AxisZoneEdits.Edges(after.Lowest, after.Highest, moved.Length, after);
			moved = [..moved.Select((zone, index) => zone with { From = edges[index], To = edges[index + 1] })];
		}

		return Store(rule with { Along = along }, moved, after);

		double At(double value) => after.Round(after.Lowest + (value - before.Lowest) / (before.Highest - before.Lowest) * (after.Highest - after.Lowest), isFine: true);
	}

	/// <summary>Where the values of a zone are, below the path of the rule.</summary>
	public static string Path(OutputRuleDto rule, int zone, bool isFadeTo) => rule.Zones is null ? isFadeTo ? "highEnd" : "value"
		: string.Create(CultureInfo.InvariantCulture, $"zones[{zone}].{(isFadeTo ? "fadeTo" : "value")}");

	/// <summary>For the bar, which knows them by their place.</summary>
	public static ImmutableArray<BarZone> Bars(ImmutableArray<OutputZoneDto> zones) =>
	[
		..zones.Select((zone, index) => (index + 1).ToString(CultureInfo.InvariantCulture) is var number
			? new BarZone(index.ToString(CultureInfo.InvariantCulture), number, $"Zone {number}", zone.From, zone.To) { HasEnd = index == zones.Length - 1 || zones[index + 1].From > zone.To }
			: null!),
	];

	/// <summary>The zone that a position of the axis is in, or -1. An edge between two belongs to the upper one.</summary>
	public static int At(ImmutableArray<OutputZoneDto> zones, double value)
	{
		var index = zones.Length - 1;
		while (index >= 0 && value < zones[index].From)
		{
			index--;
		}

		return index >= 0 && value <= zones[index].To ? index : -1;
	}

	/// <summary>Somewhere on the axis the rule doesn't count.</summary>
	public static bool HasGap(ImmutableArray<OutputZoneDto> zones, ZoneStrip strip)
	{
		var end = strip.Lowest;
		foreach (var zone in zones)
		{
			if (zone.From > end)
			{
				return true;
			}

			end = zone.To;
		}

		return end < strip.Highest;
	}

	/// <summary>
	/// New edges for zones that lie side by side. The ones next to them make room, but never go away. Zones that are only moved keep their width.
	/// </summary>
	/// <param name="zones">As they were when the drag began.</param>
	/// <param name="edges">By the place of their zone.</param>
	/// <param name="strip">The range of the axis. That of a value can get longer.</param>
	public static ImmutableArray<OutputZoneDto> WithEdges(ImmutableArray<OutputZoneDto> zones, ImmutableArray<ZoneEdges> edges, ZoneStrip strip)
	{
		var least = strip.Least;
		List<(int Zone, double From, double To)> changed = [..edges.Select(static edge => (int.Parse(edge.Id, CultureInfo.InvariantCulture), edge.Min, edge.Max)).Where(edge => edge.Item1 < zones.Length).OrderBy(static edge => edge.Item1)];
		if (changed.Count == 0)
		{
			return zones;
		}

		var (first, last) = (changed[0].Zone, changed[^1].Zone);
		var (lowest, highest) = strip.Number is null ? (strip.Lowest, strip.Highest) : (double.NegativeInfinity, double.PositiveInfinity);
		var (low, high) = (first == 0 ? lowest : zones[first - 1].From + least, last == zones.Length - 1 ? highest : zones[last + 1].To - least);
		var isMoved = changed.TrueForAll(edge => Math.Abs(edge.To - edge.From - (zones[edge.Zone].To - zones[edge.Zone].From)) < 0.0001);
		var by = !isMoved ? 0.0 : changed[0].From < low ? low - changed[0].From : changed[^1].To > high ? high - changed[^1].To : 0.0;

		var made = zones.ToBuilder();
		foreach (var (index, from, to) in changed)
		{
			var zone = zones[index];
			var (start, end) = (Math.Clamp(from + by, low, high), Math.Clamp(to + by, low, high));
			if (end - start < least - 0.000001)
			{
				// The edge that is dragged stops before the other one.
				(start, end) = from != zone.From ? (end - least, end) : (start, start + least);
			}

			made[index] = zone with { From = Round(start), To = Round(end) };
		}

		if (first > 0 && made[first - 1].To > made[first].From)
		{
			made[first - 1] = made[first - 1] with { To = made[first].From };
		}

		if (last < zones.Length - 1 && made[last + 1].From < made[last].To)
		{
			made[last + 1] = made[last + 1] with { From = made[last].To };
		}

		return made.ToImmutable();
	}

	/// <summary>
	/// More zones divide the last one. If that fades, each part gets what it shows in its middle, so one fade becomes plain values. With fewer,
	/// the last one that stays takes the room.
	/// </summary>
	public static ImmutableArray<OutputZoneDto> WithCount(ImmutableArray<OutputZoneDto> zones, CustomSettingSchema shown, int count, ZoneStrip strip)
	{
		count = Math.Clamp(count, 1, Most(strip));
		if (zones.IsEmpty || count == zones.Length)
		{
			return zones;
		}

		var last = zones[^1];
		if (count < zones.Length)
		{
			return [..zones[..(count - 1)], zones[count - 1] with { To = last.To }];
		}

		var parts = count - zones.Length + 1;
		var edges = AxisZoneEdits.Edges(last.From, last.To, parts, strip);
		ImmutableArray<OutputZoneDto> made =
		[
			..zones[..^1],
			..Enumerable.Range(0, parts).Select(part => new OutputZoneDto
			{
				From = edges[part], To = edges[part + 1],
				Value = last.FadeTo is { } to ? AxisValues.Between(shown, last.Value, to, (part + 0.5) / parts) : last.Value.DeepClone(),
			}),
		];
		if ((last.To - last.From) / parts >= strip.Least)
		{
			return made;
		}

		// In too little room, all of them share what there is.
		var (from, to) = (last.To - zones[0].From) / count >= strip.Least ? (zones[0].From, last.To) : (strip.Lowest, strip.Highest);
		edges = AxisZoneEdits.Edges(from, to, count, strip);
		return [..made.Select((zone, index) => zone with { From = edges[index], To = edges[index + 1] })];
	}

	/// <summary>Changes a value of a zone. Within a fade, what doesn't follow an axis is there once, so it changes at both of its ends.</summary>
	/// <param name="isFadeTo">It is the one at the upper edge.</param>
	public static OutputZoneDto WithValue(OutputZoneDto zone, CustomSettingSchema shown, bool isFadeTo, System.Text.Json.Nodes.JsonNode value) => (isFadeTo, zone.FadeTo) switch
	{
		(true, _) => zone with { Value = AxisValues.WithStiffOf(shown, zone.Value, value), FadeTo = value },
		(false, { } to) => zone with { Value = value, FadeTo = AxisValues.WithStiffOf(shown, to, value) },
		_ => zone with { Value = value },
	};

	/// <param name="zones">See <see cref="Of"/>.</param>
	/// <param name="shown">What the values are like.</param>
	/// <param name="strip">The range of the axis.</param>
	/// <param name="at">Where it is on the strip.</param>
	/// <returns>Null where there is no zone.</returns>
	public static System.Text.Json.Nodes.JsonNode? ValueAt(ImmutableArray<OutputZoneDto> zones, CustomSettingSchema shown, ZoneStrip strip, double at)
	{
		if (At(zones, at) is not (>= 0 and var index))
		{
			return null;
		}

		var zone = zones[index];
		if (zone.FadeTo is not { } fadeTo)
		{
			return zone.Value;
		}

		// A single whole number has no way from one end to the other.
		var (from, to) = strip.Stored(zone.From, zone.To);
		return AxisValues.Between(shown, zone.Value, fadeTo, to > from ? Math.Clamp(((strip.IsWhole ? Math.Floor(at) : at) - from) / (to - from), 0.0, 1.0) : 0.0);
	}

	// Adding zero turns -0 into 0.
	private static double Round(double value) => Math.Round(value, 9) + 0.0;
}

/// <summary>The colors of zones, steps included. Until there is an answer, the last ones stay. Otherwise they would flicker while a value is changed.</summary>
internal sealed class ZoneColors
{
	private readonly Dictionary<int, ImmutableArray<string?>> _Known = [];

	/// <returns>One for a zone that doesn't fade. One for each number if they are whole.</returns>
	public ImmutableArray<string?> Of(Workspace work, CustomSchema schema, OutputZoneDto zone, int index, ZoneStrip strip)
	{
		var colors = Of(work, schema, zone, index);
		var numbers = (int)Math.Round(zone.To - zone.From);
		return !strip.IsWhole || zone.FadeTo is null || colors.IsEmpty ? colors
			: [..Enumerable.Range(0, numbers).Select(number => colors[numbers == 1 ? 0 : (int)Math.Round((colors.Length - 1.0) * number / (numbers - 1.0))])];
	}

	private ImmutableArray<string?> Of(Workspace work, CustomSchema schema, OutputZoneDto zone, int index)
	{
		ImmutableArray<string?>? colors = zone.FadeTo is { } to ? Looks.Along(work, schema, zone.Value, to)
			: Looks.Of(work, schema, CustomPreview.OfShown, schema.Shown!, zone.Value) is { IsKnown: true } look ? [look.Text]
			: null;
		return colors is { } known ? _Known[index] = known : _Known.GetValueOrDefault(index, []);
	}

	/// <summary>Parts of one color, each from 0 to 1 within the zone. With hard edges, because the device has steps. Where it has enough of them, none can be seen.</summary>
	public static IEnumerable<(string? Color, double From, double To)> Parts(ImmutableArray<string?> colors)
	{
		for (var from = 0; from < colors.Length;)
		{
			var to = from + 1;
			while (to < colors.Length && colors[to] == colors[from])
			{
				to++;
			}

			yield return (colors[from], (double)from / colors.Length, (double)to / colors.Length);
			from = to;
		}
	}
}
