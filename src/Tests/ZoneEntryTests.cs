namespace SharpSticks.Tests;

/// <summary>Zones that only count from one side, as a route and as a state.</summary>
public sealed class ZoneEntryTests : AxisFeaturesFixture
{
	private IConfigurableRoute Zone(bool isState, ZoneEntry entry, bool inverted = false)
	{
		var (axis, button) = (Stick.BindAxis(Axis.X), Output.BindButton(1));
		if (isState)
		{
			var state = axis.InZone(0.2, 0.6, entry: entry) with { Inverted = inverted };
			return state.RouteTo(button);
		}

		return axis.RouteWhenInRange(0.2, 0.6, button, new() { Entry = entry, Inverted = inverted });
	}

	private bool At(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime, double position)
	{
		Move(runtime, position);
		return Output.GetButtonState(1);
	}

	[Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
	public void OnlyFromItsSide(bool isState, bool isFromAbove)
	{
		var sign = isFromAbove ? -1.0 : 1.0;
		using var runtime = Build(Zone(isState, isFromAbove ? ZoneEntry.FromAbove : ZoneEntry.FromBelow));
		Assert.False(At(runtime, Place(0.1)));
		Assert.True(At(runtime, Place(0.4)));
		Assert.False(At(runtime, Place(0.8)));
		Assert.False(At(runtime, Place(0.4)));
		// A little past the far edge isn't from there.
		Assert.False(At(runtime, Place(0.195)));
		Assert.False(At(runtime, Place(0.4)));
		Assert.False(At(runtime, Place(0.1)));
		Assert.True(At(runtime, Place(0.4)));

		// The zone turned around its middle.
		double Place(double position) => 0.4 + (position - 0.4) * sign;
	}

	[Theory, InlineData(false), InlineData(true)]
	public void Inverted_IsTheOpposite(bool isState)
	{
		using var runtime = Build(Zone(isState, ZoneEntry.FromBelow, inverted: true));
		Assert.True(At(runtime, 0.1));
		Assert.False(At(runtime, 0.4));
		Assert.True(At(runtime, 0.8));
		Assert.True(At(runtime, 0.4));
	}

	[Theory, InlineData(false), InlineData(true)]
	public void AtTheStartAndAfterItsDeviceWasGone_ItHasToComeInFirst(bool isState)
	{
		Stick.SetAxisValue(Axis.X, 0.4);
		using var runtime = Build(Zone(isState, ZoneEntry.FromBelow));
		Assert.False(At(runtime, 0.4));
		Assert.False(At(runtime, 0.1));
		Assert.True(At(runtime, 0.4));
		runtime.SetDevice(Stick.DeviceId, null);
		Frame(runtime);
		PlugInStick(runtime, 0.4);
		Assert.False(At(runtime, 0.4));
		At(runtime, 0.1);
		Assert.True(At(runtime, 0.4));
	}

	/// <summary>Nothing is past the end of an axis, so a zone there never counts from that side, also when the axis is in it from the first moment.</summary>
	[Theory]
	[InlineData(false, false, 0.0)]
	[InlineData(false, true, 0.0)]
	[InlineData(true, false, 0.0)]
	[InlineData(true, true, 0.0)]
	[InlineData(false, false, 0.9)]
	[InlineData(false, true, 0.9)]
	[InlineData(true, false, 0.9)]
	[InlineData(true, true, 0.9)]
	[InlineData(false, false, 1.0)]
	[InlineData(true, true, 1.0)]
	public void AtTheEndOfTheAxis_ItNeverCountsFromThere(bool isState, bool isLowEnd, double start)
	{
		var sign = isLowEnd ? -1.0 : 1.0;
		var (axis, button, entry) = (Stick.BindAxis(Axis.X), Output.BindButton(1), isLowEnd ? ZoneEntry.FromBelow : ZoneEntry.FromAbove);
		var (min, max) = isLowEnd ? (-1.0, -0.7) : (0.7, 1.0);
		Stick.SetAxisValue(Axis.X, start * sign);
		using var runtime = Build(isState ? axis.InZone(min, max, entry: entry).RouteTo(button) : axis.RouteWhenInRange(min, max, button, new() { Entry = entry }));
		foreach (var position in (double[])[start, 0.9, 1.0, 0.8, 0.0, 0.8, 1.0, 0.69, 0.75])
		{
			Assert.False(At(runtime, position * sign));
		}
	}

	/// <summary>The very end doesn't belong to this one, so the axis can come from there.</summary>
	[Fact]
	public void WithoutItsUpperEdge_ItCountsFromTheEnd()
	{
		using var runtime = Build(Stick.BindAxis(Axis.X).RouteWhenInRange(0.7, 1.0, Output.BindButton(1), new() { Entry = ZoneEntry.FromAbove, IncludeMax = false }));
		Assert.False(At(runtime, 0.8));
		Assert.False(At(runtime, 1.0));
		Assert.True(At(runtime, 0.8));
	}

	[Theory, InlineData(false), InlineData(true)]
	public void AnotherStateOfTheProfile_KnowsWhereItCameFrom(bool isState)
	{
		using var old = Build(Zone(isState, ZoneEntry.FromBelow));
		At(old, 0.1);
		Assert.True(At(old, 0.4));
		using var next = Build(Zone(isState, ZoneEntry.FromBelow), Stick.BindButton(2).RouteTo(Output.BindButton(2)));
		TakeOver(next, old);
		Assert.True(Output.GetButtonState(1));
		At(next, 0.8);
		using var last = Build(Zone(isState, ZoneEntry.FromBelow));
		TakeOver(last, next);
		Assert.False(At(last, 0.4));
	}

	/// <summary>The side counts also while another mode is active.</summary>
	[Fact]
	public void ARouteOfAMode_KnowsTheSideFromBefore()
	{
		using var runtime = Build(
			Stick.BindAxis(Axis.X).RouteWhenInRange(0.2, 0.6, Output.BindButton(1), new() { Entry = ZoneEntry.FromBelow }).In("mode"), Stick.BindButton(8).UseLayer(Mode));
		At(runtime, 0.1);
		At(runtime, 0.4);
		Stick.PressButton(8);
		Frame(runtime);
		Assert.True(Output.GetButtonState(1));
	}

	[Fact]
	public void TheOtherWaysToMakeZones_TakeTheSideAlong()
	{
		var options = new AxisZoneOptions { Entry = ZoneEntry.FromAbove, Settings = new() { Name = "s", PulseMs = 20 } };
		var axis = Stick.BindAxis(Axis.X);
		ButtonTarget[] targets = [Output.BindButton(1), Output.BindButton(2)];
		AxisZone[] zones = [new(0, 0.5, targets[0]), new(0.5, 1, targets[1])];
		ICombinedRoute[] combined = [axis.SplitIntoButtons([..targets], options), axis.GroupWith().RouteZones(zones, options), axis.GroupWith().RouteWhenInRange(0, 1, targets[0], options)];
		IEnumerable<IRoute> all = [..combined.SelectMany(Flat), ..axis.RouteZones(zones, options), axis.RouteWhenInRange(0, 1, targets[0], options)];
		Assert.All(all, route => Assert.Equal((ZoneEntry.FromAbove, options.Settings), (((AxisZoneRoute)route).Entry, ((AxisZoneRoute)route).Settings)));

		static IEnumerable<IRoute> Flat(ICombinedRoute route) => route.GetRoutes().SelectMany(static inner => inner is ICombinedRoute more ? Flat(more) : [inner]);
	}

	/// <summary>Named settings count where nothing is said at the place itself.</summary>
	[Fact]
	public void TheMarginAndThePulse_CanComeFromNamedSettings()
	{
		var wide = new ZoneSettings { Name = "Wide", Margin = 0.05, PulseMs = 20 };
		var axis = Stick.BindAxis(Axis.X);
		using var runtime = Build(
			(axis.InZone(0.2, 0.6) with { Settings = wide }).RouteTo(Output.BindButton(1)),
			(axis.InZone(0.2, 0.6, 0.0) with { Settings = wide }).RouteTo(Output.BindButton(2)),
			axis.RouteWhenInRange(0.2, 0.6, Output.BindButton(3), new() { Mode = AxisZoneTriggerMode.Pulse, Settings = wide }),
			axis.RouteWhenInRange(0.2, 0.6, Output.BindButton(4), new() { Mode = AxisZoneTriggerMode.Pulse }));
		Move(runtime, 0.0);
		Move(runtime, 0.4);
		Assert.All([1, 2, 3, 4], button => Assert.True(Output.GetButtonState(button)));
		Run(runtime, 20.0);
		Assert.False(Output.GetButtonState(3));
		Assert.True(Output.GetButtonState(4));
		Run(runtime, 30.0);
		Assert.False(Output.GetButtonState(4));
		Move(runtime, 0.65);
		Assert.True(Output.GetButtonState(1));
		Assert.False(Output.GetButtonState(2));
	}
}
