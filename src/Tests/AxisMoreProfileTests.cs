using System.Text.Json.Nodes;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Everything in AxisMore.cs: as a profile, as a script, and as an import of both, the same numbers each time.</summary>
public sealed class AxisMoreProfileTests
{
	private const string X = """{ "kind": "axis", "device": "stick", "axis": "x" }""";
	private const string Y = """{ "kind": "axis", "device": "stick", "axis": "y" }""";

	private static string Button(int button) => $$"""{ "kind": "button", "device": "stick", "button": {{button}} }""";
	private static string Pressed(int button) => $$"""{ "kind": "outputButton", "output": "vjoy", "button": {{button}} }""";
	private static string Shaped(string modifier) => $$"""{ "kind": "axis", "id": "r", "layer": "main", "source": {{X}}, "target": { "output": "vjoy", "axis": "x" }, "modifier": {{modifier}} }""";
	private static string Read(string id) => $$"""{ "kind": "axis", "id": "r", "layer": "main", "source": { "kind": "computed", "source": "{{id}}" }, "target": { "output": "vjoy", "axis": "x" } }""";

	private const string Points = """{ "kind": "points", "points": [{ "in": -1, "out": -0.8 }, { "in": 0.25, "out": 0.1 }, { "in": 1, "out": 1 }], "rounded": true }""";
	private const string OneSide = """{ "kind": "points", "points": [{ "in": 0, "out": 0.05 }, { "in": 1, "out": 0.7 }], "sameOnBothSides": true }""";

	/// <param name="routes">The routes of the profile.</param>
	/// <param name="root">Properties of the profile itself, in place of those that it has.</param>
	private static LoadedProfile Profile(string routes, string? root = null)
	{
		var profile = JsonNode.Parse(Json(routes))!.AsObject();
		foreach (var (name, value) in JsonNode.Parse($"{{ {root} }}")!.AsObject().ToArray())
		{
			profile[name] = value?.DeepClone();
		}

		return Load(profile.ToJsonString());
	}

	private static CompiledProfile Compile(LoadedProfile profile) => ProfileCompiler.Compile(profile, new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All);

	/// <summary>What an import can keep, with the ids of this test.</summary>
	private static string Kept(ProfileDocument document)
	{
		var text = JsonNode.Parse(ProfileJson.Write(document))!.ToJsonString();
		Rename(document.Devices?.Keys, "stick");
		Rename(document.Outputs?.Keys, "vjoy");
		foreach (var id in document.Computed?.Keys ?? [])
		{
			// It can be called like its type.
			text = text.Replace($"\"source\":\"{id}\"", "\"source\":\"c\"", StringComparison.Ordinal);
		}

		Rename(document.NamedSettings?.Keys, "s");
		var all = JsonNode.Parse(text)!.AsObject();
		var kept = new JsonObject
		{
			["routes"] = new JsonArray([..all["routes"]!.AsArray().Select(static route => Without(route, "id", "name"))]),
			["computed"] = new JsonArray([..(all["computed"]?.AsObject() ?? []).Select(static entry => Without(entry.Value, "name", "isListed"))]),
			["settings"] = new JsonArray([..(all["namedSettings"]?.AsObject() ?? []).Select(static entry => entry.Value!["values"]!.DeepClone())]),
			["ends"] = all["devices"]!["stick"]!["axes"]?["x"]?["ends"]?.DeepClone(),
			["atStart"] = all["outputs"]!["vjoy"]!["atStart"]?.DeepClone(),
		};
		return Sorted(kept)!.ToJsonString();

		void Rename(IEnumerable<string>? ids, string name)
		{
			foreach (var id in ids ?? [])
			{
				text = text.Replace($"\"{id}\"", $"\"{name}\"", StringComparison.Ordinal);
			}
		}

		static JsonNode Without(JsonNode? node, params string[] names)
		{
			var item = node!.DeepClone().AsObject();
			foreach (var name in names)
			{
				item.Remove(name);
			}

			// The ids of zones are made by the import.
			foreach (var zone in item["zones"]?.AsArray() ?? [])
			{
				zone!.AsObject().Remove("id");
				zone.AsObject().Remove("name");
			}

			return item;
		}

		static JsonNode? Sorted(JsonNode? node) => node switch
		{
			JsonObject item => new JsonObject(item.OrderBy(static entry => entry.Key, StringComparer.Ordinal).Select(static entry => KeyValuePair.Create(entry.Key, Sorted(entry.Value)))),
			JsonArray items => new JsonArray([..items.Select(Sorted)]),
			_ => node?.DeepClone(),
		};
	}

	public static TheoryData<string, string?, string> Kinds => new()
	{
		{ Shaped(Points), null, "new PointsCurve" },
		{ Shaped(OneSide), null, "SameOnBothSides = true" },
		{ Shaped($$"""{ "kind": "roundDeadzone", "other": {{Y}}, "inner": 0.15, "outer": 0.9 }"""), null, "new RoundDeadzone" },
		{ Shaped($$"""{ "kind": "trim", "hold": {{Button(1)}}, "more": {{Button(2)}}, "less": {{Button(3)}}, "reset": {{Button(4)}}, "perPress": 0.05, "perSecond": 0.5, "changeMs": 150 }"""), null, "new Trim" },
		{ Shaped($$"""{ "kind": "chain", "steps": [{ "kind": "roundDeadzone", "other": {{Y}} }, {{Points}}, { "kind": "trim", "hold": {{Button(1)}} }] }"""), null, "new PointsCurve" },
		{ $$"""{ "kind": "steps", "id": "r", "layer": "main", "source": {{X}}, "more": {{Pressed(1)}}, "less": { "kind": "key", "key": "A" }, "every": 0.1, "margin": 0.02, "pulseMs": 40 }""", null, ".RouteSteps(" },
		{ $$"""{ "kind": "steps", "id": "r", "layer": "main", "source": {{X}}, "more": {{Pressed(1)}}, "settings": "s" }""", """ "namedSettings": { "s": { "name": "Slow", "type": "zoneSettings", "values": { "pulseMs": 400 } } } """, ".RouteSteps(" },
		{ $$"""{ "kind": "zones", "id": "r", "layer": "main", "source": {{X}}, "zones": [{ "id": "z", "min": 0.2, "max": 0.5, "target": {{Pressed(1)}}, "from": "below" }] }""", null, "ZoneEntry.FromBelow" },
		{
			$$"""{ "kind": "button", "id": "r", "layer": "main", "source": { "kind": "computed", "source": "c" }, "target": {{Pressed(1)}} }""",
			$$""" "computed": { "c": { "type": "axisZone", "settings": { "axis": {{X}}, "min": 0.2, "max": 0.5, "from": "above" } } } """, "ZoneEntry.FromAbove"
		},
		{ Read("c"), $$""" "computed": { "c": { "type": "movedAxis", "settings": { "axis": {{Y}}, "start": -0.9, "min": -0.9, "max": 0.5, "perSecond": 0.25, "reset": {{Button(4)}} } } } """, "new MovedAxis" },
		{ Read("c"), $$""" "computed": { "c": { "type": "movedAxis", "settings": { "more": {{Button(1)}}, "less": {{Button(2)}} } } } """, "new MovedAxis" },
		{ Merged("fartherFromCenter"), null, "MergeMode.FartherFromCenter" },
		{ Merged("closerToCenter"), null, "MergeMode.CloserToCenter" },
		{ AxisRoute(), """ "outputs": { "vjoy": { "deviceId": 1, "buttonCount": 16, "axes": ["x", "y"], "atStart": { "x": -1, "y": 0.5 } } } """, "AtStart =" },
		{
			AxisRoute(), """
			"devices": { "stick": { "name": "Right stick", "axes": { "x": { "ends": { "min": -0.9, "max": 0.95, "rest": 0.01 } } }, "identities": {
			"windows": { "productName": "Stick", "productGuid": "00000001-0000-0000-0000-504944564944" }, "linux": { "productName": "Stick", "productGuid": "00000001-0000-0000-0000-504944564944" } } } }
			""", ".WithEnds(-0.9, 0.01, 0.95)"
		},
	};

	private static string Merged(string mode) =>
		$$"""{ "kind": "mergedAxis", "id": "r", "layer": "main", "first": { "source": {{X}} }, "second": { "source": {{Y}} }, "mode": "{{mode}}", "target": { "output": "vjoy", "axis": "x" } }""";

	[Theory]
	[MemberData(nameof(Kinds))]
	public void ItIsTheSame_InAProfile_InAScript_AndAfterAnImport(string routes, string? root, string inScript)
	{
		var profile = Profile(routes, root);
		Assert.DoesNotContain(ProfileValidator.Validate(profile, CustomTypes.All), static found => found.Severity == ProblemSeverity.Error);
		var compiled = Compile(profile);
		var expected = Kept(profile.Document);
		Assert.Equal(expected, Kept(ProfileExporter.Export(new() { Name = "again", CustomTypes = CustomTypes.All, Routes = compiled.Routes, AtStart = compiled.AtStart }).Document));

		var script = ProfileScript.Export(profile, CustomTypes.All, "1.2.3").Text;
		Assert.Contains(inScript, script, StringComparison.Ordinal);
		var ran = CompiledScript.Run(script);
		Assert.Equal(expected, Kept(ProfileExporter.Export(new() { Name = "again", CustomTypes = CustomTypes.All, Routes = ran.Routes, AtStart = ran.AtStart }).Document));
	}

	/// <summary>The names that the page sends while somebody drags something.</summary>
	[Fact]
	public void EachOne_CanBeTuned()
	{
		var profile = Profile(Shaped($$"""{ "kind": "chain", "steps": [{ "kind": "roundDeadzone", "other": {{Y}} }, {{Points}}, { "kind": "trim", "hold": {{Button(1)}} }] }""") + "," + Read("c").Replace("\"r\"", "\"m\"").Replace("\"x\"", "\"y\""),
			$$""" "computed": { "c": { "type": "movedAxis", "settings": { "axis": {{Y}} } } } """);
		var route = CurveTunes.OfRoute("r");

		var round = Assert.IsType<RoundDeadzoneDto>(With(CurveTunes.InsideStep(route, 0), new() { ["inner"] = 0.2, ["outer"] = 0.8 }));
		Assert.Equal((0.2, 0.8), (round.Inner, round.Outer));
		Assert.Null(CurveTunes.With(round, new Dictionary<string, double> { ["inner"] = 0.9 }, out _));

		var wanted = new PointCurveDto { Points = [new() { In = 0, Out = 0 }, new() { In = 0.5, Out = 0.1 }, new() { In = 0.75, Out = 0.2 }, new() { In = 1, Out = 0.9 }], SameOnBothSides = true };
		var points = Assert.IsType<PointCurveDto>(With(CurveTunes.InsideStep(route, 1), CurveTunes.ValuesOf(wanted)));
		Assert.Equal(wanted.Points.AsEnumerable(), points.Points);
		Assert.Equal((null, true), (points.Rounded, points.SameOnBothSides));
		Assert.Null(CurveTunes.With(points, new Dictionary<string, double> { ["in1"] = 0.8 }, out var refusal));
		Assert.Equal("curve.value", refusal.Code);

		var trim = Assert.IsType<TrimDto>(With(CurveTunes.InsideStep(route, 2), new() { ["perPress"] = 0.1, ["perSecond"] = 2, ["changeMs"] = 0 }));
		Assert.Equal((0.1, 2.0, 0.0), (trim.PerPress, trim.PerSecond, trim.ChangeMs));
		Assert.NotNull(trim.Hold);

		With(CurveTunes.OfAxis("c"), new() { ["start"] = -0.5, ["min"] = -0.5, ["max"] = 0.5, ["perSecond"] = 3 });

		ModifierDto With(string id, Dictionary<string, double> values)
		{
			var found = CurveTunes.Find(profile.Document, id);
			Assert.NotNull(found);
			var changed = CurveTunes.With(found, values, out var why);
			Assert.True(changed is not null, why.Message);
			Assert.NotNull(ProfileCompiler.CompileTuned(profile, new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All, id, changed));
			return changed;
		}
	}

	[Fact]
	public void TheCurveThatIsThere_BecomesPoints_AndStaysAsItWas()
	{
		var curve = PointEdits.From(new() { Exponent = 1.8, LinearShare = 0.2, Saturation = 0.9 });
		Assert.InRange(curve.Points.Length, 2, 12);
		var plain = Curves.ToCurve(new() { Exponent = 1.8, LinearShare = 0.2, Saturation = 0.9 });
		for (var x = -1.0; x <= 1.0; x += 0.05)
		{
			Assert.Equal(Curves.Runtime(plain).Apply(x, null!, ApplyMode.Peek), PointEdits.Read(curve, x), 0.02);
		}
	}

	[Fact]
	public void Points_StayInOrder_AndBothSidesComeBack()
	{
		var curve = new PointCurveDto { Points = [new() { In = -1, Out = -1 }, new() { In = 0, Out = 0 }, new() { In = 1, Out = 1 }] };
		Assert.Equal(0.999, PointEdits.Move(curve, 1, 3.0, 0.5).Points[1].In);
		Assert.Equal(-1.0, PointEdits.Move(curve, 1, 0.0, -7.0).Points[1].Out);
		Assert.Equal(1, PointEdits.Add(curve, -0.5, 0.0)!.Value.Index);
		Assert.Null(PointEdits.Add(curve, 0.0, 0.5));

		var same = PointEdits.WithBothSides(PointEdits.Move(curve, 2, 1.0, 0.6), true);
		Assert.Equal([(0.0, 0.0), (1.0, 0.6)], same.Points.Select(static point => (point.In, point.Out)));
		Assert.Equal([(-1.0, -0.6), (0.0, 0.0), (1.0, 0.6)], PointEdits.WithBothSides(same, false).Points.Select(static point => (point.In, point.Out)));
		Assert.Equal(2, PointEdits.Remove(same, 0).Points.Length);
	}
}
