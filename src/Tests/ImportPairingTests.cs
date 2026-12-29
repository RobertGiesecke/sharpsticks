using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What a script gives when it is imported again has to have the ids of the last time.</summary>
public sealed class ImportPairingTests
{
	private static AxisBinding In(Axis axis) => new(0, axis);
	private static OutputAxisBinding To(Axis axis) => new(1, axis);
	private static OutputButtonBinding ToButton(int number) => new(1, number);

	private static ButtonMacroRoute Macro(int target) => new() { Binding = new ButtonBinding(0, 1), OnPress = [ToButton(target).Press()] };

	private static ProfileDocument Export(IEnumerable<IConfigurableRoute> routes, params Layer[] layers) =>
		ProfileExporter.Export(new() { Name = "Test", Routes = [..routes], Layers = [..layers], Script = "test.cs" }).Document;

	private static string Text(RouteDto route) => string.Join(",", ((MacroRouteDto)route).OnPress!.Value.Cast<PressDto>().Select(static press => press.Button));

	[Fact]
	public void NothingChanged_NothingChanges()
	{
		var curve = new AxisCurve { Exponent = 2 };
		IConfigurableRoute[] routes =
		[
			Macro(1), Macro(2), In(Axis.X).RouteTo(To(Axis.X), modifier: curve), In(Axis.Y).RouteTo(To(Axis.Y), modifier: curve),
			..In(Axis.Z).RouteZones([new(-1, -0.5, ToButton(4)), new(0.5, 1, ToButton(4))]),
		];
		var document = Export(routes);
		Assert.Equal(ProfileJson.Write(document), ProfileJson.Write(ImportPairing.Align(document, Export(routes))));
	}

	[Fact]
	public void InsertedRoute_DoesNotShiftTheOthers()
	{
		var before = Export([Macro(1), Macro(2), Macro(3)]);
		var after = ImportPairing.Align(before, Export([Macro(9), Macro(1), Macro(2), Macro(3)]));

		var ids = before.Routes!.Value.ToDictionary(Text, static route => route.Id);
		Assert.Equal(["9", "1", "2", "3"], after.Routes!.Value.Select(Text));
		Assert.All(after.Routes!.Value.Skip(1), route => Assert.Equal(ids[Text(route)], route.Id));
		Assert.DoesNotContain(after.Routes!.Value[0].Id, ids.Values);
		Assert.Single(ProfileDiff.Compare(before, after), static change => !change.IsOrder && change.IsAt("routes"));
	}

	[Fact]
	public void ChangedAndRemovedRoutes_KeepTheirPlace()
	{
		var before = Export([Macro(1), Macro(2), Macro(3)]);
		var after = ImportPairing.Align(before, Export([Macro(3), Macro(8)]));

		var old = before.Routes!.Value;
		Assert.Equal([old[2].Id, old[0].Id], after.Routes!.Value.Select(static route => route.Id));
	}

	[Fact]
	public void WhatNamesARoute_FollowsIt()
	{
		static ProfileDocument Of(params ButtonMacroRoute[] macros)
		{
			var last = macros[^1];
			var mode = new Layer("mode") { Blocks = [LayerBlock.Of(last)] };
			return Export([..macros, new ButtonBinding(0, 2).RouteTo(ToButton(7)).In(mode).Replacing(last)], mode);
		}

		var before = Of(Macro(1), Macro(2));
		var after = ImportPairing.Align(before, Of(Macro(9), Macro(1), Macro(2)));

		var id = before.Routes!.Value[1].Id;
		Assert.Equal(id, after.Routes!.Value[2].Id);
		Assert.Equal([id], after.Routes!.Value[3].Replaces!.Value);
		Assert.Equal(id, after.Layers!.Value[1].Blocks!.Value[0].Route);
	}

	[Fact]
	public void Zones_ArePairedToo()
	{
		static ProfileDocument Of(params AxisZone[] zones) =>
			Export([new GroupedSourceAxes { SourceAxes = [In(Axis.X)] }.RouteZones([..zones])]);
		AxisZone low = new(-1, -0.5, ToButton(1)), high = new(0.5, 1, ToButton(1));

		var before = Of(low, high);
		var after = ImportPairing.Align(before, Of(new(-0.4, 0.4, ToButton(1)), low, high));

		var old = ((ZonesRouteDto)Assert.Single(before.Routes!.Value)).Zones;
		var now = ((ZonesRouteDto)Assert.Single(after.Routes!.Value)).Zones;
		Assert.Equal(old.Select(static zone => zone.Id), now.Skip(1).Select(static zone => zone.Id));
		Assert.Equal(3, now.Select(static zone => zone.Id).Distinct().Count());
	}

	[Fact]
	public void States_ArePairedByTheRoutesThatUseThem()
	{
		static ProfileDocument Of(params (double From, int Target)[] zones) =>
			Export(zones.Select(zone => (IConfigurableRoute)In(Axis.X).InZone(zone.From, 1).RouteTo(ToButton(zone.Target))));

		var before = Of((0.5, 1), (0.8, 2));
		var after = ImportPairing.Align(before, Of((0.1, 9), (0.6, 1), (0.8, 2)));

		static string StateOf(RouteDto route) => ((ComputedButtonSourceDto)((ButtonRouteDto)route).Source).Source;
		Assert.Equal(before.Routes!.Value.Select(StateOf), after.Routes!.Value.Skip(1).Select(StateOf));
		Assert.Equal(3, after.Computed!.Count);
	}

	[Fact]
	public void ChangedCurve_IsKnownByTheRoutesThatUseIt()
	{
		static ProfileDocument Of(double exponent, bool withAnother)
		{
			var curve = new AxisCurve { Exponent = exponent };
			var other = new AxisCurve { Max = 0.3 };
			return Export(
			[
				..withAnother ? (IConfigurableRoute[])[In(Axis.Z).RouteTo(To(Axis.Z), modifier: other), In(Axis.Rz).RouteTo(To(Axis.Rz), modifier: other)] : [],
				In(Axis.X).RouteTo(To(Axis.X), modifier: curve), In(Axis.Y).RouteTo(To(Axis.Y), modifier: curve),
			]);
		}

		var before = Of(2, withAnother: false);
		var after = ImportPairing.Align(before, Of(3, withAnother: true));

		var id = Assert.Single(before.Curves!).Key;
		Assert.Equal(3, ((CurveDto)after.Curves![id]).Exponent);
		Assert.Equal(2, after.Curves.Count);
		Assert.All(after.Routes!.Value.TakeLast(2), route => Assert.Equal(id, ((CurveReferenceDto)((AxisRouteDto)route).Modifier!).Curve));
		Assert.Empty(ProfileValidator.Validate(LoadedProfile.FromDocument(after)).Where(static problem => problem.Severity == ProblemSeverity.Error));
	}
}
