using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A route of a profile for the simulator is the route that the profile would run.</summary>
public sealed class SimulatedRouteTests
{
	private const string Blend =
		"""
		{ "kind": "blended", "stateful": true,
		  "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.4 },
		  "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z", "mode": "unsigned" } } ] }
		""";

	private static SimulatedRoute? Simulate(string json, string routeId = "roll")
	{
		var profile = Load(json);
		return ProfileCompiler.Simulate(profile, profile.Document.Routes!.Value.Single(route => route.Id == routeId));
	}

	[Fact]
	public void ARoute_HasItsReadingScaleOffsetAndSharedCurve()
	{
		var route = Simulate(Json(
			"""
			{ "kind": "axis", "id": "roll", "layer": "main", "scale": 0.8, "offset": 0.1,
			  "source": { "kind": "axis", "device": "stick", "axis": "x", "invert": true, "deadzone": 0.1 },
			  "target": { "output": "vjoy", "axis": "rx" }, "modifier": { "kind": "ref", "curve": "soft" } }
			""", curves: """ "soft": { "kind": "curve", "exponent": 1.8, "max": 0.9, "linearShare": 0.2 } """))!;
		var expected = new AxisSimulator(new AxisRoute
		{
			Source = new AxisBinding(route.DeviceIds["stick"], Axis.X) { Invert = true, Deadzone = 0.1 },
			OutputBinding = new(1, Axis.Rx),
			Scale = 0.8,
			Offset = 0.1,
			Modifier = new AxisCurve { Exponent = 1.8, Max = 0.9, LinearShare = 0.2 },
		});

		var actual = route.Open();
		for (var position = -1.0; position <= 1.0; position += 0.125)
		{
			Assert.Equal(expected.Stages(position), actual.Stages(position));
		}
	}

	[Fact]
	public void NumbersTheLibraryRefuses_AreMovedIntoTheirRange()
	{
		var route = Simulate(Json(AxisRoute(extra: """, "modifier": { "kind": "curve", "exponent": 0, "saturation": 0, "linearShare": 3 } """)));

		Assert.NotNull(route);
		Assert.True(double.IsFinite(route.Open().Stages(0.5).Output));
	}

	[Fact]
	public void WhatCanNotBeMade_IsNull()
	{
		Assert.Null(Simulate(Json(AxisRoute(extra: """, "modifier": { "kind": "ref", "curve": "missing" } """))));
		Assert.Null(Simulate(Json(ButtonRoute), "fire"));
		Assert.Null(Simulate(Json(AxisRoute(extra: """, "modifier": { "kind": "ref", "curve": "a" } """),
			curves: """ "a": { "kind": "ref", "curve": "b" }, "b": { "kind": "ref", "curve": "a" } """)));
	}

	[Fact]
	public void TheLeverOfARoute_IsMovedByItsDevice()
	{
		var route = Simulate(Json(AxisRoute(extra: $""", "modifier": {Blend} """)))!;
		var simulator = route.Open();

		// Released: an unsigned axis at the low end of its travel.
		simulator.SetAxis(route.DeviceIds["stick"], Axis.Z, -1.0);
		Assert.Equal(0.5, simulator.Step(0.5, TimeSpan.Zero));
		// Fully pulled: an unsigned axis at the end of its travel.
		Assert.True(simulator.SetAxis(route.DeviceIds["stick"], Axis.Z, 1.0));
		simulator.Step(0.0, TimeSpan.FromSeconds(1));

		Assert.Equal(0.2, simulator.Step(0.5, TimeSpan.Zero), 12);
	}

	[Fact]
	public void WithOneLever_AStatefulBlendShowsWhatItHolds()
	{
		var profile = Load(Json(AxisRoute(extra: $""", "modifier": {Blend} """)));
		var blend = ((AxisRouteDto)profile.Document.Routes!.Value[0]).Modifier;
		var simulator = ProfileCompiler.Simulate(profile, blend, hasOneLever: true)!.Open();
		double[] positions = [-1.0, -0.5, 0.0, 0.5, 1.0];
		var swept = new double[positions.Length];

		// Deflected and at rest, then the lever is pulled half way: the output stays, and the curve is the mix moved by what is held.
		simulator.Step(0.5, TimeSpan.Zero);
		Assert.True(simulator.SetAxis(SimulatedLever.Instance, 0.5));
		Assert.Equal(0.5, simulator.Step(0.5, TimeSpan.FromMilliseconds(4)), 12);
		simulator.Sweep(positions, swept);

		// Half way between a line to 1 and a line to 0.4 is a line to 0.7. At 0.5 that is 0.35, so 0.15 is held.
		for (var index = 0; index < positions.Length; index++)
		{
			Assert.Equal(Math.Clamp(positions[index] * 0.7 + 0.15, -1.0, 1.0), swept[index], 12);
		}

		Assert.Equal(0.5, simulator.Blend());
	}

	[Fact]
	public void ThePagesBlend_StartsWithNothingHeld_AndHoldsWhenTheLeverMoves()
	{
		var document = Load(Json(AxisRoute(extra: $""", "modifier": {Blend} """))).Document;
		var dto = (BlendedCurveDto)((AxisRouteDto)document.Routes!.Value[0]).Modifier!;
		var blend = BlendSimulation.For(document, dto, null)!;

		// The lever was there all along: the plain mix.
		Assert.Equal(0.35, blend.Move(0.5, 0.5), 12);
		var plain = blend.Path();
		Assert.Equal(0.35, blend.Move(0.5, 0.5), 12);
		Assert.Same(plain, blend.Path());

		// Only the lever moves: the output stays and the curve is another one.
		var version = blend.Version;
		Assert.Equal(0.35, blend.Move(0.5, 1.0), 12);
		Assert.NotEqual(version, blend.Version);
		Assert.NotEqual(plain, blend.Path());
		Assert.Equal(1.0, blend.Share);

		// Released: nothing is left.
		Assert.Equal(0.5, blend.Move(0.5, 0.0), 12);
	}

	[Fact]
	public void ThePagesBlend_DrawsARunningBlendFromWhatItReports()
	{
		var document = Load(Json(AxisRoute(extra: $""", "modifier": {Blend} """))).Document;
		var dto = (BlendedCurveDto)((AxisRouteDto)document.Routes!.Value[0]).Modifier!;
		var blend = BlendSimulation.For(document, dto, null)!;
		var other = BlendSimulation.For(document, dto, null)!;

		// On the mix: nothing is held, which is the curve of a blend whose lever has been there all along.
		other.Move(0.5, 0.5);
		Assert.Equal(other.Path(), blend.PathThrough(0.5, 0.5, 0.35));

		// 0.15 above the mix: the curve of a blend that holds that much.
		other.Move(0.5, 0.0);
		other.Move(0.5, 0.5);
		Assert.Equal(other.Path(), blend.PathThrough(0.5, 0.5, 0.5));
		Assert.Same(blend.PathThrough(0.5, 0.5, 0.5), blend.PathThrough(0.5, 0.2, 0.29));
	}

	[Fact]
	public void ThePagesRoute_GivesTheStagesOfTheRunningRoute()
	{
		var document = Load(Json(
			"""
			{ "kind": "axis", "id": "roll", "layer": "main", "scale": 0.5, "offset": 0.1,
			  "source": { "kind": "axis", "device": "stick", "axis": "x", "invert": true },
			  "target": { "output": "vjoy", "axis": "x" }, "modifier": { "kind": "curve", "exponent": 2 } }
			""")).Document;

		var stages = AxisMath.Stages(document, document.Routes!.Value[0], 0.6, null);

		Assert.Equal(new AxisStages(0.6, -0.6, -0.2, -0.04, -0.04), stages with { Curved = Math.Round(stages.Curved, 12), Output = Math.Round(stages.Output, 12), Scaled = Math.Round(stages.Scaled, 12) });
	}
}
