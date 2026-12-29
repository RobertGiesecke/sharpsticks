using System.Globalization;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>"replaces" and "blocks" in a profile: the checks, the report for the editor, and that both agree with the runtime.</summary>
public sealed class ProfileOverrideTests
{
	private const string Layers =
		"""{ "id": "a", "name": "Landing" }, { "id": "b", "base": "a" }, { "id": "c" }""";

	private static string[] Problems(string routes, string layers = Layers) =>
		[..ProfileValidator.Validate(Load(Json(routes, layers))).Select(static problem => $"{problem.Severity} {problem.Code} @ {problem.Path}")];

	private static string Replacing(string id, string layer, string replaces, string target = "x") =>
		AxisRoute(id, layer, "x", target, $$""", "replaces": [ {{replaces}} ]""");

	[Theory]
	[InlineData(""" "roll" """)]
	[InlineData("")]
	[InlineData(""" "ROLL" """)]
	public void Replaces_AcceptsInheritedRoutesOrNone(string replaces) =>
		Assert.Empty(Problems(string.Join(",", AxisRoute(), Replacing("new", "b", replaces))));

	[Fact]
	public void Replaces_IsChecked()
	{
		Assert.Equal(["Error route.replaces.unknown @ routes[1].replaces[0]"],
			Problems(string.Join(",", AxisRoute(), Replacing("new", "a", "\"nope\""))));
		Assert.Equal(["Error route.replaces.not-inherited @ routes[1].replaces[0]"],
			Problems(string.Join(",", AxisRoute(), Replacing("new", "a", "\"new\""))));
		Assert.Equal(["Error route.replaces.not-inherited @ routes[1].replaces[0]"],
			Problems(string.Join(",", AxisRoute(layer: "c"), Replacing("new", "a", "\"roll\""))));
		Assert.Equal(["Error route.replaces.twice @ routes[1].replaces[1]"],
			Problems(string.Join(",", AxisRoute(), Replacing("new", "a", "\"roll\", \"Roll\""))));
		Assert.Equal(["Error route.replaces.twice @ routes[2].replaces[0]"],
			Problems(string.Join(",", AxisRoute(), Replacing("n1", "a", "\"roll\""), Replacing("n2", "a", "\"roll\"", "y"))));
		Assert.Equal(["Warning route.replaces.gone @ routes[2].replaces[0]"],
			Problems(string.Join(",", AxisRoute(), Replacing("n1", "a", "\"roll\""), Replacing("n2", "b", "\"roll\"", "y"))));
	}

	[Fact]
	public void Replaces_SaysWhichModeIsMeant() =>
		Assert.Equal("'Landing' overrides one of its own routes. Only inherited ones can be named here.",
			Assert.Single(ProfileValidator.Validate(Load(Json(Replacing("new", "a", "\"new\""), Layers)))).Message);

	[Theory]
	[InlineData(""" "route": "roll" """)]
	[InlineData(""" "route": "roll", "output": "value", "value": -0.5 """)]
	[InlineData(""" "axis": { "kind": "axis", "device": "stick", "axis": "x" }, "output": "keep" """)]
	[InlineData(""" "button": { "kind": "button", "device": "stick", "button": 1 } """)]
	[InlineData(""" "route": "roll", "output": "value" """, "value.missing @ layers[1].blocks[0]")]
	[InlineData(""" "route": "roll", "output": "value", "value": 2 """, "value.range @ layers[1].blocks[0].value")]
	[InlineData(""" "route": "roll", "output": "min", "value": 0 """, "value.unexpected @ layers[1].blocks[0].value")]
	[InlineData(""" "route": "own" """, "block.route.not-inherited @ layers[1].blocks[0].route")]
	[InlineData(""" "route": "roll", "button": { "kind": "button", "device": "stick", "button": 1 } """, "block.target @ layers[1].blocks[0]")]
	[InlineData("", "block.target @ layers[1].blocks[0]")]
	[InlineData(""" "button": { "kind": "button", "device": "nope", "button": 1 } """, "device.unknown @ layers[1].blocks[0].button.device")]
	public void Blocks_AreChecked(string block, string? expected = null) =>
		Assert.Equal(expected is null ? [] : [$"Error {expected}"],
			Problems(string.Join(",", AxisRoute(), AxisRoute("own", "a", "y", "y")), $$"""{ "id": "a", "blocks": [ { {{block}} } ] }"""));

	[Fact]
	public void OverrideOfAWholeFineAxis_IsNoHalfOverride()
	{
		const string fine =
			"""
			{ "kind": "fineAxis", "id": "pitch", "layer": "main", "fineScale": 0.05,
			  "source": { "kind": "axis", "device": "stick", "axis": "y" },
			  "coarse": { "output": "vjoy", "axis": "y" }, "fine": { "output": "vjoy", "axis": "ry" } }
			""";
		Assert.Empty(Problems(string.Join(",", fine, Replacing("new", "a", "\"pitch\"", "y"))));
		Assert.Contains("Error axis.half-override @ layers[1]", Problems(string.Join(",", fine, Replacing("new", "a", "", "y"))));
	}

	[Fact]
	public void Report_NamesEveryReason_NearestFirst()
	{
		var document = ProfileJson.Parse(Json(
			string.Join(",", AxisRoute(), AxisRoute("mid", "a", "x", "y"), Replacing("near", "b", "\"mid\"")),
			"""{ "id": "a" }, { "id": "b", "base": "a", "blocks": [ { "route": "roll" } ] }"""));

		var report = LayerReport.For(document, document.Layers!.Value[2]);

		Assert.Equal(["b", "a", "main"], report.Ancestry.Select(static layer => layer.Id));
		Assert.Equal(
			[
				"near: ",
				"mid: 0 Replaced by near",
				"roll: 0 RouteBlocked by , 0 OutputAxisTaken by near, 1 SameSource by mid",
			],
			report.Routes.Select(static status =>
				$"{status.Route.Id}: {string.Join(", ", status.HiddenBy.Select(static reason => $"{reason.Distance} {reason.Kind} by {reason.By?.Id}"))}"));
	}

	[Fact]
	public void SingleZone_CanBeReplaced()
	{
		using var rig = new Rig(Json(
			"""
			{ "kind": "zones", "id": "z", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" },
			  "zones": [ { "id": "z1", "min": 0.4, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } },
			             { "id": "z2", "min": 0.4, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } } ] },
			{ "kind": "button", "id": "new", "layer": "a", "replaces": [ "z1" ], "source": { "kind": "button", "device": "stick", "button": 1 },
			  "target": { "kind": "outputButton", "output": "vjoy", "button": 3 } }
			""",
			Layers + """, { "id": "d", "blocks": [ { "route": "z" } ] }""", Holds("a", "d")));
		rig.Stick.SetAxisValue(Axis.X, 0.8);
		rig.Runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("12", rig.Pressed());
		rig.Stick.PressButton(7);
		rig.Runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("2", rig.Pressed());
		rig.Stick.PressButton(8);
		rig.Runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("", rig.Pressed());
	}

	/// <summary>The editor shows the report, the game gets the runtime. They have to be the same for any profile.</summary>
	[Fact]
	public void Report_AgreesWithTheRuntime()
	{
		var random = new Random(7);
		var compared = 0;
		for (var round = 0; round < 400; round++)
		{
			var json = RandomProfile(random);
			var profile = Load(json);
			if (ProfileValidator.Validate(profile).Any(static problem => problem.Severity == ProblemSeverity.Error))
			{
				continue;
			}

			compared++;
			using var rig = new Rig(json);
			foreach (var (layer, hold) in ((string, int)[])[("main", 0), ("a", 6), ("b", 7), ("c", 8)])
			{
				for (var button = 1; button <= 8; button++)
				{
					rig.Stick.SetButtonState(button, button <= 3 || button == hold);
				}

				foreach (var axis in (ReadOnlySpan<Axis>)[Axis.X, Axis.Y, Axis.Z])
				{
					rig.Stick.SetAxisValue(axis, 1.0);
				}

				rig.Runtime.ProcessWithDefaultFrameTime();
				var active = LayerReport.For(profile.Document, profile.Document.Layers!.Value.Single(other => other.Id == layer)).Routes
					.Where(static status => status.IsActive)
					.ToList();
				var working = active.Select(static status => status.Route).ToList();
				// All axes are at their upper end, where the zones are.
				var buttons = working.OfType<ButtonRouteDto>().Select(static route => route.Target).Concat(active.Select(static status => status.Zone?.Target))
					.OfType<OutputButtonTargetDto>().Select(static target => target.Button);
				Assert.True(string.Concat(buttons.Distinct().Order()) == rig.Pressed(), $"{layer}: {json}");
				foreach (var route in working.OfType<AxisRouteDto>())
				{
					Assert.True(Math.Abs(route.Scale!.Value - rig.Output.GetAxisValue(route.Target.Axis)) < 0.001, $"{layer}, {route.Id}: {json}");
				}
			}
		}

		Assert.True(compared > 100, $"Only {compared} valid profiles.");
	}

	private static string RandomProfile(Random random)
	{
		string[] layers = ["main", "a", "b", "c"];
		string[] axes = ["x", "y", "z"];
		var routes = new List<string>();
		var parents = new Dictionary<string, string[]> { ["main"] = [], ["a"] = ["main"], ["b"] = ["a", "main"], ["c"] = ["main"] };
		var homes = new List<(string Id, string Layer)>();
		foreach (var layer in layers)
		{
			for (var count = random.Next(1, 5); count > 0; count--)
			{
				var id = $"r{homes.Count}";
				var inherited = homes.Where(home => parents[layer].Contains(home.Layer)).Select(static home => home.Id).ToArray();
				var replaces = random.Next(3) switch
				{
					0 when inherited.Length > 0 => $", \"replaces\": [ \"{inherited[random.Next(inherited.Length)]}\" ]",
					1 => ", \"replaces\": []",
					_ => "",
				};
				routes.Add(random.Next(5) == 0
					? $$"""
					  { "kind": "zones", "id": "{{id}}", "layer": "{{layer}}"{{replaces}},
					    "source": { "kind": "axis", "device": "stick", "axis": "{{axes[random.Next(3)]}}" },
					    "zones": [ {{string.Join(", ", Enumerable.Range(0, random.Next(1, 3)).Select(number => Zone($"{id}-{number}")))}} ] }
					  """
					: random.Next(2) == 0
					? AxisRoute(id, layer, axes[random.Next(3)], axes[random.Next(3)],
						string.Create(CultureInfo.InvariantCulture, $", \"scale\": {(homes.Count + 1) * 0.05:0.00}{replaces}"))
					: $$"""
					  { "kind": "button", "id": "{{id}}", "layer": "{{layer}}"{{replaces}},
					    "source": { "kind": "button", "device": "stick", "button": {{random.Next(1, 4)}} },
					    "target": { "kind": "outputButton", "output": "vjoy", "button": {{random.Next(1, 7)}} } }
					  """);
				homes.Add((id, layer));
			}
		}

		return Json(string.Join(",", routes), string.Join(",", layers.Skip(1).Select(Layer)), Holds("a", "b", "c"));

		// Half of them have no output.
		string Zone(string id) =>
			$$"""{ "id": "{{id}}", "min": 0.4, "max": 1{{(random.Next(2) == 0 ? "" : $$""", "target": { "kind": "outputButton", "output": "vjoy", "button": {{random.Next(1, 7)}} }""")}} }""";

		string Layer(string layer)
		{
			var inherited = homes.Where(home => parents[layer].Contains(home.Layer)).Select(static home => home.Id).ToArray();
			var block = random.Next(4) switch
			{
				0 => $"{{ \"route\": \"{inherited[random.Next(inherited.Length)]}\" }}",
				1 => $"{{ \"axis\": {{ \"kind\": \"axis\", \"device\": \"stick\", \"axis\": \"{axes[random.Next(3)]}\" }} }}",
				2 => $"{{ \"button\": {{ \"kind\": \"button\", \"device\": \"stick\", \"button\": {random.Next(1, 4)} }} }}",
				_ => "",
			};
			return $$"""
			         { "id": "{{layer}}"{{(layer == "b" ? ", \"base\": \"a\"" : "")}}, "hideSameSource": {{(random.Next(3) > 0 ? "true" : "false")}},
			           "hideSameTarget": {{(random.Next(3) == 0 ? "true" : "false")}}, "blocks": [ {{block}} ] }
			         """;
		}
	}

	/// <summary>The last buttons hold the layers. A later one wins.</summary>
	private static string Holds(params string[] layers) => string.Join(",", layers.Select((layer, index) =>
		$$"""
		{ "kind": "hold", "id": "hold-{{layer}}", "layer": "{{layer}}",
		  "source": { "kind": "button", "device": "stick", "button": {{9 - layers.Length + index}} } }
		"""));

	private sealed class Rig : IDisposable
	{
		private readonly FakeDeviceManager _Fakes = new();

		public Rig(string json)
		{
			Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
			var output = _Fakes.AddOutputDevice();
			foreach (var axis in (ReadOnlySpan<Axis>)[Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz])
			{
				output.AddAxis(axis);
			}

			Output = output.AddButtons(16).Build();
			var profile = Load(json);
			var compiled = ProfileCompiler.Compile(profile, DeviceMatching.AssignIds(profile.Devices, DeviceMatching.Windows));
			Runtime = _Fakes.BuildRuntime(new()
			{
				Name = "test",
				ConnectedDevices = _Fakes.InputDevices,
				MainLayer = compiled.MainLayer,
				Layers = compiled.Layers,
				Routes = compiled.Routes,
			});
		}

		public FakeJoystickDevice Stick { get; }
		public FakeOutputDevice Output { get; }
		public IFakesOutputRuntimeContext Runtime { get; }

		public string Pressed() => string.Concat(Enumerable.Range(1, 16).Where(Output.GetButtonState));

		public void Dispose()
		{
			Runtime.Dispose();
			_Fakes.Dispose();
		}
	}
}
