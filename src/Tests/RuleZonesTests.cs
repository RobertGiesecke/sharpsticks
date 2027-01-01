using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Where the zones of a rule go, and what they show.</summary>
public sealed class RuleZonesTests
{
	private static readonly CustomSettingSchema _Number = new() { Name = "value", Value = CustomValueKinds.Number, FollowsAxis = true };

	private static OutputZoneDto Zone(double from, double to, double value, double? fadeTo = null) => new() { From = from, To = to, Value = JsonValue.Create(value), FadeTo = fadeTo is { } end ? JsonValue.Create(end) : null };
	private static string Text(IEnumerable<OutputZoneDto> zones) => string.Join(", ", zones.Select(static zone => FormattableString.Invariant($"{zone.From}..{zone.To}={zone.Value}{(zone.FadeTo is null ? "" : ">")}{zone.FadeTo}")));

	[Fact]
	public void OneThatFadesOverTheWholeAxis_IsStoredAsBefore()
	{
		var rule = new OutputRuleDto { Id = "r", Value = JsonValue.Create(1.0), HighEnd = JsonValue.Create(9.0) };
		var zones = RuleZones.Of(rule, -1.0);
		Assert.Equal("-1..1=1>9", Text(zones));
		Assert.Null(RuleZones.Store(rule, zones, -1.0).Zones);
		Assert.Equal("-1..1=1", Text(RuleZones.Store(rule, [Zone(-1, 1, 1)], -1.0).Zones!.Value));
		Assert.Equal("-1..0.5=1>9", Text(RuleZones.Store(rule, [Zone(-1, 0.5, 1, 9)], -1.0).Zones!.Value));
	}

	[Theory]
	[InlineData(4, "0..0.25=1, 0.25..0.5=3, 0.5..0.75=5, 0.75..1=7")]
	[InlineData(1, "0..1=0>8")]
	public void Count_OfOneThatFades(int count, string expected) => Assert.Equal(expected, Text(RuleZones.WithCount([Zone(0, 1, 0, 8)], _Number, count)));

	[Fact]
	public void Count_OfSeveral_ChangesOnlyTheLast()
	{
		ImmutableArray<OutputZoneDto> zones = [Zone(-1, 0, 1), Zone(0.2, 0.6, 2), Zone(0.6, 1, 3)];
		Assert.Equal("-1..0=1, 0.2..0.6=2, 0.6..0.8=3, 0.8..1=3", Text(RuleZones.WithCount(zones, _Number, 4)));
		Assert.Equal("-1..0=1, 0.2..1=2", Text(RuleZones.WithCount(zones, _Number, 2)));
		Assert.Equal(RuleZones.Most, RuleZones.WithCount([Zone(-1, 0.99, 1), Zone(0.99, 1, 2)], _Number, 99).Length);
	}

	/// <summary>The zone beside makes room, but doesn't go away.</summary>
	[Theory]
	[InlineData("1", 0.0, 0.8, "-1..0=1, 0..0.8=2, 0.8..1=3")]
	[InlineData("1", 0.0, 5.0, "-1..0=1, 0..0.99=2, 0.99..1=3")]
	[InlineData("1", -0.5, 0.5, "-1..-0.5=1, -0.5..0.5=2, 0.5..1=3")]
	[InlineData("1", 0.0, -3.0, "-1..0=1, 0..0.01=2, 0.5..1=3")]
	[InlineData("1", 0.4, 0.9, "-1..0=1, 0.4..0.9=2, 0.9..1=3")]
	[InlineData("1", 0.9, 1.4, "-1..0=1, 0.49..0.99=2, 0.99..1=3")]
	[InlineData("0", -4.0, 0.0, "-1..0=1, 0..0.5=2, 0.5..1=3")]
	public void Edges_StayInOrder(string zone, double from, double to, string expected) =>
		Assert.Equal(expected, Text(RuleZones.WithEdges([Zone(-1, 0, 1), Zone(0, 0.5, 2), Zone(0.5, 1, 3)], [new(zone, from, to)], -1.0)));

	[Fact]
	public void Equal_FillsTheAxis()
	{
		ImmutableArray<OutputZoneDto> zones = [Zone(0, 0.1, 1), Zone(0.3, 0.4, 2), Zone(0.4, 0.5, 3), Zone(0.5, 0.6, 4)];
		Assert.Equal("0..0.25=1, 0.25..0.5=2, 0.5..0.75=3, 0.75..1=4", Text(RuleZones.WithEdges(zones, AxisZoneEdits.Equal(RuleZones.Bars(zones), new(), new(0.0, 1.0)), 0.0)));
	}

	[Fact]
	public void AValue_IsThatOfItsZone_AndNoneInAGap()
	{
		ImmutableArray<OutputZoneDto> zones = [Zone(-1, 0, 1), Zone(0.5, 1, 2, 4)];
		Assert.Equal(["1", "1", null, "2", "3", "4"], new[] { 0.0, 0.5, 0.6, 0.75, 0.875, 1.0 }.Select(at => RuleZones.ValueAt(zones, _Number, -1.0, at)?.ToString()));
		Assert.True(RuleZones.HasGap(zones, -1.0));
		Assert.False(RuleZones.HasGap([Zone(-1, 0, 1), Zone(0, 1, 2)], -1.0));
		Assert.True(RuleZones.HasGap([Zone(0, 0.9, 1)], 0.0));
	}
}
