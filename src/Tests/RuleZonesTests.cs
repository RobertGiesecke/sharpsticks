using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Where the zones of a rule go, and what they show.</summary>
public sealed class RuleZonesTests
{
	private static readonly CustomSettingSchema _Number = new() { Name = "value", Value = CustomValueKinds.Number, FollowsAxis = true };

	private static readonly ZoneStrip _Axis = new(-1.0, 1.0);

	private static OutputZoneDto Zone(double from, double to, double value, double? fadeTo = null) => new() { From = from, To = to, Value = JsonValue.Create(value), FadeTo = fadeTo is { } end ? JsonValue.Create(end) : null };
	private static string Text(IEnumerable<OutputZoneDto> zones) => string.Join(", ", zones.Select(static zone => FormattableString.Invariant($"{zone.From}..{zone.To}={zone.Value}{(zone.FadeTo is null ? "" : ">")}{zone.FadeTo}")));

	private static readonly ZoneStrip _Crimes = ZoneStrip.Of(new() { IsWhole = true, UsualRange = new(0.0, 5.0) }, []), _Meters = ZoneStrip.Of(new() { Unit = "m", UsualRange = new(-200.0, 200.0) }, []);

	/// <summary>A value has no ends, so there is nothing to store without zones.</summary>
	[Fact]
	public void AlongAValue_ThereAreAlwaysZones_WithItsOwnNumbers()
	{
		var rule = RuleZones.Store(new() { Id = "r" }, [Zone(0, 6, 0, 10)], _Crimes);
		Assert.Equal("0..5=0>10", Text(rule.Zones!.Value));
		var zones = RuleZones.Of(rule, _Crimes);
		Assert.Equal(["0", "4", "10", "10"], new[] { 0.0, 2.0, 5.0, 5.0 }.Select(number => RuleZones.ValueAt(zones, _Number, _Crimes, _Crimes.Place(number))?.ToString()));
		Assert.Null(RuleZones.ValueAt(zones, _Number, _Crimes, _Crimes.Place(6.0)));
		// 6 numbers in 4 zones: the first two have two.
		Assert.Equal("0..1=1.25, 2..3=3.75, 4..4=6.25, 5..5=8.75", Text(RuleZones.Store(rule, RuleZones.WithCount(zones, _Number, 4, _Crimes), _Crimes).Zones!.Value));
		Assert.Equal(6, RuleZones.WithCount(zones, _Number, 16, _Crimes).Length);
	}

	[Fact]
	public void AnEdgeOfAValue_CanGoBeyondWhatIsUsual_ButNotOverTheNextZone()
	{
		ImmutableArray<OutputZoneDto> zones = [Zone(-200, 0, 1), Zone(0, 200, 2)];
		Assert.Equal("-200..0=1, 0..900=2", Text(RuleZones.WithEdges(zones, [new("1", 0, 900)], _Meters)));
		Assert.Equal("-200..190=1, 190..200=2", Text(RuleZones.WithEdges(zones, [new("0", -200, 500)], _Meters)));
	}

	/// <summary>The zones stay, at the same parts of the other range.</summary>
	[Fact]
	public void FromAnAxisToAValue_AndBack()
	{
		var along = new ComputedAxisSourceDto { Source = "crime" };
		var axis = RuleZones.Store(new() { Id = "r" }, [Zone(-1, 0, 1), Zone(0, 1, 2)], _Axis);
		var crimes = RuleZones.Onto(axis, along, _Axis, _Crimes);
		Assert.Equal("0..2=1, 3..5=2", Text(crimes.Zones!.Value));
		Assert.Equal("-1..0=1, 0..1=2", Text(RuleZones.Onto(crimes, along, _Crimes, _Axis).Zones!.Value));
		var eight = RuleZones.Store(axis, RuleZones.WithCount([Zone(-1, 1, 1)], _Number, 8, _Axis), _Axis);
		// There are only six numbers.
		Assert.Equal(6, RuleZones.Onto(eight, along, _Axis, _Crimes).Zones!.Value.Length);
		// One that faded from end to end still does.
		Assert.Equal("-200..200=1>9", Text(RuleZones.Onto(new() { Id = "r", Value = JsonValue.Create(1.0), HighEnd = JsonValue.Create(9.0) }, along, _Axis, _Meters).Zones!.Value));
	}

	[Fact]
	public void OneThatFadesOverTheWholeAxis_IsStoredAsBefore()
	{
		var rule = new OutputRuleDto { Id = "r", Value = JsonValue.Create(1.0), HighEnd = JsonValue.Create(9.0) };
		var zones = RuleZones.Of(rule, _Axis);
		Assert.Equal("-1..1=1>9", Text(zones));
		Assert.Null(RuleZones.Store(rule, zones, _Axis).Zones);
		Assert.Equal("-1..1=1", Text(RuleZones.Store(rule, [Zone(-1, 1, 1)], _Axis).Zones!.Value));
		Assert.Equal("-1..0.5=1>9", Text(RuleZones.Store(rule, [Zone(-1, 0.5, 1, 9)], _Axis).Zones!.Value));
	}

	[Theory]
	[InlineData(4, "0..0.25=1, 0.25..0.5=3, 0.5..0.75=5, 0.75..1=7")]
	[InlineData(1, "0..1=0>8")]
	public void Count_OfOneThatFades(int count, string expected) => Assert.Equal(expected, Text(RuleZones.WithCount([Zone(0, 1, 0, 8)], _Number, count, new(0.0, 1.0))));

	[Fact]
	public void Count_OfSeveral_ChangesOnlyTheLast()
	{
		ImmutableArray<OutputZoneDto> zones = [Zone(-1, 0, 1), Zone(0.2, 0.6, 2), Zone(0.6, 1, 3)];
		Assert.Equal("-1..0=1, 0.2..0.6=2, 0.6..0.8=3, 0.8..1=3", Text(RuleZones.WithCount(zones, _Number, 4, _Axis)));
		Assert.Equal("-1..0=1, 0.2..1=2", Text(RuleZones.WithCount(zones, _Number, 2, _Axis)));
		Assert.Equal(RuleZones.Most(_Axis), RuleZones.WithCount([Zone(-1, 0.99, 1), Zone(0.99, 1, 2)], _Number, 99, _Axis).Length);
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
		Assert.Equal(expected, Text(RuleZones.WithEdges([Zone(-1, 0, 1), Zone(0, 0.5, 2), Zone(0.5, 1, 3)], [new(zone, from, to)], _Axis)));

	[Fact]
	public void Equal_FillsTheAxis()
	{
		ImmutableArray<OutputZoneDto> zones = [Zone(0, 0.1, 1), Zone(0.3, 0.4, 2), Zone(0.4, 0.5, 3), Zone(0.5, 0.6, 4)];
		Assert.Equal("0..0.25=1, 0.25..0.5=2, 0.5..0.75=3, 0.75..1=4", Text(RuleZones.WithEdges(zones, AxisZoneEdits.Equal(RuleZones.Bars(zones), new(), new(0.0, 1.0)), new(0.0, 1.0))));
	}

	[Fact]
	public void AValue_IsThatOfItsZone_AndNoneInAGap()
	{
		ImmutableArray<OutputZoneDto> zones = [Zone(-1, 0, 1), Zone(0.5, 1, 2, 4)];
		Assert.Equal(["1", "1", null, "2", "3", "4"], new[] { 0.0, 0.5, 0.6, 0.75, 0.875, 1.0 }.Select(at => RuleZones.ValueAt(zones, _Number, _Axis, at * 2.0 - 1.0)?.ToString()));
		Assert.True(RuleZones.HasGap(zones, _Axis));
		Assert.False(RuleZones.HasGap([Zone(-1, 0, 1), Zone(0, 1, 2)], _Axis));
		Assert.True(RuleZones.HasGap([Zone(0, 0.9, 1)], new(0.0, 1.0)));
	}
}
