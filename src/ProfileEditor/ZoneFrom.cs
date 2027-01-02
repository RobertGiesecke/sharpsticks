using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;
using Setting = SharpSticks.Profiles.BuiltInSources.Settings;

namespace SharpSticks.ProfileEditor;

/// <summary>The side of a zone that is a state, by the word that its settings have for it.</summary>
public sealed record StateFromField() : SettingField(ZoneFrom.Label)
{
	public override string? Say(JsonNode? value) => value switch
	{
		null => ZoneFrom.Text(ZoneFrom.Of(null)),
		JsonValue known when known.TryGetValue<string>(out var side) => ZoneFrom.Choices.FirstOrDefault(choice => choice.Value == side).Text,
		_ => null,
	};
}

/// <summary>From which side an axis has to come into a zone, as the page says it.</summary>
public static class ZoneFrom
{
	public const string Label = "Counts from";
	private const string Both = "both";

	public static readonly ImmutableArray<(string Value, string Text)> Choices = [(Both, "both sides"), (Setting.Below, "below only"), (Setting.Above, "above only")];

	/// <summary>Of a zone of a route.</summary>
	public static readonly ItemField<ZoneDto> Field = new(Label, static (_, zone) => Text(Of(zone.From)));

	/// <summary>Of a zone that is a state.</summary>
	public static readonly StateFromField StateField = new();

	public static string Of(ComesFrom? from) => from switch { ComesFrom.Below => Setting.Below, ComesFrom.Above => Setting.Above, _ => Both };
	public static ComesFrom? Read(string? value) => value switch { Setting.Below => ComesFrom.Below, Setting.Above => ComesFrom.Above, _ => null };

	public static string Text(string value) => Choices.First(choice => choice.Value == value).Text;

	public static string Tip(ComesFrom? from) => from switch
	{
		ComesFrom.Below => "Only when it comes from below: an axis that comes down into the zone does nothing.",
		ComesFrom.Above => "Only when it comes from above: an axis that comes up into the zone does nothing.",
		_ => "From which side the axis has to come into the zone for it to count.",
	};

	/// <summary>Where the axis of a state has to be for the state to be true, or with a side and inverted, for it not to be: "inside the zone and came in from above."</summary>
	public static string Inside(ComputedSourceDto zone) => BuiltInSources.EntryOf(zone) switch
	{
		ComesFrom.Below => "inside the zone and came in from below.",
		ComesFrom.Above => "inside the zone and came in from above.",
		_ => zone.Inverted == true ? "outside the zone." : "inside the zone.",
	};

	/// <summary>A zone at the end of its axis that only counts from there never counts, because there is nothing that the axis could come from.</summary>
	/// <param name="from">Its side.</param>
	/// <param name="hasEnd">Whether the upper edge belongs to it. Otherwise the axis can come from the very end.</param>
	/// <param name="strip">How far the axis goes, in the numbers that the edges are in.</param>
	/// <returns>Null if the axis can come in from that side.</returns>
	public static string? Never(ComesFrom? from, double min, double max, bool hasEnd, bool isInverted, ZoneStrip strip)
	{
		var end = from switch
		{
			ComesFrom.Above when max >= strip.Highest && hasEnd => $"above {DetailsText.Short(strip.Highest)}",
			ComesFrom.Below when min <= strip.Lowest => $"below {DetailsText.Short(strip.Lowest)}",
			_ => null,
		};
		return end is null ? null : $"{(isInverted ? "Always" : "Never")} true: the axis can\u2019t come from {end}.";
	}

	/// <summary>The same side of an axis that is read the other way round.</summary>
	public static ComesFrom? Turned(ComesFrom? from) => from switch { ComesFrom.Below => ComesFrom.Above, ComesFrom.Above => ComesFrom.Below, _ => null };

	public static ComputedSourceDto With(ComputedSourceDto zone, ComesFrom? from) => States.With(zone, Setting.From, from is null ? null : JsonValue.Create(Of(from)));
}
