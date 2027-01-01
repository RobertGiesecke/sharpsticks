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
	public const int Most = 16;

	/// <summary>Nobody could see a zone in less.</summary>
	private const double Least = 0.01;

	/// <summary>The range that the axis is read in. Its low end is always on the left, as in the closed row.</summary>
	public static ZoneStrip Strip(Workspace work, AxisSourceDto along) => new(ExpressionText.Range(work, along).Low, 1.0);

	public static ImmutableArray<OutputZoneDto> Of(OutputRuleDto rule, double lowest) => rule.Zones
		?? (rule.Value is { } value ? [new() { From = lowest, To = 1.0, Value = value, FadeTo = rule.HighEnd ?? value }] : []);

	public static OutputRuleDto Store(OutputRuleDto rule, ImmutableArray<OutputZoneDto> zones, double lowest) => zones is [{ FadeTo: { } to } only] && only.From <= lowest && only.To >= 1.0
		? rule with { Value = only.Value, HighEnd = to, Zones = null }
		: rule with { Value = null, HighEnd = null, Zones = zones };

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
	public static bool HasGap(ImmutableArray<OutputZoneDto> zones, double lowest)
	{
		var end = lowest;
		foreach (var zone in zones)
		{
			if (zone.From > end)
			{
				return true;
			}

			end = zone.To;
		}

		return end < 1.0;
	}

	/// <summary>
	/// New edges for zones that lie side by side. The ones next to them make room, but never go away. Zones that are only moved keep their width.
	/// </summary>
	/// <param name="zones">As they were when the drag began.</param>
	/// <param name="edges">By the place of their zone.</param>
	/// <param name="lowest">Where the axis begins.</param>
	public static ImmutableArray<OutputZoneDto> WithEdges(ImmutableArray<OutputZoneDto> zones, ImmutableArray<ZoneEdges> edges, double lowest)
	{
		List<(int Zone, double From, double To)> changed = [..edges.Select(static edge => (int.Parse(edge.Id, CultureInfo.InvariantCulture), edge.Min, edge.Max)).Where(edge => edge.Item1 < zones.Length).OrderBy(static edge => edge.Item1)];
		if (changed.Count == 0)
		{
			return zones;
		}

		var (first, last) = (changed[0].Zone, changed[^1].Zone);
		var (low, high) = (first == 0 ? lowest : zones[first - 1].From + Least, last == zones.Length - 1 ? 1.0 : zones[last + 1].To - Least);
		var isMoved = changed.TrueForAll(edge => Math.Abs(edge.To - edge.From - (zones[edge.Zone].To - zones[edge.Zone].From)) < 0.0001);
		var by = !isMoved ? 0.0 : changed[0].From < low ? low - changed[0].From : changed[^1].To > high ? high - changed[^1].To : 0.0;

		var made = zones.ToBuilder();
		foreach (var (index, from, to) in changed)
		{
			var zone = zones[index];
			var (start, end) = (Math.Clamp(from + by, low, high), Math.Clamp(to + by, low, high));
			if (end - start < Least)
			{
				// The edge that is dragged stops before the other one.
				(start, end) = from != zone.From ? (end - Least, end) : (start, start + Least);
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
	public static ImmutableArray<OutputZoneDto> WithCount(ImmutableArray<OutputZoneDto> zones, CustomSettingSchema shown, int count)
	{
		count = Math.Clamp(count, 1, Most);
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
		ImmutableArray<OutputZoneDto> made =
		[
			..zones[..^1],
			..Enumerable.Range(0, parts).Select(part => new OutputZoneDto
			{
				From = Edge(last.From, last.To, part, parts), To = Edge(last.From, last.To, part + 1, parts),
				Value = last.FadeTo is { } to ? AxisValues.Between(shown, last.Value, to, (part + 0.5) / parts) : last.Value.DeepClone(),
			}),
		];
		// In too little room, all of them share what there is.
		return (last.To - last.From) / parts >= Least ? made : [..made.Select((zone, index) => zone with { From = Edge(zones[0].From, last.To, index, count), To = Edge(zones[0].From, last.To, index + 1, count) })];

		static double Edge(double from, double to, int index, int count) => index == 0 ? from : index == count ? to : Math.Round(from + (to - from) * index / count, 3) + 0.0;
	}

	/// <summary>Changes a value of a zone. Within a fade, what doesn't follow an axis is there once, so it changes at both of its ends.</summary>
	/// <param name="isFadeTo">It is the one at the upper edge.</param>
	public static OutputZoneDto WithValue(OutputZoneDto zone, CustomSettingSchema shown, bool isFadeTo, System.Text.Json.Nodes.JsonNode value) => (isFadeTo, zone.FadeTo) switch
	{
		(true, _) => zone with { Value = AxisValues.WithStiffOf(shown, zone.Value, value), FadeTo = value },
		(false, { } to) => zone with { Value = value, FadeTo = AxisValues.WithStiffOf(shown, to, value) },
		_ => zone with { Value = value },
	};

	/// <param name="at">From 0 to 1 over the whole axis.</param>
	/// <returns>Null where there is no zone.</returns>
	public static System.Text.Json.Nodes.JsonNode? ValueAt(ImmutableArray<OutputZoneDto> zones, CustomSettingSchema shown, double lowest, double at)
	{
		var value = lowest + at * (1.0 - lowest);
		return At(zones, value) is >= 0 and var index && zones[index] is var zone
			? zone.FadeTo is { } to ? AxisValues.Between(shown, zone.Value, to, (value - zone.From) / (zone.To - zone.From)) : zone.Value
			: null;
	}

	// Adding zero turns -0 into 0.
	private static double Round(double value) => Math.Round(value, 4) + 0.0;
}

/// <summary>The colors of zones, steps included. Until there is an answer, the last ones stay. Otherwise they would flicker while a value is changed.</summary>
internal sealed class ZoneColors
{
	private readonly Dictionary<int, ImmutableArray<string?>> _Known = [];

	/// <returns>One for a zone that doesn't fade.</returns>
	public ImmutableArray<string?> Of(Workspace work, CustomSchema schema, OutputZoneDto zone, int index)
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
