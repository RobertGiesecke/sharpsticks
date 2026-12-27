using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

public sealed class ProfileValidatorTests
{
	private static string[] Problems(string json) =>
		[..ProfileValidator.Validate(Load(json)).Select(static problem => $"{problem.Code} @ {problem.Path}")];

	[Fact]
	public void ValidProfile_HasNoProblems() =>
		Assert.Empty(Problems(Json(string.Join(",", ButtonRoute, AxisRoute()))));

	[Fact]
	public void AllProblemsAreReported() =>
		Assert.Equal(
			["layer.unknown @ routes[0].layer", "device.unknown @ routes[0].source.device", "output.unknown @ routes[0].target.output"],
			Problems(Json(
				"""
				{ "kind": "axis", "id": "a", "layer": "nope",
				  "source": { "kind": "axis", "device": "nope", "axis": "x" },
				  "target": { "output": "nope", "axis": "x" } }
				""")));

	[Fact]
	public void Ids_AreUniqueIgnoringCase() =>
		Assert.Contains("id.duplicate @ routes[1].id",
			Problems(Json(string.Join(",", AxisRoute("Roll"), AxisRoute("roll", target: "y")))));

	[Fact]
	public void OutputAxis_HasOneRoutePerLayer()
	{
		Assert.Contains("axis.claimed @ routes[1].target",
			Problems(Json(string.Join(",", AxisRoute("a"), AxisRoute("b", source: "y")))));
		Assert.Empty(Problems(Json(
			string.Join(",", AxisRoute("a"), AxisRoute("b", layer: "landing", source: "y")),
			layers: """{ "id": "landing" }""")));
	}

	[Theory]
	[InlineData("""{ "id": "a", "base": "b" }, { "id": "b", "base": "a" }""", "layer.cycle @ layers[1].base")]
	[InlineData("""{ "id": "a", "base": "c" }""", "layer.unknown @ layers[1].base")]
	[InlineData("""{ "id": "a", "blocks": [ { "route": "roll" } ] }""", "block.unsupported @ layers[1].blocks")]
	public void Layers_AreChecked(string layers, string expected) =>
		Assert.Contains(expected, Problems(Json(layers: layers)));

	[Theory]
	[InlineData(""" "modifier": { "kind": "ref", "curve": "nope" } """, "curve.unknown @ routes[0].modifier.curve")]
	[InlineData(""" "modifier": { "kind": "curve", "exponent": 0 } """, "value.range @ routes[0].modifier.exponent")]
	[InlineData(""" "modifier": { "kind": "custom", "type": "mouseAssist", "values": {} } """,
		"modifier.custom.unknown @ routes[0].modifier")]
	[InlineData(""" "replaces": [] """, "replaces.unsupported @ routes[0].replaces")]
	public void AxisRoutes_AreChecked(string extra, string expected) =>
		Assert.Equal([expected], Problems(Json(AxisRoute(extra: "," + extra))));

	[Fact]
	public void CurvesThatReferToEachOther_AreReported() =>
		Assert.Contains("curve.cycle @ curves.a", Problems(Json(curves:
			"""
			"a": { "kind": "whenPressed", "buttons": [ { "kind": "key", "key": "A" } ], "pressed": { "kind": "ref", "curve": "b" } },
			"b": { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "modifier": { "kind": "ref", "curve": "a" } }
			""")));

	[Fact]
	public void FineAxis_IsReplacedCompletelyOrNotAtAll()
	{
		const string fine =
			"""
			{ "kind": "fineAxis", "id": "pitch", "layer": "main", "fineScale": 0.05,
			  "source": { "kind": "axis", "device": "stick", "axis": "y" },
			  "coarse": { "output": "vjoy", "axis": "y" }, "fine": { "output": "vjoy", "axis": "ry" } }
			""";
		const string layer = """{ "id": "landing" }""";

		Assert.Equal(["axis.half-override @ layers[1]"],
			Problems(Json(string.Join(",", fine, AxisRoute("a", "landing", "x", "y")), layer)));
		Assert.Empty(Problems(Json(
			string.Join(",", fine, AxisRoute("a", "landing", "x", "y"), AxisRoute("b", "landing", "z", "ry")), layer)));
	}

	[Fact]
	public void OutputCapacity_IsChecked() =>
		Assert.Equal(["output.button @ routes[0].target.button"],
			Problems(Json(ButtonRoute.Replace("\"output\": \"vjoy\", \"button\": 1", "\"output\": \"vjoy\", \"button\": 17"))));

	[Fact]
	public void UnassignedDevice_CanBeEditedButNotUsed()
	{
		var profile = Load(Json(ButtonRoute));
		profile = profile with { Devices = profile.Devices.SetItem("stick", new() { Name = "Right stick" }) };

		Assert.Equal(ProblemSeverity.Warning, Assert.Single(ProfileValidator.Validate(profile)).Severity);
		var ids = DeviceMatching.AssignIds(profile.Devices, DeviceMatching.Windows);
		Assert.Equal("device.no-identity",
			Assert.Single(Assert.Throws<ProfileException>(() => ProfileCompiler.Compile(profile, ids)).Problems).Code);
	}

	[Fact]
	public void DeviceOfAnotherSystem_IsFoundByProduct()
	{
		var product = Guid.Parse("00000001-0000-0000-0000-504944564944");
		var devices = ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("stick", new()
		{
			Identities = ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(DeviceMatching.Windows, new()
			{
				ProductName = "Stick", ProductGuid = product, InstanceGuid = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000000"),
			}),
		});

		var declared = Assert.Single(DeviceMatching.Declare(devices,
			DeviceMatching.AssignIds(devices, DeviceMatching.Linux), DeviceMatching.Linux));

		Assert.Equal(product, declared.Identity.ProductGuid);
		Assert.Equal(Guid.Empty, declared.Identity.InstanceGuid);
	}
}
