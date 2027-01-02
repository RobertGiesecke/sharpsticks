using SharpSticks.OutputAbstractions;

namespace SharpSticks.Tests;

/// <summary>A whole device on an output device at once: what has the same number, and the next free one for the rest.</summary>
public sealed class RoutingEverythingTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeJoystickDevice _Throttle;
	private readonly FakeOutputDevice _Output;
	/// <summary>It stays declared for all other tests, and none of them has this number.</summary>
	private readonly DeclaredOutputDevice _Declared = DeclaredOutputDevices.Register(68, 8, [Axis.X, Axis.Y, Axis.Z]);

	public RoutingEverythingTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(3).AddHats(1).Build();
		_Throttle = _Fakes.AddInputDevice("Throttle").AddAxis(Axis.Y).AddAxis(Axis.Slider1).AddAxis(Axis.Rx).AddButtons(2).AddHats(1).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).AddHats(2).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private static string[] Describe(params IConfigurableRoute[] routes) =>
	[
		..RoutingEverything.Settle([..routes]).SelectMany(static route => (route is LayeredRoute layered ? layered.Route : route).Expand()).Select(static route => route switch
		{
			AxisRoute { Source: AxisBinding axis } move => $"{axis.Axis} -> {move.OutputBinding.Axis}",
			ButtonToTargetRoute { Source: ButtonBinding button, Target: OutputButtonBinding target } => $"{button.ButtonNumber} -> {target.ButtonNumber}",
			ButtonToTargetRoute { Source: HatBinding hat, Target: OutputHatBinding target } => $"hat {hat.HatNumber} {hat.Direction} -> {target.HatNumber} {target.Direction}",
			_ => route.GetType().Name,
		}),
	];

	private static string[] Hat(int from, int to) =>
		[..new[] { "Up", "Right", "Down", "Left" }.Select(direction => $"hat {from} {direction} -> {to} {direction}")];

	[Theory]
	[InlineData(new[] { 1, 2, 3 }, new[] { 1, 2, 3, 4 }, new[] { 1, 2, 3 })]
	[InlineData(new[] { 1, 2, 3 }, new[] { 2, 3, 4, 5 }, new[] { 4, 2, 3 })]
	[InlineData(new[] { 1, 2 }, new[] { 7 }, new[] { 7, 0 })]
	[InlineData(new[] { 5 }, new int[0], new[] { 0 })]
	public void Pair_PrefersTheSameNumber(int[] controls, int[] free, int[] expected) =>
		Assert.Equal(expected, RoutingEverything.Pair([..controls], free).Select(static output => output ?? 0));

	[Fact]
	public void AFreeOutput_GetsEverythingAsItIs() =>
		Assert.Equal(["X -> X", "Y -> Y", "1 -> 1", "2 -> 2", "3 -> 3", ..Hat(1, 1)], Describe(_Stick.RouteAllTo(_Declared)));

	/// <summary>Another device has Y and the first buttons. What it moves stays its own, and there is no axis left for the last one.</summary>
	[Fact]
	public void TakenOutputs_AreLeftOut() => Assert.Equal(
		["X -> X", "Y -> Y", "1 -> 1", "2 -> 2", "3 -> 3", ..Hat(1, 1), "Y -> Z", "1 -> 4", "2 -> 5", ..Hat(1, 2)],
		Describe(_Stick.RouteAllTo(_Declared), _Throttle.RouteAllTo(_Declared)));

	/// <summary>What has a route already keeps only that, wherever it goes, also if the route comes later in the list.</summary>
	[Fact]
	public void WhatHasARoute_GetsNoSecondOne()
	{
		var routes = Describe(
			_Stick.RouteAllTo(_Declared),
			_Stick.BindAxis(Axis.X).RouteTo(_Declared.BindAxis(Axis.Y)),
			_Stick.BindButton(2).Inverted().RouteTo(_Declared.BindButton(1)),
			_Stick.BindHat(1, HatDirection.Up).ComplexRoute(new() { OnPress = [_Declared.BindButton(3).Press()] }));
		Assert.Equal(["Y -> X", "1 -> 2", "3 -> 4"], routes[..3]);
		Assert.Equal(6, routes.Length);
	}

	/// <summary>A layer can have its own route for what the main one has.</summary>
	[Fact]
	public void OnlyTheSameLayerCounts()
	{
		var flight = new Layer("flight");
		Assert.Contains("X -> X", Describe(_Stick.BindAxis(Axis.X).RouteTo(_Declared.BindAxis(Axis.Z)).In(flight), _Stick.RouteAllTo(_Declared)));
		Assert.DoesNotContain("X -> X", Describe(_Stick.BindAxis(Axis.X).RouteTo(_Declared.BindAxis(Axis.Z)).In(flight), _Stick.RouteAllTo(_Declared).In("FLIGHT")));
	}

	[Fact]
	public void ASetup_RunsWithIt()
	{
		var output = new DeclaredOutputDevice(_Output.DeviceId, 8, [Axis.X, Axis.Y, Axis.Z]);
		using var runtime = _Fakes.BuildRuntime(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices,
			Routes = [_Stick.RouteAllTo(output), _Stick.BindButton(1).RouteTo(output.BindButton(7))],
		});
		_Stick.SetAxisValue(Axis.Y, 0.5);
		_Stick.PressButton(1);
		_Stick.PressButton(3);
		_Stick.SetHat(1, HatDirection.DownLeft);
		runtime.ProcessFrame();

		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Y));
		Assert.Equal([3, 7], Enumerable.Range(1, 8).Where(_Output.GetButtonState));
		Assert.Equal(HatDirection.DownLeft, _Output.GetHat(1));
	}
}
