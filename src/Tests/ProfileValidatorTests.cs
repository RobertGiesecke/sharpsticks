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
	[InlineData("""{ "id": "a", "blocks": [ { "route": "roll" } ] }""", "block.route.unknown @ layers[1].blocks[0].route")]
	public void Layers_AreChecked(string layers, string expected) =>
		Assert.Contains(expected, Problems(Json(layers: layers)));

	[Theory]
	[InlineData(""" "modifier": { "kind": "ref", "curve": "nope" } """, "curve.unknown @ routes[0].modifier.curve")]
	[InlineData(""" "modifier": { "kind": "curve", "exponent": 0 } """, "value.range @ routes[0].modifier.exponent")]
	[InlineData(""" "modifier": { "kind": "custom", "type": "mouseAssist", "values": {} } """,
		"modifier.custom.unknown @ routes[0].modifier")]
	[InlineData(""" "replaces": [ "nope" ] """, "route.replaces.unknown @ routes[0].replaces[0]")]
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
		const string layer = """{ "id": "landing" }""";

		Assert.Equal(["axis.half-override @ layers[1]"],
			Problems(Json(string.Join(",", FineAxis, AxisRoute("a", "landing", "x", "y")), layer)));
		Assert.Empty(Problems(Json(
			string.Join(",", FineAxis, AxisRoute("a", "landing", "x", "y"), AxisRoute("b", "landing", "z", "ry")), layer)));
	}

	private const string FineAxis =
		"""
		{ "kind": "fineAxis", "id": "pitch", "layer": "main", "fineScale": 0.05,
		  "source": { "kind": "axis", "device": "stick", "axis": "y" },
		  "coarse": { "output": "vjoy", "axis": "y" }, "fine": { "output": "vjoy", "axis": "ry" } }
		""";

	private static string FineAxisWith(string settings) => FineAxis.Replace("\"fineScale\": 0.05,", $"\"fineScale\": 0.05, {settings},", StringComparison.Ordinal);

	private const string CoarseTakesOver = "\"overflow\": \"coarseTakesOver\"";
	private const string WithLever = """ "switchAxes": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "x" } } ] """;

	[Fact]
	public void FineAxis_ThatGivesLargerValuesToTheCoarseOutput_NeedsALever()
	{
		var problem = Assert.Single(ProfileValidator.Validate(Load(Json(FineAxisWith(CoarseTakesOver)))));
		Assert.Equal((ProblemSeverity.Warning, "routes[0].overflow", "This has no effect without a lever."), (problem.Severity, problem.Path, problem.Message));

		Assert.Empty(Problems(Json(FineAxisWith($"{CoarseTakesOver}, {WithLever}"))));
		Assert.Empty(Problems(Json(FineAxisWith("\"overflow\": \"stopAtEnd\""))));
	}

	[Theory]
	[InlineData("\"stateful\": true", null)]
	[InlineData("\"stateful\": true, \"offsetFadeStart\": 0.9", null)]
	[InlineData("\"stateful\": true, \"offsetFadeEnd\": 0.9", "offsetFadeEnd")]
	[InlineData("\"stateful\": true, \"offsetFadeStart\": 0.8, \"offsetFadeEnd\": 0.8", "offsetFadeStart")]
	[InlineData("\"stateful\": true, \"offsetFadeStart\": 1, \"offsetFadeEnd\": 1", null)]
	[InlineData("\"offsetFadeEnd\": 0.9", null)]
	public void ABlend_ThatHolds_SaysThatItDoesntFade(string settings, string? field)
	{
		var problems = Problems(Json(AxisRoute(extra:
			$$""", "modifier": { "kind": "blended", {{settings}}, "normal": { "kind": "curve" }, "precision": { "kind": "curve" }, "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } } ] }""")));
		Assert.Equal(field is null ? [] : [$"blend.no-fade @ routes[0].modifier.{field}"], problems);
	}

	[Fact]
	public void FineAxis_SaysInItsFileOnlyWhatWasChosen()
	{
		var plain = ProfileJson.Write(ProfileJson.Parse(Json(FineAxisWith(WithLever))));
		Assert.DoesNotContain("overflow", plain, StringComparison.OrdinalIgnoreCase);

		var chosen = ProfileJson.Write(ProfileJson.Parse(Json(FineAxisWith($"{CoarseTakesOver}, {WithLever}"))));
		Assert.Contains(CoarseTakesOver, chosen, StringComparison.Ordinal);
		Assert.Equal(chosen, ProfileJson.Write(ProfileJson.Parse(chosen)));
	}

	[Fact]
	public void FineAxis_IsHiddenAsAWholeByItsOwnSource()
	{
		var routes = string.Join(",", FineAxis, AxisRoute("a", "landing", "y", "y"));

		Assert.Empty(Problems(Json(routes, """{ "id": "landing" }""")));
		Assert.Equal(["axis.half-override @ layers[1]"],
			Problems(Json(routes, """{ "id": "landing", "hideSameSource": false }""")));
	}

	[Fact]
	public void FineAxis_ReplacedInABaseLayer_IsGoneAboveIt() =>
		Assert.Empty(Problems(Json(
			string.Join(",", FineAxis, AxisRoute("a", "l1", "x", "y"), AxisRoute("b", "l1", "z", "ry"), AxisRoute("c", "l2", "x", "y")),
			"""{ "id": "l1" }, { "id": "l2", "base": "l1" }""")));

	[Fact]
	public void HalfOverride_IsReportedOnlyWhereItHappens() =>
		Assert.Equal(["axis.half-override @ layers[1]"],
			Problems(Json(string.Join(",", FineAxis, AxisRoute("a", "l1", "x", "y")),
				"""{ "id": "l1" }, { "id": "l2", "base": "l1" }""")));

	[Fact]
	public void Packages_AreCheckedAndNamedByCustomModifiers()
	{
		var json = Json(AxisRoute(extra: """, "modifier": { "kind": "custom", "type": "smooth", "package": "other", "values": {} }"""))
			.Replace("\"name\": \"Test profile\",",
				"""
				"packages": [ { "id": "Demo.Smooth", "version": "1.2.3-beta.1" }, { "id": "demo.smooth", "version": "[1.0,2.0)" },
				  { "id": "a\"b", "version": "1.0.0" } ],
				""");

		Assert.Equal(
			[
				"id.duplicate @ packages[1].id", "package.version @ packages[1].version", "package.id @ packages[2].id",
				"modifier.custom.unknown @ routes[0].modifier",
				"package.unknown @ routes[0].modifier.package",
			],
			Problems(json));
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
