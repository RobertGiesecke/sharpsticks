using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A zone can be there before it presses anything.</summary>
public sealed class ZonesWithoutOutputTests
{
	private const string Pressing = """, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 }""";

	private static string Zones(string id, string layer, string extra, params string[] zones) =>
		$$"""
		{ "kind": "zones", "id": "{{id}}", "layer": "{{layer}}"{{extra}}, "source": { "kind": "axis", "device": "stick", "axis": "x" },
		  "zones": [ {{string.Join(", ", zones)}} ] }
		""";

	private static string Zone(string id, string target = "") => $$"""{ "id": "{{id}}", "min": 0.5, "max": 1{{target}} }""";

	private static CompiledProfile Compile(string json) => ProfileCompiler.Compile(Load(json), new Dictionary<string, int> { ["stick"] = 0 });

	[Fact]
	public void ItIsReadAndWritten_AndIsNoProblem()
	{
		var document = ProfileJson.Parse(Json(Zones("z", "main", "", Zone("z1"), Zone("z2", Pressing))));
		var text = ProfileJson.Write(document);
		var zones = Assert.IsType<ZonesRouteDto>(Assert.Single(ProfileJson.Parse(text).Routes!.Value)).Zones;
		Assert.Null(zones[0].Target);
		Assert.Equal(1, Assert.IsType<OutputButtonTargetDto>(zones[1].Target).Button);
		Assert.Empty(ProfileValidator.Validate(Load(text)));
		Assert.Empty(ProfileValidator.Validate(Load(Json(Zones("z", "main", "", Zone("z1"))))));
	}

	/// <summary>An app from before says that it needs an update for such a profile, and goes on reading all others.</summary>
	[Fact]
	public void OnlyAProfileWithOne_HasTheNewerVersion()
	{
		var document = ProfileJson.Parse(Json(Zones("z", "main", "", Zone("z1"))));
		Assert.Equal(2, Version(document));
		var route = (ZonesRouteDto)document.Routes!.Value[0];
		var bound = document with { Routes = [route with { Zones = [route.Zones[0] with { Target = new OutputButtonTargetDto { Output = "vjoy", Button = 1 } }] }] };
		Assert.Equal(1, Version(bound));
		Assert.Equal(1, Version(ProfileJson.Parse(ProfileJson.Write(document)) with { Routes = bound.Routes }));

		static int Version(ProfileDocument document) => ProfileJson.Parse(ProfileJson.Write(document)).FormatVersion;
	}

	[Fact]
	public void ItIsNoRouteInTheRuntime()
	{
		var compiled = Compile(Json(Zones("z", "main", "", Zone("z1"), Zone("z2", Pressing), Zone("z3"))));
		var route = Assert.IsType<AxisZoneRoute>(Assert.Single(compiled.Routes));
		var origin = Assert.Single(compiled.Origins);
		Assert.Equal("z", origin.Id);
		Assert.Same(route, origin.Route);
		Assert.Empty(Compile(Json(Zones("z", "main", "", Zone("z1")))).Routes);
	}

	/// <summary>A route or a block can name it all the same, as it could name one with an output.</summary>
	[Theory]
	[InlineData("z")]
	[InlineData("z1")]
	public void NamingOne_IsNoFault(string id)
	{
		var json = Json(string.Join(",", Zones("z", "main", "", Zone("z1")), AxisRoute("new", "a", "y", "y", $$""", "replaces": [ "{{id}}" ]""")),
			$$"""{ "id": "a" }, { "id": "b", "blocks": [ { "route": "{{id}}" } ] }""");
		Assert.DoesNotContain(ProfileValidator.Validate(Load(json)), static problem => problem.Severity == ProblemSeverity.Error);
		using var fakes = new FakeDeviceManager();
		fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).Build();
		fakes.AddOutputDevice().AddAxis(Axis.Y).AddButtons(1).Build();
		var compiled = Compile(json);
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "test", ConnectedDevices = fakes.InputDevices, MainLayer = compiled.MainLayer, Layers = compiled.Layers, Routes = compiled.Routes,
		});
	}

	/// <summary>A route that sends nothing takes nothing over, also not what it is told to replace.</summary>
	[Theory]
	[InlineData("", true)]
	[InlineData("", false)]
	[InlineData(""", "replaces": [ "roll" ]""", true)]
	[InlineData(""", "replaces": [ "roll" ]""", false)]
	public void TheInheritedRoute_GoesOnUntilTheFirstOutput(string replaces, bool hasOutput)
	{
		var document = ProfileJson.Parse(Json(string.Join(",", AxisRoute(), Zones("z", "a", replaces, Zone("z1"), Zone("z2", hasOutput ? Pressing : ""))), """{ "id": "a" }"""));
		Assert.Equal(!hasOutput, LayerReport.For(document, document.Layers!.Value[1]).Routes.Single(static status => status.Route.Id == "roll").IsActive);
	}

	/// <summary>One that replaces the same route beside it is a fault only when both send something.</summary>
	[Fact]
	public void WhatItReplaces_CountsWithTheFirstOutput()
	{
		Assert.Empty(Problems(""));
		Assert.Contains("route.replaces.twice", Problems(Pressing));

		static string[] Problems(string target) =>
		[
			..ProfileValidator.Validate(Load(Json(string.Join(",", AxisRoute(), AxisRoute("new", "a", "x", "y", """, "replaces": [ "roll" ]"""),
				Zones("z", "a", """, "replaces": [ "roll" ]""", Zone("z1", target))), """{ "id": "a" }"""))).Select(static problem => problem.Code),
		];
	}

	[Fact]
	public void ItNeedsNoDevice() =>
		Assert.Empty(ProfileCompiler.Compile(Load(Json(Zones("z", "a", "", Zone("z1")), """{ "id": "a" }""")), new Dictionary<string, int>()).UsedDevices);

	[Fact]
	public void AScript_HasTheOthers()
	{
		var script = ProfileScript.Export(Load(Json(string.Join(",", AxisRoute(), Zones("z", "a", "", Zone("z1"), Zone("z2", Pressing))), """{ "id": "a" }"""))).Text;
		Assert.Single(Regex.Matches(script, "RouteWhenInRange"));
	}

	/// <summary>Nothing gets lost without a word: a state is one in the script too, and of a zone that is nothing yet a comment is left.</summary>
	[Fact]
	public void AScript_SaysWhatTheOthersWere()
	{
		var document = ProfileJson.Parse(Json(Zones("z", "main", "", Zone("z1"), Zone("z2"), Zone("z3", Pressing)))) with
		{
			Computed = ImmutableSortedDictionary<string, ComputedSourceDto>.Empty.Add("zone1", new()
			{
				Type = BuiltInSources.AxisZone, Name = "Brake pulled",
				Settings = (JsonObject)JsonNode.Parse("""{ "axis": { "kind": "axis", "device": "stick", "axis": "x" }, "min": 0.5, "max": 1 }""")!,
			}),
		};
		var route = (ZonesRouteDto)document.Routes!.Value[0];
		document = document with { Routes = [route with { Zones = [route.Zones[0] with { State = "zone1" }, route.Zones[1], route.Zones[2]] }] };
		var script = ProfileScript.Export(LoadedProfile.FromDocument(document));

		Assert.Single(Regex.Matches(script.Text, @"BrakePulled = x\.InZone\(0\.5, 1\)\.ListedAsState\(\)\.Named\(""Brake pulled""\),"));
		const string left = "The zone from 0.5 to 1 of the route “z” has no output yet, so the script has nothing for it.";
		Assert.Single(script.Notes, left);
		Assert.Contains("\t\t//TODO: " + left, script.Text, StringComparison.Ordinal);
		Assert.Single(Regex.Matches(script.Text, "RouteWhenInRange"));
	}
}
