using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The settings of a smoothing, as the page and the comparison of versions call them.</summary>
public static class SmoothingFields
{
	/// <summary>In the lists of modifiers, and above the settings.</summary>
	public const string Name = "Smoothing";

	public const string Tip = "Softens what comes in over time, such as a hand that trembles, a worn sensor that jumps, or the number of a game that only comes now and then.";

	internal static readonly Smoothing Usual = new();

	public static readonly NumberField Spikes = new("Ignore spikes up to, ms", Usual.IgnoreSpikes.TotalMilliseconds);
	public static readonly NumberField Over = new("Smooth over, ms", Usual.Over.TotalMilliseconds);
	public static readonly ItemField<SmoothingDto> Follow = new("Follow fast moves", static (_, smoothing) => $"{DetailsText.Short((smoothing.FollowFastMoves ?? Usual.FollowFastMoves) * 100.0)}%");
	public static readonly NumberField Falling = new("Smooth when falling, ms", null) { Empty = "the same" };
	public static readonly NumberField FullTravel = new("Full travel takes, ms", null) { Empty = "no limit" };

	/// <summary>A setting and the start of the id of its field, as in <see cref="BlendFields.Find"/>.</summary>
	public static (SettingField Field, string Id)? Find(string setting) => setting switch
	{
		"ignoreSpikesMs" => (Spikes, "smooth-spikes"),
		"overMs" => (Over, "smooth-over"),
		"followFastMoves" => (Follow, "smooth-follow"),
		"fallingMs" => (Falling, "smooth-falling"),
		"fullTravelMs" => (FullTravel, "smooth-travel"),
		_ => null,
	};

	/// <summary>The settings in a few words, such as "over 80 ms, ignores spikes up to 20 ms".</summary>
	public static string Say(SmoothingDto? smoothing)
	{
		if (smoothing is null)
		{
			return "none";
		}

		var words = new List<string> { $"over {Ms(smoothing.OverMs ?? Usual.Over.TotalMilliseconds)}" };
		if (smoothing.IgnoreSpikesMs is > 0.0 and var spikes)
		{
			words.Add($"ignores spikes up to {Ms(spikes)}");
		}

		if (smoothing.FollowFastMoves is > 0.0 and var follow)
		{
			words.Add($"follows fast moves {DetailsText.Short(follow * 100.0)}%");
		}

		if (smoothing.FallingMs is { } falling)
		{
			words.Add($"falling {Ms(falling)}");
		}

		if (smoothing.FullTravelMs is > 0.0 and var travel)
		{
			words.Add($"full travel {Ms(travel)}");
		}

		return string.Join(", ", words);

		static string Ms(double value) => $"{DetailsText.Short(value)} ms";
	}
}

/// <summary>The smoothing of an axis that is made from a value, which is a single setting of that.</summary>
public sealed record SmoothingField(string Label) : SettingField(Label)
{
	public override string? Say(JsonNode? value) => SmoothingFields.Say(value is null ? null : BuiltInSources.ToSmoothing(value));
}
