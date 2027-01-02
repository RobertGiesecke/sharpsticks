using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>The place of a problem in the words of the page, for every kind of path that the checks of a profile write.</summary>
public sealed class ProblemPlaceTests
{
	private const string Blend =
		""", "modifier": { "kind": "blended", "normal": { "kind": "curve", "exponent": 2 }, "precision": { "kind": "ref", "curve": "slow" }, "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } } ] }""";

	private const string Zones =
		"""
		{ "kind": "zones", "id": "steps", "layer": "landing", "source": { "kind": "axis", "device": "stick", "axis": "z" }, "zones": [
		  { "id": "low", "min": -1, "max": 0, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } },
		  { "id": "high", "min": 0, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } } ] }
		""";

	// A tap is three actions in the file and one step on the page.
	private const string Tap = """{ "kind": "press", "output": "vjoy", "button": 4 }, { "kind": "wait", "durationMs": 25 }, { "kind": "release", "output": "vjoy", "button": 4 }""";

	private const string Macro =
		$$"""
		{ "kind": "macro", "id": "burst", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 2 },
		  "onPress": [ {{Tap}}, { "kind": "press", "output": "vjoy", "button": 99 } ],
		  "onRelease": [ { "kind": "custom", "type": "Fire", "values": { "count": 3 } } ] }
		""";

	private const string Landing =
		$$"""{ "id": "landing", "name": "Landing", "blocks": [ { "route": "roll" } ], "onActivated": [ {{Tap}}, { "kind": "press", "output": "vjoy", "button": 99 } ], "onDeactivated": [ { "kind": "release", "output": "vjoy", "button": 99 } ] }""";

	private static Workspace Work()
	{
		var routes = string.Join(", ", AxisRoute("roll", extra: Blend), Zones, Macro);
		var json = Json(routes, Landing + """, { "id": "gimbals", "name": "Gimbals", "base": "landing" }""",
				"""{ "kind": "hold", "id": "hold", "layer": "landing", "source": { "kind": "button", "device": "stick", "button": 5 } }""",
				""" "slow": { "kind": "curve", "name": "Slow", "max": 0.3 } """)
			.Replace("\"curves\": {", """
				"packages": [ { "id": "Some.Package", "version": "1.0.0" } ],
				"computed": {
				  "boost": { "name": "Boost", "type": "buttonState", "settings": { "button": { "kind": "button", "device": "stick", "button": 3 }, "how": "toggle" } },
				  "pull": { "name": "Pull of the stick", "type": "Pull", "settings": { "limit": 2 } } },
				"curves": {
				""");
		return new Workspace("test", 1, ProfileJson.Parse(json));
	}

	[Theory]
	// Routes: by input, output and mode, then the part.
	[InlineData("routes[0]", "{roll}")]
	[InlineData("routes[0].id", "{roll}")]
	[InlineData("routes[0].layer", "{roll}, mode")]
	[InlineData("routes[0].source.device", "{roll}, input")]
	[InlineData("routes[0].source.axis", "{roll}, input")]
	[InlineData("routes[0].source.program", "{roll}, input")]
	[InlineData("routes[0].source.condition", "{roll}, input")]
	[InlineData("routes[0].source.base", "{roll}, input")]
	[InlineData("routes[0].first.source.base", "{roll}, first input")]
	[InlineData("routes[0].switchAxes[0].source.base", "{roll}, switch 1")]
	[InlineData("routes[0].modifier.factors[0].source.base", "{roll}, lever")]
	[InlineData("routes[0].modifier.source.axis", "{roll}, curve, input")]
	[InlineData("routes[0].target.output", "{roll}, output")]
	[InlineData("routes[0].target.axis", "{roll}, output")]
	[InlineData("routes[0].scale", "{roll}, scale")]
	[InlineData("routes[0].offset", "{roll}, offset")]
	[InlineData("routes[0].sensitivity", "{roll}, sensitivity")]
	[InlineData("routes[0].replaces[1]", "{roll}, override")]
	[InlineData("routes[0].modifier", "{roll}, curve")]
	[InlineData("routes[0].modifier.curve", "{roll}, curve")]
	[InlineData("routes[0].modifier.exponent", "{roll}, curve, exponent")]
	[InlineData("routes[0].modifier.linearShare", "{roll}, curve, linear share")]
	[InlineData("routes[0].modifier.normal.max", "{roll}, curve, normal curve, max")]
	[InlineData("routes[0].modifier.precision.curve", "{roll}, curve, precision curve")]
	[InlineData("routes[0].modifier.factorCurve.saturation", "{roll}, curve, curve of the lever, saturation")]
	[InlineData("routes[0].modifier.factors[0].source.axis", "{roll}, lever")]
	[InlineData("routes[0].modifier.factors[1]", "{roll}, lever 2")]
	[InlineData("routes[0].modifier.factorLow", "{roll}, curve, factor low")]
	[InlineData("routes[0].modifier.pressed.curve", "{roll}, curve, while pressed")]
	[InlineData("routes[0].modifier.notPressed", "{roll}, curve, while not pressed")]
	[InlineData("routes[0].modifier.buttons[1].button", "{roll}, curve, button 2")]
	[InlineData("routes[0].modifier.values.strength", "{roll}, curve, strength")]
	[InlineData("routes[0].modifier.values.points[2].x", "{roll}, curve, points 3, x")]
	[InlineData("routes[0].modifier.package", "{roll}, curve, package")]
	[InlineData("routes[0].first.axis", "{roll}, first input")]
	[InlineData("routes[0].second.device", "{roll}, second input")]
	[InlineData("routes[0].coarse.axis", "{roll}, coarse output")]
	[InlineData("routes[0].fine.output", "{roll}, fine output")]
	[InlineData("routes[0].fineScale", "{roll}, fine scale")]
	[InlineData("routes[0].switchThreshold", "{roll}, switch threshold")]
	[InlineData("routes[0].hysteresis", "{roll}, hysteresis")]
	[InlineData("routes[0].fineDeadzone", "{roll}, fine deadzone")]
	[InlineData("routes[0].switchAxes[1].axis", "{roll}, switch 2")]
	[InlineData("routes[0].increase.button", "{roll}, output for more")]
	[InlineData("routes[0].decrease", "{roll}, output for less")]
	[InlineData("routes[1].zones[1]", "{steps}, zone 2")]
	[InlineData("routes[1].zones[1].min", "{steps}, zone 2, min")]
	[InlineData("routes[1].zones[0].target.button", "{steps}, zone 1, output")]
	[InlineData("routes[1].zones[0].pulseMs", "{steps}, zone 1, tap")]
	// The fourth action is the second step: the first three are one tap.
	[InlineData("routes[2].onPress[0].button", "{burst}, on press, step 1")]
	[InlineData("routes[2].onPress[2]", "{burst}, on press, step 1")]
	[InlineData("routes[2].onPress[3].button", "{burst}, on press, step 2")]
	[InlineData("routes[2].onRelease[0].values.count", "{burst}, on release, step 1, count")]
	[InlineData("routes[2].onRelease[0].package", "{burst}, on release, step 1, package")]
	// Modes.
	[InlineData("layers", "Modes")]
	[InlineData("layers[1]", "Landing")]
	[InlineData("layers[1].id", "Landing")]
	[InlineData("layers[2].base", "Gimbals, parent")]
	[InlineData("layers[1].blocks[0].route", "Landing, block 1")]
	[InlineData("layers[1].blocks[0].axis", "Landing, block 1")]
	[InlineData("layers[1].blocks[0].value", "Landing, block 1")]
	[InlineData("layers[1].onActivated[0].button", "Landing, on entering, step 1")]
	[InlineData("layers[1].onActivated[3].button", "Landing, on entering, step 2")]
	[InlineData("layers[1].onActivated", "Landing, on entering")]
	[InlineData("layers[1].onDeactivated[0].output", "Landing, on leaving, step 1")]
	// The buttons of modes.
	[InlineData("layerControls[0]", "Button that switches to Landing")]
	[InlineData("layerControls[0].source.button", "Button that switches to Landing")]
	[InlineData("layerControls[0].layers[1]", "Button that switches to Landing")]
	// Curves, states and computed inputs by their names.
	[InlineData("curves.slow", "Curve Slow")]
	[InlineData("curves.slow.max", "Curve Slow, max")]
	[InlineData("curves.slow.values.points[0]", "Curve Slow, points 1")]
	[InlineData("computed.boost", "State Boost")]
	[InlineData("computed.boost.settings.button", "State Boost, button")]
	[InlineData("computed.boost.inverted", "State Boost, inverted")]
	[InlineData("computed.pull", "Computed input Pull of the stick")]
	[InlineData("computed.pull.settings.limit", "Computed input Pull of the stick, limit")]
	[InlineData("computed.pull.package", "Computed input Pull of the stick, package")]
	[InlineData("computed.pull.source", "Computed input Pull of the stick, input")]
	// Devices.
	[InlineData("devices.stick", "Device Right stick")]
	[InlineData("devices.stick.axes.z", "Device Right stick, axis Z")]
	[InlineData("devices.stick.axes.nope", "Device Right stick, axis “nope”")]
	[InlineData("devices.stick.axes.z.neutral.value", "Device Right stick, axis Z, rests at")]
	[InlineData("devices.stick.buttons.7", "Device Right stick, button 7")]
	[InlineData("devices.stick.hats.1", "Device Right stick, hat 1")]
	[InlineData("devices.stick.hats.1.directions.up", "Device Right stick, hat 1, direction up")]
	[InlineData("devices.pedals", "Device pedals")]
	[InlineData("outputs.vjoy", "Output device vjoy")]
	[InlineData("outputs.vjoy.deviceId", "Output device vjoy, device number")]
	[InlineData("outputs.vjoy.buttonCount", "Output device vjoy, number of buttons")]
	[InlineData("outputs.vjoy.buttonNames.40", "Output device vjoy, name of button 40")]
	[InlineData("outputs.vjoy.axisNames.rz", "Output device vjoy, name of axis Rz")]
	[InlineData("outputs.vjoy.whilePaused.x.value", "Output device vjoy, axis X while paused")]
	// The profile as a whole.
	[InlineData("activation", "Starts with a program")]
	[InlineData("activation.programs[1]", "Starts with a program, program 2")]
	[InlineData("activation.whenUnfocused", "Starts with a program, out of focus")]
	[InlineData("packages[0].version", "Extension Some.Package, version")]
	[InlineData("packages[0].id", "Extension Some.Package")]
	[InlineData("readBack[0].button", "Read back on purpose, mark 1")]
	[InlineData("readBack", "Read back on purpose")]
	[InlineData("id", "Profile, id")]
	[InlineData("formatVersion", "Profile, format version")]
	[InlineData("fileKind", "Profile, file kind")]
	[InlineData("deviceFile", "Profile, device file")]
	[InlineData("", "Profile")]
	// A place that isn't there anymore still has words.
	[InlineData("routes[40].source", "Profile, routes 41, input")]
	[InlineData("curves.gone", "Profile, curves, gone")]
	public void Words_NameThePlaceAsThePageDoes(string path, string words)
	{
		// A route is called as everywhere else where routes of all modes stand together.
		var work = Work();
		var text = new RouteText(work.Document);
		var routes = work.Document.Routes!.Value;
		words = words.Replace("{roll}", text.Title(routes[0])).Replace("{steps}", text.Title(routes[1])).Replace("{burst}", text.Title(routes[2]));
		Assert.Equal(words, ProblemPlace.Words(work, path));
	}

	[Fact]
	public void ARoute_IsNamedByItsInputOutputAndMode() => Assert.Equal("Right stick · X → Virtual stick 1 · X, Main, scale", ProblemPlace.Words(Work(), "routes[0].scale"));

	[Theory]
	[InlineData("layers[1].onActivated[3].button", "landing", "mode=landing")]
	[InlineData("routes[0].modifier.normal.max", "roll", "mode=main, route=roll")]
	[InlineData("routes[1].zones[0].min", "steps", "mode=landing, route=steps")]
	[InlineData("computed.boost.settings.button", "boost", "tab=Inputs, group=states, origin=BOOST")]
	[InlineData("computed.pull.settings.limit", "pull", "tab=Inputs, group=computed, origin=PULL")]
	[InlineData("devices.stick.axes.z", "stick", "tab=Devices, device=device/stick")]
	[InlineData("outputs.vjoy.buttonCount", "vjoy", "tab=Devices, device=output/vjoy")]
	[InlineData("curves.slow.max", "slow", "tab=Modifiers, modifier=slow")]
	[InlineData("layerControls[0].source", "hold", "mode=landing")]
	[InlineData("activation.programs[0]", null, "tab=Profile")]
	[InlineData("packages[0].version", null, "tab=Profile")]
	[InlineData("layers", null, "mode=main")]
	public void Of_LeadsToWhereThePageShowsIt(string path, string? id, string place)
	{
		var work = Work();
		var found = ProblemPlace.Of(work, new() { Severity = ProblemSeverity.Error, Code = "test", Path = path, Message = "Wrong.", Ids = id is null ? [] : [id] });
		Assert.DoesNotContain('[', found.Words);
		var at = Assert.IsType<Place>(found.Place);
		string?[] parts =
		[
			at.Tab == EditorTab.Routes ? $"mode={at.Mode}" : $"tab={at.Tab}", at.Route is null ? null : $"route={at.Route}", at.Group is null ? null : $"group={at.Group}",
			at.Origin is null ? null : $"origin={at.Origin}", at.Device is null ? null : $"device={at.Device}", at.Modifier is null ? null : $"modifier={at.Modifier}",
		];
		Assert.Equal(place, string.Join(", ", parts.OfType<string>()));
	}

	[Fact]
	public void ACurveThatNoRouteUses_HasItsPlaceToo()
	{
		var document = ProfileJson.Parse(Json(AxisRoute("roll"), curves: """ "spare": { "kind": "curve", "name": "Spare", "max": 0.3 } """));
		var found = ProblemPlace.Of(new Workspace("test", 1, document), new() { Severity = ProblemSeverity.Error, Code = "test", Path = "curves.spare.max", Message = "Wrong.", Ids = ["spare"] });
		Assert.Equal("Curve Spare, max", found.Words);
		Assert.Equal("spare", found.Place?.Modifier);
	}

	/// <summary>Several buttons that are one control on the device.</summary>
	[Theory]
	[InlineData("devices.stick.groups.trim", "Device Right stick, Trim")]
	[InlineData("devices.stick.groups.trim.parts.right", "Device Right stick, Trim right")]
	[InlineData("devices.stick.groups.trim.parts.right.button", "Device Right stick, Trim right")]
	[InlineData("devices.stick.groups.trim.parts.nope", "Device Right stick, Trim “nope”")]
	public void Words_NameThePartOfAGroup(string path, string words)
	{
		var document = Work().Document;
		var device = document.Devices!["stick"] with
		{
			Groups = System.Collections.Immutable.ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("trim", new() { Kind = DeviceGroupKind.Hat, Name = "Trim" }),
		};
		Assert.Equal(words, ProblemPlace.Words(new("test", 1, document with { Devices = document.Devices.SetItem("stick", device) }), path));
	}

	/// <summary>On a PC that doesn't say which window is in front: how the profile starts, a state, and a program as the input of a route.</summary>
	[Fact]
	public void TheWarningsAboutTheWindowInFront_HaveWordsAndAPlace()
	{
		var json = Json("""{ "kind": "button", "id": "chat", "layer": "main", "source": { "kind": "process", "program": "Chat.exe", "condition": "focused" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }""")
			.Replace("\"curves\": {", """
				"computed": { "away": { "name": "Away", "type": "program", "settings": { "program": "Game.exe", "when": "focused" } } },
				"curves": {
				""");
		var work = new Workspace("test", 1, ProfileJson.Parse(json));
		work.SetStart(new() { Programs = ["Game.exe"] }, null);
		work.SetKnowsWindowInFront(false);
		var found = work.Problems.Where(static problem => problem.Code is FocusWarnings.PauseCode or FocusWarnings.StateCode)
			.Select(problem => (problem.Path, ProblemPlace.Of(work, problem))).ToDictionary(static entry => entry.Path, static entry => entry.Item2);
		Assert.Equal(3, found.Count);
		Assert.Equal("Starts with a program, out of focus", found["activation.whenUnfocused"].Words);
		Assert.Equal(EditorTab.Profile, found["activation.whenUnfocused"].Place?.Tab);
		Assert.Equal("State Away", found["computed.away"].Words);
		Assert.Equal((EditorTab.Inputs, ComputedInputs.Origin("away")), (found["computed.away"].Place!.Tab, found["computed.away"].Place!.Origin));
		Assert.EndsWith(", Main, input", found["routes[0].source.condition"].Words, StringComparison.Ordinal);
		Assert.Equal("chat", found["routes[0].source.condition"].Place?.Route);
	}

	/// <summary>Whatever the checks say about a profile that is wrong in many ways, no line shows the file's own words.</summary>
	[Fact]
	public void Words_OfEveryProblemOfABrokenProfile_HaveNoPath()
	{
		var routes = string.Join(", ", AxisRoute("roll", layer: "gone", extra: Blend.Replace("slow", "nowhere")), Zones.Replace("\"button\": 2", "\"button\": 200"),
			Macro.Replace("\"device\": \"stick\"", "\"device\": \"pedals\""));
		var json = Json(routes, Landing + """, { "id": "gimbals", "base": "missing" }""",
			"""{ "kind": "hold", "id": "hold", "layer": "nowhere", "source": { "kind": "button", "device": "stick", "button": 0 } }""");
		var work = new Workspace("test", 1, ProfileJson.Parse(json));
		Assert.True(work.Problems.Length >= 6, $"{work.Problems.Length} problems");
		Assert.All(work.Problems, problem =>
		{
			var words = ProblemPlace.Words(work, problem.Path);
			Assert.False(words.Contains('[') || words.Contains("layer", StringComparison.OrdinalIgnoreCase) || words.StartsWith("Profile,", StringComparison.Ordinal), $"{problem.Path}: {words}");
			Assert.DoesNotContain("layer", problem.Message, StringComparison.OrdinalIgnoreCase);
		});
	}
}
