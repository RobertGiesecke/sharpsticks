using System.Text.Json.Nodes;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What came with <see cref="ProfileDocument.GapsFormatVersion"/>: in a file, in the check of a profile, and in what walks over one.</summary>
public sealed class FormatGapsTests
{
	private const string Button = """{ "kind": "button", "device": "stick", "button": 1 }""";
	private const string AxisX = """{ "kind": "axis", "device": "stick", "axis": "x" }""";
	private const string Pressed = """{ "kind": "outputButton", "output": "vjoy", "button": 2 }""";
	private const string Up = """{ "kind": "outputHat", "output": "vjoy", "hat": 1, "direction": "up" }""";
	private const string Outputs = """ "outputs": { "vjoy": { "deviceId": 1, "buttonCount": 16, "hatCount": 2, "axes": ["x", "y"] } } """;
	private const string Gear = """ "layers": [{ "id": "main" }, { "id": "gear", "name": "Gear" }] """;

	private static string Press(string how, string more = "") => $$"""{ "kind": "press", "how": "{{how}}", "source": {{Button}}{{more}} }""";
	private static string Route(string source, string target = Pressed) => $$"""{ "kind": "button", "id": "r", "layer": "main", "source": {{source}}, "target": {{target}} }""";
	private static string Shaped(string modifier) => AxisRoute(extra: $", \"modifier\": {modifier}");
	private static string Macro(string steps, string more = "") => $$"""{ "kind": "macro", "id": "r", "layer": "main", "source": {{Button}}, "onPress": [{{steps}}]{{more}} }""";
	private static string Zone(string more) => $$"""{ "kind": "zones", "id": "r", "layer": "main", "source": {{AxisX}}, "zones": [{ "id": "z", "min": 0.2, "max": 0.5, "target": {{Pressed}}{{more}} }] }""";
	private static string Steps(string more) => $$"""{ "kind": "steps", "id": "r", "layer": "main", "source": {{AxisX}}{{more}} }""";
	private static string Mode(string more) => $$""" "layers": [{ "id": "main" }, { "id": "gear", "name": "Gear"{{more}} }] """;
	private static string Moved(string settings) => $$""" "computed": { "throttle": { "type": "movedAxis", "settings": { {{settings}} } } } """;
	private static string Named(string type = "tapTimes") => $$""" "namedSettings": { "slow": { "name": "Slow", "type": "{{type}}", "values": { "{{(type == SharedSettingTypes.Macros ? "pauseMs" : "pulseMs")}}": 400 } } } """;

	/// <param name="routes">The routes of the profile.</param>
	/// <param name="root">Properties of the profile itself, in place of those that it has.</param>
	private static ProfileDocument Document(string routes, string? root = null)
	{
		var profile = JsonNode.Parse(Json(routes))!.AsObject();
		foreach (var (name, value) in JsonNode.Parse($"{{ {root} }}")!.AsObject().ToArray())
		{
			profile[name] = value?.DeepClone();
		}

		return ProfileJson.Parse(profile.ToJsonString());
	}

	private static ImmutableArray<ProfileProblem> Problems(ProfileDocument document) => ProfileValidator.Validate(LoadedProfile.FromDocument(document), CustomTypes.All);

	/// <summary>One of each, without errors.</summary>
	public static TheoryData<string, string?> Kinds => new()
	{
		{ Route(Press("tapped", """, "ms": 200, "pulseMs": 50""")), null },
		{ Route(Press("heldFor", """, "ms": 200""")), null },
		{ Route(Press("pressedTwice")), null },
		{ Route(Press("pressedOnce", """, "pulseMs": 50""")), null },
		{ Route(Press("toggled")), null },
		{ Route(Press("toggledOrHeld", """, "settings": "slow" """)), Named() },
		{ Route($$"""{ "kind": "press", "how": "tapped", "source": { "kind": "all", "parts": [{{Button}}, { "kind": "key", "key": "A" }] } }""".Replace("\"kind\": \"all\"", "\"kind\": \"group\", \"of\": \"all\"")), null },
		{ Route(Button, Up), Outputs },
		{ "", Outputs },
		{ Macro("""{ "kind": "pressHat", "output": "vjoy", "hat": 1, "direction": "upRight" }, { "kind": "releaseHat", "output": "vjoy", "hat": 1, "direction": "upRight" }"""), Outputs },
		{ $$"""{ "kind": "mergedAxis", "id": "r", "layer": "main", "first": { "source": {{AxisX}} }, "second": { "source": {{AxisX.Replace("\"x\"", "\"y\"")}} }, "target": { "output": "vjoy", "axis": "x" }, "modifier": { "kind": "curve", "exponent": 2 } }""", null },
		{ Shaped("""{ "kind": "points", "points": [{ "in": -1, "out": -1 }, { "in": 0, "out": 0.1 }, { "in": 1, "out": 1 }], "rounded": true }"""), null },
		{ Shaped("""{ "kind": "points", "points": [{ "in": 0, "out": 0 }, { "in": 1, "out": 1 }], "sameOnBothSides": true }"""), null },
		{ Shaped("""{ "kind": "roundDeadzone", "other": { "kind": "axis", "device": "stick", "axis": "y" }, "inner": 0.1, "outer": 0.9 }"""), null },
		{ Shaped($$"""{ "kind": "trim", "hold": {{Button}}, "perSecond": 0.5, "changeMs": 100 }"""), null },
		{ "", Moved($"\"axis\": {AxisX}, \"start\": -1") },
		{ "", Moved($"\"more\": {Button}, \"perSecond\": 0.5") },
		{ Steps($", \"more\": {Pressed}, \"every\": 0.1, \"margin\": 0.2, \"pulseMs\": 40"), null },
		{ Zone(""", "from": "below" """), null },
		{ Zone(""", "settings": "slow" """), Named("zoneSettings") },
		{ "", """ "outputs": { "vjoy": { "deviceId": 1, "axes": ["x", "y"], "atStart": { "x": -1 } } } """ },
		{ Macro("""{ "kind": "wait", "durationMs": 5 }""", """, "repeat": { "how": "times", "times": 3, "pauseMs": 20 }"""), null },
		{ Macro("""{ "kind": "wait", "durationMs": 5 }""", """, "repeat": { "how": "whileHeld", "settings": "slow" }"""), Named("macroTimes") },
		{ Macro("""{ "kind": "wait", "durationMs": 5 }""", """, "repeat": { "how": "untilPressedAgain" }"""), null },
		{ Macro("""{ "kind": "wait", "durationMs": 5 }""", """, "othersWait": true"""), null },
		{ Macro("""{ "kind": "wait", "durationMs": 5 }, { "kind": "waitForPress", "startOverAfterMs": 500 }, { "kind": "wait", "durationMs": 5 }"""), null },
		{ Macro("""{ "kind": "moveAxis", "output": "vjoy", "axis": "x", "to": 0.5, "overMs": 200 }"""), null },
		{ Macro("""{ "kind": "playSound", "file": "gear.wav", "volume": 0.5, "waitForEnd": true }"""), null },
		{ Macro("""{ "kind": "say", "text": "Gear down", "speed": 1.2 }"""), null },
		{ "", Mode(""", "onActivated": [{ "kind": "say" }]""") },
		{ Macro("""{ "kind": "startProgram", "program": "tool.exe", "arguments": "-x" }"""), null },
		{ Macro("""{ "kind": "startProfile", "profile": "other" }"""), null },
		{ Macro("""{ "kind": "pressKey", "key": "A" }, { "kind": "waitHeld" }, { "kind": "releaseKey", "key": "A" }"""), null },
		{ Macro("""{ "kind": "pressKey", "key": "A" }, { "kind": "waitForRelease" }, { "kind": "releaseKey", "key": "A" }"""), null },
		{ Macro("""{ "kind": "stopProfile" }"""), null },
		{ Macro("""{ "kind": "previousLayer" }"""), null },
		{ Route(Button, """{ "kind": "mouseMove", "direction": 90, "speed": 300 }"""), null },
		{ "", $$""" "layerControls": [{ "kind": "previous", "id": "back", "source": {{Button}} }] """ },
		{ "", Mode(""", "takesOverNothing": true""") },
		{ "", Gear + """, "startsIn": { "layer": "gear" } """ },
		{ "", """ "startsIn": { "lastUsed": true } """ },
		{ "", $" \"pausedWhile\": {Button} " },
		{ "", """ "activation": { "programs": ["bin/game.exe"] } """ },
		{ "", """ "defaults": [{ "type": "tapTimes", "values": { "longestMs": 300 } }, { "type": "zoneSettings", "named": "slow" }] """ + "," + Named("zoneSettings") },
		{ "", Mode(""", "defaults": [{ "type": "tapTimes", "values": { "longestMs": 300 } }]""") },
		{ """{ "kind": "unsupported", "id": "r", "layer": "main", "description": "Chain", "reason": "chain", "why": "There is no such thing here." }""", null },
		{ "", """ "origin": { "program": "Other program", "notes": [{ "code": "merge", "name": "Merge", "text": "There is no such thing here.", "layer": "main" }] } """ },
	};

	[Theory]
	[MemberData(nameof(Kinds))]
	public void EachKind_ComesBack_AndNeedsTheNewVersion(string routes, string? root)
	{
		var document = Document(routes, root);
		var written = ProfileJson.Write(document);
		var again = ProfileJson.Parse(written);

		Assert.Equal(ProfileDocument.GapsFormatVersion, again.FormatVersion);
		Assert.Equal(written, ProfileJson.Write(again));
		Assert.True(FormatGaps.IsIn(again));
		Assert.DoesNotContain(Problems(document), static problem => problem.Severity == ProblemSeverity.Error);
		// A file says nothing that wasn't set.
		Assert.DoesNotContain("null", written, StringComparison.Ordinal);

		// The names and the script have something for it, and none of them fails.
		var text = new RouteText(document);
		Assert.DoesNotContain(document.Routes.OrEmpty(), route => text.Title(route).Contains("Dto", StringComparison.Ordinal));
		Assert.NotEmpty(ProfileScript.Export(LoadedProfile.FromDocument(document), CustomTypes.All, "1.2.3").Text);
	}

	[Fact]
	public void AProfileWithoutThem_KeepsItsVersion()
	{
		var document = Document(Zone(""));

		Assert.False(FormatGaps.IsIn(document));
		Assert.Equal(ProfileDocument.CurrentFormatVersion, ProfileJson.Parse(ProfileJson.Write(document)).FormatVersion);
		Assert.Equal(15, ProfileDocument.NewestFormatVersion);
	}

	[Fact]
	public void MeasuredEnds_StayWithTheDevice()
	{
		var document = Document("");
		var stick = document.Devices!["stick"] with { Axes = ImmutableSortedDictionary<string, DeviceAxisDto>.Empty.Add("x", new() { Ends = new() { Min = -0.9, Max = 0.95, Rest = 0.01 } }) };
		var again = ProfileJson.Parse(ProfileJson.Write(document with { Devices = document.Devices.SetItem("stick", stick) }));

		Assert.Equal(new AxisEndsDto { Min = -0.9, Max = 0.95, Rest = 0.01 }, again.Devices!["stick"].Axes!["x"].Ends);
		Assert.Equal(ProfileDocument.GapsFormatVersion, again.FormatVersion);
		// Without a name and a resting position, the entry still says something.
		var rested = DevicesEdits.SetNeutral(DevicesEdits.SetNeutral(again, "stick", Axis.X, new() { Kind = NeutralKind.Min }), "stick", Axis.X, null);
		Assert.NotNull(rested.Devices!["stick"].Axes!["x"].Ends);
	}

	public static TheoryData<string, string?, string, string> Errors => new()
	{
		{ Route(Press("toggled", """, "ms": 200""")), null, "value.unexpected", "routes[0].source.ms" },
		{ Route(Press("heldFor", """, "pulseMs": 20""")), null, "value.unexpected", "routes[0].source.pulseMs" },
		{ Route(Press("tapped", """, "settings": "none" """)), null, "settings.unknown", "routes[0].source.settings" },
		{ Route(Press("tapped", """, "settings": "slow" """)), Named("zoneSettings"), "settings.type", "routes[0].source.settings" },
		{ Route(Button, Up.Replace("\"hat\": 1", "\"hat\": 3")), Outputs, "output.hat", "routes[0].target.hat" },
		{ Route(Button, Up.Replace("\"hat\": 1", "\"hat\": 5")), Outputs, "hat.number", "routes[0].target.hat" },
		{ Shaped("""{ "kind": "points", "points": [{ "in": 0, "out": 0 }] }"""), null, "curve.points", "routes[0].modifier.points" },
		{ Shaped("""{ "kind": "points", "points": [{ "in": 0.5, "out": 0 }, { "in": 0.5, "out": 1 }] }"""), null, "curve.points", "routes[0].modifier.points[1].in" },
		{ Shaped("""{ "kind": "roundDeadzone", "other": { "kind": "axis", "device": "stick", "axis": "y" }, "inner": 0.5, "outer": 0.4 }"""), null, "deadzone.order", "routes[0].modifier.outer" },
		{ "", Moved("\"start\": 0"), "computed.moved", "computed.throttle.settings" },
		{ "", Moved($"\"axis\": {AxisX}, \"more\": {Button}"), "computed.moved", "computed.throttle.settings" },
		{ "", Moved($"\"axis\": {AxisX}, \"start\": -1, \"min\": 0"), "computed.moved", "computed.throttle.settings.start" },
		{ Steps($", \"more\": {Pressed}, \"every\": 0"), null, "value.range", "routes[0].every" },
		{ "", """ "outputs": { "vjoy": { "deviceId": 1, "axes": ["x"], "atStart": { "z": 0 } } } """, "output.axis", "outputs.vjoy.atStart.z" },
		{ Macro("", """, "repeat": { "how": "times" }"""), null, "value.missing", "routes[0].repeat" },
		{ Macro("", """, "repeat": { "how": "whileHeld", "times": 3 }"""), null, "value.unexpected", "routes[0].repeat.times" },
		{ Macro("""{ "kind": "playSound", "file": "gear.txt" }"""), null, "sound.file", "routes[0].onPress[0].file" },
		{ "", Mode(""", "onActivated": [{ "kind": "waitForPress" }]"""), "macro.next-press", "layers[1].onActivated[0]" },
		{ Macro("""{ "kind": "playSound", "file": "C:/gear.wav" }"""), null, "sound.file", "routes[0].onPress[0].file" },
		{ Macro("""{ "kind": "say" }"""), null, "say.text", "routes[0].onPress[0].text" },
		{ Macro("""{ "kind": "startProfile", "profile": "TEST" }"""), null, "start.profile", "routes[0].onPress[0].profile" },
		{ "", """ "layers": [{ "id": "main", "takesOverNothing": true }] """, "takes-nothing.main", "layers[0].takesOverNothing" },
		{ "", """ "startsIn": { "layer": "main", "lastUsed": true } """, "start.mode", "startsIn" },
		{ "", """ "startsIn": { "layer": "nowhere" } """, "layer.unknown", "startsIn.layer" },
		{ "", """ "pausedWhile": { "kind": "button", "device": "nothing", "button": 1 } """, "device.unknown", "pausedWhile.device" },
		{ "", """ "activation": { "programs": ["../game.exe"] } """, "program.name", "activation.programs[0]" },
		{ "", """ "layers": [{ "id": "main", "defaults": [{ "type": "tapTimes", "values": {} }] }] """, "defaults.main", "layers[0].defaults" },
		{ "", """ "defaults": [{ "type": "tapTimes", "values": {} }, { "type": "tapTimes", "values": {} }] """, "defaults.duplicate", "defaults[1]" },
		{ "", """ "defaults": [{ "type": "tapTimes", "named": "none" }] """, "settings.unknown", "defaults[0].named" },
	};

	[Theory]
	[MemberData(nameof(Errors))]
	public void WhatIsWrong_IsSaidWhereItIs(string routes, string? root, string code, string path) =>
		Assert.Contains((code, path), Problems(Document(routes, root)).Where(static problem => problem.Severity == ProblemSeverity.Error).Select(static problem => (problem.Code, problem.Path)));

	/// <summary>What isn't built yet must not run as if nothing was there.</summary>
	[Fact]
	public void WhatIsNotBuilt_DoesNotRun()
	{
		foreach (var row in Kinds)
		{
			var (routes, root) = row.Data;
			var document = Document(routes, root);
			if (!FormatGaps.UsesNotImported(document, DocumentParts.Of(document)) && !DocumentParts.Of(document).OfType<PressSourceDto>().Any() && !FormatGaps.UsesAxes(document, DocumentParts.Of(document)) && !IsOnlyForOthers(document) && !HasOnlySharedSettings(document) && document.Routes is not [MergedAxisRouteDto] && !IsAboutModes(document) && !IsBuilt(routes) && !HasOnlyMacros(document))
			{
				var exception = Assert.Throws<ProfileException>(() => ProfileCompiler.Compile(LoadedProfile.FromDocument(document), new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All));
				Assert.Equal("not-built", exception.Problems[0].Code);
			}
		}

		// ModeProfileTests runs these.
		static bool IsAboutModes(ProfileDocument document) => document.StartsIn is not null || document.PausedWhile is not null || document.LayerControls.OrEmpty().Any(static control => control is PreviousLayerDto)
			|| document.Layers.OrEmpty().Any(static layer => layer.TakesOverNothing == true) || document.Routes.OrEmpty().OfType<MacroRouteDto>().Any(static macro => macro.OnPress.OrEmpty().Any(static step => step is PreviousLayerActionDto));

		static bool HasOnlyMacros(ProfileDocument document) => !DocumentParts.Of(document).Any(static part => part is PressHatDto or ReleaseHatDto or PreviousLayerActionDto)
			&& (document.Routes.OrEmpty().Any(static route => route is MacroRouteDto or ButtonRouteDto { Target: MouseMoveTargetDto }) || document.Layers.OrEmpty().Any(static layer => layer.OnActivated.OrEmpty().Any(static step => step is SayDto)));

		static bool HasOnlySharedSettings(ProfileDocument document) => document.Defaults is not null || document.Layers.OrEmpty().Any(static layer => layer.Defaults is not null)
			|| document.Routes.OrEmpty().OfType<ZonesRouteDto>().Any(static zones => zones.Zones.OrEmpty().Any(static zone => zone.Settings is not null));

		static bool IsBuilt(string routes) => routes.Contains("outputHat", StringComparison.Ordinal) || routes.Contains("pressHat", StringComparison.Ordinal);

		// How many hats there are, and when the app starts the profile. A computed source that nothing uses is not made either.
		static bool IsOnlyForOthers(ProfileDocument document) => document.Activation is not null || document.Routes.OrEmpty().IsEmpty && (document.Outputs?.Values.Any(static output => output.HatCount > 0) == true || document.Computed is { IsEmpty: false });
	}

	[Fact]
	public void WhatWasNotImported_IsAWarning_AndTheRestRuns()
	{
		var document = Document(
			$$"""
			{{Route(Button)}},
			{ "kind": "unsupported", "id": "chain", "layer": "gear", "description": "Chain", "reason": "chain", "why": "There is no such thing here.", "button": {{Button}} },
			{{Macro("""{ "kind": "unsupported", "description": "Pause", "reason": "pause", "why": "Nothing does that." }, { "kind": "wait", "durationMs": 5 }""").Replace("\"r\"", "\"m\"")}}
			""",
			Gear + """, "origin": { "program": "Other program", "notes": [{ "code": "merge", "name": "Merge", "text": "Two axes can't do that.", "layer": "gear" }, { "code": "x", "text": "only a note" }] } """);

		Assert.Equal([("Merge", "origin.notes[0]", "gear"), ("only a note", "origin.notes[1]", null), ("Chain", "routes[1]", "gear"), ("Pause", "routes[2].onPress[0]", "main")], NotImported.In(document).Select(static part => (part.Name, part.Path, part.Layer)));
		var problems = Problems(document);
		Assert.DoesNotContain(problems, static problem => problem.Severity == ProblemSeverity.Error);
		Assert.Contains("'Chain' of Other program was not imported. There is no such thing here.", problems.Where(static problem => problem.Code == NotImported.Code).Select(static problem => problem.Message));

		var compiled = ProfileCompiler.Compile(LoadedProfile.FromDocument(document), new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All);
		Assert.Equal(2, compiled.Routes.Length);
		Assert.Single(compiled.Routes.OfType<ButtonMacroRoute>().Single().OnPress);
		Assert.Contains("// 'Merge' of Other program was not imported.", ProfileScript.Export(LoadedProfile.FromDocument(document), CustomTypes.All, "1.2.3").Text, StringComparison.Ordinal);
	}

	/// <summary>A route that a script had and a profile can't do is an error as before, because the profile does less than the script without it.</summary>
	[Fact]
	public void WhatAScriptHad_StaysAnError() =>
		Assert.Contains(Problems(Document("""{ "kind": "unsupported", "id": "r", "layer": "main", "description": "Own route", "reason": "unsupported" }""")), static problem => problem is { Severity: ProblemSeverity.Error, Code: "unsupported" });

	/// <summary>A vJoy device is an input too. A diagonal also presses the directions beside it.</summary>
	[Theory]
	[InlineData("up", "up", true)]
	[InlineData("up", "upRight", true)]
	[InlineData("down", "upRight", false)]
	public void AHatThatIsReadAgain_IsAPossibleCircle(string read, string pressed, bool isCircle)
	{
		var document = Document(Route($$"""{ "kind": "hat", "device": "stick", "hat": 1, "direction": "{{read}}" }""", Up.Replace("\"up\"", $"\"{pressed}\"")), Outputs);
		var stick = document.Devices!["stick"];
		document = document with { Devices = document.Devices.SetItem("stick", stick with { Identities = stick.Identities!.SetItem("windows", stick.Identities["windows"] with { ProductGuid = new("bead1234-0000-0000-0000-504944564944") }) }) };
		var found = Problems(document).Where(static problem => problem.Code == "cascade.possible").ToArray();
		Assert.Equal(isCircle, found.Length > 0);
		if (isCircle)
		{
			Assert.DoesNotContain(Problems(ReadBackMarks.Add(document, ReadBackMarks.Of(document, found[0])!)), static problem => problem.Code == "cascade.possible");
		}
	}

	[Theory]
	[InlineData("heldFor")]
	[InlineData("tapped")]
	public void AKeyBehindAWayToPress_IsStillRead(string how) =>
		Assert.Contains(Problems(Document(Route($$"""{ "kind": "press", "how": "{{how}}", "source": { "kind": "key", "key": "F9" } }""", """{ "kind": "key", "key": "F9" }"""))), static problem => problem.Code == "cascade.possible");

	[Fact]
	public void ADeletedMode_IsNamedNowhereAnymore()
	{
		var document = ModeEdits.Delete(Document("", Gear + """, "startsIn": { "layer": "gear" }, "origin": { "program": "Other program", "notes": [{ "code": "x", "name": "Merge", "text": "Not here.", "layer": "gear" }] } """), "gear");

		Assert.Null(document.StartsIn);
		Assert.Null(Assert.Single(NotImported.In(document)).Layer);
	}

	[Fact]
	public void CurvesWithTheSamePoints_AreTheSame()
	{
		PointCurveDto Curve(double end) => new() { Points = [new() { In = -1, Out = -1 }, new() { In = 1, Out = end }] };

		Assert.Equal(Curve(1), Curve(1));
		Assert.Equal(Curve(1).GetHashCode(), Curve(1).GetHashCode());
		Assert.NotEqual(Curve(1), Curve(0.5));
	}

	/// <summary>Everything that the format has, also what doesn't run yet.</summary>
	[Fact]
	public void MadeUpProfiles_ComeBack_AndNothingFailsWithThem()
	{
		var kinds = new HashSet<string>();
		var failures = new List<string>();
		foreach (var (random, document) in Enumerable.Range(0, 500).AsParallel().AsOrdered().WithDegreeOfParallelism(8).Select(static seed => new RandomDocument(seed, hasAll: true)).Select(static random => (random, random.Make())))
		{
			kinds.UnionWith(random.Kinds);
			var written = ProfileJson.Write(document);
			if (written != ProfileJson.Write(ProfileJson.Parse(written)))
			{
				failures.Add(written);
			}

			var text = new RouteText(document);
			foreach (var route in document.Routes.OrEmpty())
			{
				if (text.Title(route).Contains("Dto", StringComparison.Ordinal))
				{
					failures.Add(text.Title(route));
				}
			}

			ProfileScript.Export(LoadedProfile.FromDocument(document), CustomTypes.All, "1.2.3");
		}

		Assert.Equal([], failures.Take(3));
		Assert.Equal([], NotBuiltKinds.NotRunning.Where(static kind => !kind.Contains("Dto.", StringComparison.Ordinal) || kind.Split('.')[0] is "ButtonSourceDto" or "ButtonTargetDto" or "ModifierDto" or "RouteDto" or "MacroActionDto" or "LayerControlDto" or "ReadBackDto").Except(kinds));
	}
}
