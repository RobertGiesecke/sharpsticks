using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

/// <summary>Where the zones on one axis go when they are made equal, added or moved.</summary>
public sealed class AxisZoneEditsTests
{
	private static readonly ZoneStrip _Whole = new(-1.0, 1.0);
	private static readonly ZoneStrip _FromZero = new(0.0, 1.0);
	private static readonly ZoneStrip _RestsHigh = new(1.0, 0.0);

	private static ImmutableArray<BarZone> Zones(string text) =>
	[
		..text.Split(", ").Select(static (part, index) => part.Split(" to ") is [var min, var max]
			? new BarZone($"z{index}", $"{index + 1}", part, double.Parse(min, CultureInfo.InvariantCulture), double.Parse(max, CultureInfo.InvariantCulture))
			: throw new FormatException(part)),
	];

	private static string After(ImmutableArray<BarZone> zones, ImmutableArray<ZoneEdges> edges) => string.Join(", ", zones.Select(zone =>
		edges.FirstOrDefault(edge => edge.Id == zone.Id) is { Id: not null } edge ? Text(edge.Min, edge.Max) : Text(zone.Min, zone.Max)));

	private static string Text(double min, double max) => string.Create(CultureInfo.InvariantCulture, $"{min} to {max}");

	private static ZoneChoice Chosen(ImmutableArray<BarZone> zones, params int[] ends)
	{
		var choice = new ZoneChoice();
		foreach (var (index, end) in ends.Index())
		{
			choice.Select(zones, $"z{end}", extends: index > 0);
		}

		return choice;
	}

	[Theory]
	// With gaps, with overlaps, and in another order than on the axis.
	[InlineData("0 to 0.1, 0.5 to 0.6", "0 to 0.5, 0.5 to 1")]
	[InlineData("0 to 0.8, 0.2 to 0.9, 0.3 to 1, 0.9 to 1", "0 to 0.25, 0.25 to 0.5, 0.5 to 0.75, 0.75 to 1")]
	[InlineData("0.7 to 1, 0 to 0.1, 0.2 to 0.3", "0.667 to 1, 0 to 0.333, 0.333 to 0.667")]
	// A single one fills the axis.
	[InlineData("0.2 to 0.3", "0 to 1")]
	public void WithoutASelection_AllFillTheAxis(string before, string after)
	{
		var zones = Zones(before);
		Assert.Equal(after, After(zones, AxisZoneEdits.Equal(zones, new(), _FromZero)));
		// One selected zone is no selection of several.
		Assert.Equal(after, After(zones, AxisZoneEdits.Equal(zones, Chosen(zones, 0), _FromZero)));
	}

	[Theory]
	[InlineData("0 to 0.1, 0.1 to 0.2, 0.24 to 0.5, 0.5 to 0.7, 0.8 to 1", 1, 3, "0 to 0.1, 0.1 to 0.3, 0.3 to 0.5, 0.5 to 0.7, 0.8 to 1")]
	[InlineData("0 to 0.9, 0.1 to 0.2, 0.3 to 0.6, 0.9 to 1", 0, 2, "0 to 0.3, 0.3 to 0.6, 0.6 to 0.9, 0.9 to 1")]
	public void SelectedOnes_ShareWhatLiesBetweenTheirEdges(string before, int from, int to, string after)
	{
		var zones = Zones(before);
		Assert.Equal(after, After(zones, AxisZoneEdits.Equal(zones, Chosen(zones, from, to), _FromZero)));
		Assert.Equal(after, After(zones, AxisZoneEdits.Equal(zones, Chosen(zones, to, from), _FromZero)));
	}

	[Fact]
	public void AnyAxis_IsFilledFromEndToEnd()
	{
		var zones = Zones("0 to 0.1, 0.2 to 0.3, 0.4 to 0.5, 0.8 to 0.9");
		Assert.Equal("-1 to -0.5, -0.5 to 0, 0 to 0.5, 0.5 to 1", After(zones, AxisZoneEdits.Equal(zones, new(), _Whole)));
		Assert.Equal("0 to 0.25, 0.25 to 0.5, 0.5 to 0.75, 0.75 to 1", After(zones, AxisZoneEdits.Equal(zones, new(), _RestsHigh)));
		Assert.Empty(AxisZoneEdits.Equal(Zones("0 to 0.25, 0.25 to 0.5, 0.5 to 0.75, 0.75 to 1"), new(), _RestsHigh));
	}

	[Theory]
	[InlineData("0 to 0.1", 5, -1, "0.1 to 0.28, 0.28 to 0.46, 0.46 to 0.64, 0.64 to 0.82, 0.82 to 1")]
	[InlineData("0 to 0.1, 0.4 to 0.5", 2, -1, "0.5 to 0.75, 0.75 to 1")]
	// Nothing is free, so the widest one is divided.
	[InlineData("0 to 0.2, 0.2 to 0.8, 0.8 to 1", 2, 1, "0.4 to 0.6, 0.6 to 0.8")]
	public void NewOnes_ShareTheWidestFreePart(string before, int count, int divided, string added)
	{
		var (makesRoom, zones) = AxisZoneEdits.Share([..Zones(before).Select(static zone => (zone.Min, zone.Max, false))], count, _FromZero);
		Assert.Equal((divided, added), (makesRoom is [var (at, _)] ? at : -1, string.Join(", ", zones.Select(static zone => Text(Math.Round(zone.Min, 6), Math.Round(zone.Max, 6))))));
	}

	[Theory]
	[InlineData(0.1, "0 to 0.1, 0.4 to 0.6, 0.9 to 1")]
	// It stops at the ends of the axis and keeps its width.
	[InlineData(-0.9, "0 to 0.1, 0 to 0.2, 0.9 to 1")]
	[InlineData(0.9, "0 to 0.1, 0.8 to 1, 0.9 to 1")]
	// Near to the edge of another one, it holds on to that.
	[InlineData(-0.19, "0 to 0.1, 0.1 to 0.3, 0.9 to 1")]
	[InlineData(0.41, "0 to 0.1, 0.7 to 0.9, 0.9 to 1")]
	public void AMovedZone_KeepsItsWidth(double by, string after)
	{
		var zones = Zones("0 to 0.1, 0.3 to 0.5, 0.9 to 1");
		Assert.Equal(after, After(zones, AxisZoneEdits.Move(zones, ["z1"], by, _FromZero, isFine: false)));
	}

	[Fact]
	public void FineSteps_HoldOnToNothing_AndSeveralMoveTogether()
	{
		var zones = Zones("0 to 0.1, 0.3 to 0.5, 0.6 to 0.7");
		Assert.Equal("0 to 0.1, 0.105 to 0.305, 0.6 to 0.7", After(zones, AxisZoneEdits.Move(zones, ["z1"], -0.195, _FromZero, isFine: true)));
		Assert.Equal("0 to 0.1, 0.6 to 0.8, 0.9 to 1", After(zones, AxisZoneEdits.Move(zones, ["z1", "z2"], 0.7, _FromZero, isFine: false)));
	}

	[Fact]
	public void TheSelection_FollowsTheAxis_AndNotTheList()
	{
		var zones = Zones("0.5 to 0.6, 0 to 0.1, 0.8 to 1, 0.2 to 0.3");
		var choice = Chosen(zones, 1, 0);
		Assert.Equal(["z1", "z3", "z0"], choice.Ids);
		// Shift again begins at the same place.
		choice.Select(zones, "z3", extends: true);
		Assert.Equal(["z1", "z3"], choice.Ids);

		choice.Step(zones, 1, extends: false);
		Assert.Equal(["z0"], choice.Ids);
		choice.Step(zones, 1, extends: true);
		choice.Step(zones, 1, extends: true);
		Assert.Equal(["z0", "z2"], choice.Ids);

		choice.Keep([..zones.Take(2)]);
		Assert.Equal(["z0"], choice.Ids);
		choice.Keep([]);
		Assert.Empty(choice.Ids);
		choice.Step(zones, -1, extends: false);
		Assert.Equal(["z2"], choice.Ids);
	}
}
