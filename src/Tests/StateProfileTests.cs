using System.Globalization;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>States in profiles: the entries under <c>computed</c> that the library has itself.</summary>
public sealed class StateProfileTests
{
	private const string Button1 = """{ "kind": "button", "device": "stick", "button": 1 }""";

	private static string Zone(string settings = """ "min": 0.5, "max": 1 """, string axis = """{ "kind": "axis", "device": "stick", "axis": "x" }""",
		string more = "") => $$"""{ "type": "axisZone"{{more}}, "settings": { "axis": {{axis}}, {{settings}} } }""";

	private static string State(string how, string button = Button1, string more = "") =>
		$$"""{ "type": "buttonState"{{more}}, "settings": { "button": {{button}}, "how": "{{how}}" } }""";

	private static string Program(string when, string more = "") =>
		$$"""{ "type": "program"{{more}}, "settings": { "program": "Game.exe", "when": "{{when}}" } }""";

	private static string Read(string id) => $$"""{ "kind": "computed", "source": "{{id}}" }""";

	private const string Inverted = """, "inverted": true""";

	private static string Route(string source, int button = 3, string layer = "main") =>
		$$"""
		{ "kind": "button", "id": "r-{{button}}", "layer": "{{layer}}", "source": {{source}},
		  "target": { "kind": "outputButton", "output": "vjoy", "button": {{button}} } }
		""";

	private static string Profile(string computed, string routes = "", string layers = "", string layerControls = "", string curves = "") =>
		Json(routes, layers, layerControls, curves).Replace("\"curves\": {", $"\"computed\": {{ {computed} }}, \"curves\": {{");

	private static CompiledProfile Compile(string json) =>
		ProfileCompiler.Compile(Load(json), new Dictionary<string, int> { ["stick"] = 0 }, CustomKinds.Empty);

	private static IButtonSource Compiled(string state)
	{
		var json = Profile($"\"s\": {state}", Route(Read("s")));
		Assert.Empty(ProfileValidator.Validate(Load(json)));
		return ((ButtonToTargetRoute)Compile(json).Routes.Single()).Source;
	}

	private static string[] Problems(string json) =>
		[..ProfileValidator.Validate(Load(json)).Select(static problem => $"{problem.Code} @ {problem.Path}")];

	// ---- What they become -------------------------------------------------------------------------

	[Fact]
	public void EachKind_BecomesItsSource()
	{
		var button = new ButtonBinding(0, 1);
		var zone = new AxisBinding(0, Axis.X).InZone(0.5, 1);
		var game = ProcessEvents.For("Game.exe");
		Assert.Equal(zone, Compiled(Zone()));
		Assert.Equal(zone with { Margin = 0.1 }, Compiled(Zone(""" "min": 0.5, "max": 1, "margin": 0.1 """)));
		Assert.Equal(zone.Inverted(), Compiled(Zone(more: Inverted)));
		Assert.Equal(button.Toggled(), Compiled(State("toggle")));
		Assert.Equal(button.Toggled().Inverted(), Compiled(State("toggle", more: Inverted)));
		Assert.Equal(button, Compiled(State("held")));
		Assert.Equal(button.Inverted(), Compiled(State("held", more: Inverted)));
		Assert.Equal(game.Running, Compiled(Program("running")));
		Assert.Equal(game.Focused, Compiled(Program("focused")));
		Assert.Equal(game.Focused.Inverted(), Compiled(Program("focused", Inverted)));
	}

	/// <summary>An axis that rests at an end is read from there, as in every modifier.</summary>
	[Fact]
	public void AZone_ReadsALeverFromWhereItRests()
	{
		var json = Profile($"\"s\": {Zone(""" "min": 0.9, "max": 1 """)}", Route(Read("s")))
			.Replace("\"name\": \"Right stick\",", "\"name\": \"Right stick\", \"axes\": { \"x\": { \"neutral\": { \"kind\": \"max\" } } },");
		Assert.Empty(Problems(json));
		var zone = Assert.IsType<AxisZoneState>(((ButtonToTargetRoute)Compile(json).Routes.Single()).Source);
		Assert.Equal(new AxisBinding(0, Axis.X, AxisMode.Unsigned, true), zone.Axis);

		Assert.Equal(["state.zone.range @ computed.s.settings.min"], Problems(json.Replace("\"min\": 0.9", "\"min\": -0.1")));
	}

	[Fact]
	public void AState_CanReadAnother()
	{
		var routes = Compile(Profile(
			$"\"a-inverted\": {State("held", Read("zone"), Inverted)}, \"toggled\": {State("toggle", Read("zone"))}, \"zone\": {Zone()}",
			Route(Read("toggled")) + "," + Route(Read("a-inverted"), 4))).Routes.Cast<ButtonToTargetRoute>().ToArray();
		var zone = new AxisBinding(0, Axis.X).InZone(0.5, 1);
		Assert.Equal(zone.Toggled(), routes[0].Source);
		Assert.Equal(zone.Inverted(), routes[1].Source);
	}

	[Fact]
	public void States_NeedNoCode()
	{
		var states = $"\"a\": {Zone()}, \"b\": {State("toggle")}, \"c\": {Program("running")}";
		Assert.False(CustomCodeNeed.UsesCustomTypes(Load(Profile(states, Route(Read("a"))))));
		Assert.True(CustomCodeNeed.UsesCustomTypes(Load(Profile(states + """, "d": { "type": "axisZone", "package": "Mine", "settings": { } }"""))));
	}

	[Fact]
	public void AZoneWithoutAMargin_FollowsTheSharedOne()
	{
		var margin = BuiltInSources.Find(BuiltInSources.AxisZone)!.Schema.Find(BuiltInSources.Settings.Margin)!;
		Assert.Equal(("null", "settings", "margin"), (margin.DefaultJson, margin.SettingsFrom, margin.InPlaceOf));
	}

	// ---- Export -----------------------------------------------------------------------------------

	[Fact]
	public void TheExport_BecomesTheSameAgain()
	{
		var button = new ButtonBinding(0, 1);
		var zone = new AxisBinding(0, Axis.X, AxisMode.Unsigned).InZone(0.5, 1, 0.1);
		IButtonSource[] sources =
		[
			zone, zone.Inverted(), zone.Toggled(), zone.Toggled().Inverted(), button.Toggled(), button.Inverted(),
			ProcessEvents.For("Game").Focused.Inverted(), ProcessEvents.For("Game").Running.Toggled(), button.Inverted().Toggled(),
		];
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test",
			Routes = [..sources.Select((source, index) => source.RouteTo(new OutputButtonBinding(1, index + 1)))],
		});

		Assert.Empty(exported.Problems.Where(static problem => problem.Severity == ProblemSeverity.Error));
		// None of it is the user's own code.
		Assert.DoesNotContain("type.custom", ProfileJson.Write(exported.Document));
		var again = LoadedProfile.FromDocument(ProfileJson.Parse(ProfileJson.Write(exported.Document)));
		var routes = ProfileCompiler.Compile(again, again.Devices.Keys.ToDictionary(static alias => alias, static _ => 0), CustomKinds.Empty).Routes;
		Assert.Equal(sources, routes.Cast<ButtonToTargetRoute>().Select(static route => route.Source));
	}

	// ---- Problems ---------------------------------------------------------------------------------

	[Theory]
	[InlineData(""" "min": 0.6, "max": 0.5 """, "state.zone.range @ computed.s.settings.min")]
	[InlineData(""" "min": -1.5, "max": 0.5 """, "state.zone.range @ computed.s.settings.min")]
	[InlineData(""" "min": 0, "max": 1.5 """, "state.zone.range @ computed.s.settings.max")]
	[InlineData(""" "min": 0, "max": 1, "margin": -0.1 """, "state.zone.margin @ computed.s.settings.margin")]
	[InlineData(""" "min": 0 """, "value.missing @ computed.s.settings.max")]
	[InlineData(""" "min": 0, "max": "1" """, "value.type @ computed.s.settings.max")]
	[InlineData(""" "min": 0.5, "max": 0.5, "margin": 0 """)]
	public void TheEdgesOfAZone_AreChecked(string settings, params string[] problems) =>
		Assert.Equal(problems, Problems(Profile($"\"s\": {Zone(settings)}")));

	[Fact]
	public void TheRangeOfAZone_IsThatOfItsAxis()
	{
		const string beyond = """ "min": 0, "max": 5 """;
		Assert.Empty(Problems(Profile($"\"s\": {Zone(beyond, """{ "kind": "mouseAxis", "axis": "x", "mode": "delta" }""")}")));
		Assert.Equal(["state.zone.range @ computed.s.settings.max"],
			Problems(Profile($"\"s\": {Zone(beyond, """{ "kind": "mouseAxis", "axis": "x" }""")}")));
	}

	[Fact]
	public void OtherSettings_AreChecked()
	{
		Assert.Equal(["value.option @ computed.s.settings.how"], Problems(Profile($"\"s\": {State("sometimes")}")));
		Assert.Equal(["program.name @ computed.s.settings.program"], Problems(Profile($"\"s\": {Program("running").Replace("Game.exe", "C:/Game.exe")}")));
		Assert.Equal(["computed.output @ routes[0].source.source"], Problems(Profile($"\"s\": {Zone()}", AxisRoute().Replace(
			"""{ "kind": "axis", "device": "stick", "axis": "x" }""", Read("s")))));
	}

	[Fact]
	public void AnAxis_CantBeInverted()
	{
		var json = Profile("""
			"s": { "type": "test.distance", "inverted": true, "settings": { "axis": { "kind": "axis", "device": "stick", "axis": "x" } } }
			""");
		Assert.Equal(["computed.inverted.axis @ computed.s.inverted"],
			ProfileValidator.Validate(Load(json), CustomTypes.All).Select(static problem => $"{problem.Code} @ {problem.Path}"));
	}

	// ---- Circles ----------------------------------------------------------------------------------

	private static ProfileProblem Circle(string computed, string curves = "", CustomKinds? kinds = null)
	{
		var profile = Load(Profile(computed, curves: curves));
		return Assert.Single(ProfileValidator.Validate(profile, kinds ?? CustomKinds.Empty), static problem => problem.Code == "computed.cycle");
	}

	[Fact]
	public void ACircle_IsNamedInItsOrder()
	{
		const string named = """, "name": "Boost" """;
		var self = Circle($"\"s\": {State("toggle", Read("s"), named)}");
		Assert.Equal(("'Boost' reads itself.", "computed.s", ProblemSeverity.Error), (self.Message, self.Path, self.Severity));
		Assert.Equal(["s"], self.Ids);

		var two = Circle($"\"z\": {State("toggle", Read("b"))}, \"b\": {State("held", Read("z"), named)}");
		Assert.Equal("'Boost' reads 'z', and that reads 'Boost' again. One of them has to read something else.", two.Message);
		Assert.Equal(["b", "z"], two.Ids);

		var three = Circle($"\"b\": {State("held", Read("c"))}, \"a\": {State("toggle", Read("b"))}, \"c\": {State("toggle", Read("a"))}, \"d\": {State("held", Read("a"))}");
		Assert.Equal("'a' reads 'b', 'b' reads 'c', and 'c' reads 'a' again. One of them has to read something else.", three.Message);
		Assert.Equal(("computed.a", "a b c"), (three.Path, string.Join(' ', three.Ids)));
	}

	[Fact]
	public void AKnot_IsReportedOnceByItsShortestCircle()
	{
		var problem = Circle($$"""
			"a": {{State("held", Read("b"))}}, "b": {{State("held", Read("c"))}},
			"c": { "type": "test.bothHeld", "settings": { "first": {{Read("a")}}, "second": {{Read("d")}} } }, "d": {{State("held", Read("c"))}}
			""", kinds: CustomTypes.All);
		Assert.Equal(["c", "d"], problem.Ids);
	}

	[Fact]
	public void ACircleThroughASharedCurve_IsFound()
	{
		var problem = Circle(
			$$"""
			"s": { "type": "test.distance", "settings": { "axis": { "kind": "axis", "device": "stick", "axis": "x" }, "curve": { "kind": "ref", "curve": "a-curve" } } },
			"on": {{Zone(axis: Read("s"))}}
			""",
			$$""" "a-curve": { "kind": "whenPressed", "buttons": [ {{Read("on")}} ] } """, CustomTypes.All);
		Assert.Equal(["on", "s", "a-curve"], problem.Ids);
	}

	[Fact]
	public void AZoneThatRecentersTheMouseItReads_IsACircle()
	{
		var stick = $$"""{ "kind": "mouseAxis", "axis": "x", "recenter": {{Read("edge")}} }""";
		Assert.Equal(["edge"], Circle($"\"edge\": {Zone(axis: stick)}").Ids);
	}

	/// <summary>Whoever compiles without asking the validator first gets the same problem, and no overflow.</summary>
	[Fact]
	public void TheCompiler_RefusesACircleToo()
	{
		var json = Profile($"\"a\": {State("toggle", Read("b"))}, \"b\": {State("toggle", Read("a"))}", Route(Read("a")));
		Assert.Contains(Assert.Throws<ProfileException>(() => Compile(json)).Problems, static problem => problem.Code == "computed.cycle");
	}

	// ---- Layers -----------------------------------------------------------------------------------

	/// <summary>A held button is the button itself, for the runtime and for the report.</summary>
	[Theory]
	[InlineData("held", "", true)]
	[InlineData("held", Inverted, false)]
	[InlineData("toggle", "", false)]
	public void InALayer_AHeldState_HidesTheRoutesOfItsButton(string how, string more, bool isHidden)
	{
		var json = Profile($"\"s\": {State(how, more: more)}, \"again\": {State("held", Read("s"))}",
			Route(Button1) + "," + Route(Read("again"), 4, "landing"),
			"""{ "id": "landing" }""",
			"""{ "kind": "hold", "id": "hold", "layer": "landing", "source": { "kind": "button", "device": "stick", "button": 5 } }""");
		var document = Load(json).Document;
		var report = LayerReport.For(document, document.Layers!.Value[1]);
		Assert.Equal(isHidden, !report.Routes.Single(static status => status.Route.Id == "r-3").IsActive);

		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(8).Build();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).Build();
		var compiled = Compile(json);
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "test", ConnectedDevices = fakes.InputDevices, Routes = compiled.Routes, Layers = compiled.Layers,
		});
		stick.PressButton(5);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(1));
		stick.PressButton(1);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(1));
		Assert.Equal(isHidden, !output.GetButtonState(3));
	}
}
