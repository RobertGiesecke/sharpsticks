using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Where a new zone goes.</summary>
public sealed class ZoneEditsTests
{
	[Theory]
	[InlineData("", "-1 to 1")]
	[InlineData("0.5 to 1", "0.5 to 1, -1 to 0.5")]
	[InlineData("-0.2 to 0.1", "-0.2 to 0.1, 0.1 to 1")]
	[InlineData("0.5 to 1, -1 to 0.8", "0.5 to 1, -1 to -0.1, -0.1 to 0.8")]
	[InlineData("-1 to 1", "-1 to 0, 0 to 1")]
	// Inside another one, and past the end of the axis.
	[InlineData("-1 to 0.5, -0.5 to 0", "-1 to 0.5, -0.5 to 0, 0.5 to 1")]
	[InlineData("-3 to -2, 0.9 to 4", "-3 to -2, 0.9 to 4, -1 to 0.9")]
	// Less than a step is no free part.
	[InlineData("-1 to 0.005, 0.01 to 1", "-1 to -0.5, 0.01 to 1, -0.5 to 0.005")]
	public void ANewZone_FillsTheWidestFreePart_OrTakesHalfOfTheWidest(string before, string after) =>
		Assert.Equal(after, Text(ZoneEdits.Add(Zones(before), ["new"], new(-1.0, 1.0))));

	[Fact]
	public void AnAxisThatRestsAtAnEnd_StartsAtZero() =>
		Assert.Equal("0.5 to 1, 0 to 0.5", Text(ZoneEdits.Add(Zones("0.5 to 1"), ["new"], new(1.0, 0.0))));

	/// <summary>Whoever leaves the upper end out does so in the half that has it.</summary>
	[Fact]
	public void TheUpperHalf_KeepsTheUpperEdge()
	{
		var zones = ZoneEdits.Add([new() { Id = "old", Min = -1, Max = 1, IncludeMax = false, Inverted = true }], ["new"], new(-1.0, 1.0));
		Assert.Equal([(null, true), (false, null)], zones.Select(static zone => (zone.IncludeMax, zone.Inverted)));
	}

	/// <summary>One that follows a state makes room only if no other one has room, and then the state stays as it is.</summary>
	[Theory]
	[InlineData("-1 to 0.6, 0.6 to 1", false, "-1 to 0.6 follows, 0.6 to 0.8, 0.8 to 1")]
	[InlineData("-1 to 0.6, 0.6 to 1", true, "-1 to -0.2, 0.6 to 1 follows, -0.2 to 0.6")]
	[InlineData("-1 to 0.99, 0.99 to 1", false, "-1 to -0.01, 0.99 to 1, -0.01 to 0.99")]
	public void AZoneWithAState_MakesRoomLast(string before, bool areAll, string after)
	{
		var zones = Zones(before);
		zones = [zones[0] with { State = "brake" }, areAll ? zones[1] with { State = "other" } : zones[1]];
		Assert.Equal(after, string.Join(", ", ZoneEdits.Add(zones, ["new"], new(-1.0, 1.0)).Select(static zone => Text([zone]) + (zone.State is null ? null : " follows"))));
	}

	private static ImmutableArray<ZoneDto> Zones(string text) =>
	[
		..text.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(static (part, index) => part.Split(" to ") is [var min, var max]
			? new ZoneDto { Id = $"z{index}", Min = double.Parse(min, CultureInfo.InvariantCulture), Max = double.Parse(max, CultureInfo.InvariantCulture) }
			: throw new FormatException(part)),
	];

	private static string Text(ImmutableArray<ZoneDto> zones) => string.Join(", ", zones.Select(static zone => string.Create(CultureInfo.InvariantCulture, $"{zone.Min} to {zone.Max}")));
}
