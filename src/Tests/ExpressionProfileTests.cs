using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Expressions as a profile has them: as a state, at a mode, and how they come from a script and go back into one.</summary>
public sealed class ExpressionProfileTests
{
	private const string Button1 = """{ "kind": "button", "device": "stick", "button": 1 }""";
	private const string Button2 = """{ "kind": "button", "device": "stick", "button": 2 }""";
	private const string AxisX = """{ "kind": "axis", "device": "stick", "axis": "x" }""";

	private static string Group(string of, params string[] parts) => $$"""{ "kind": "group", "of": "{{of}}", "parts": [ {{string.Join(", ", parts)}} ] }""";
	private static string Not(string source) => $$"""{ "kind": "not", "source": {{source}} }""";
	private static string Mode(string layer) => $$"""{ "kind": "mode", "layer": "{{layer}}" }""";
	private static string Compare(string sign, string with, string axis = AxisX) => $$"""{ "kind": "compare", "value": {{axis}}, "sign": "{{sign}}", {{with}} }""";
	private static string Range(string lower, string upper, string axis = AxisX) => $$"""{ "kind": "range", "value": {{axis}}, "lower": { {{lower}} }, "upper": { {{upper}} } }""";
	private static string State(string condition, string more = "") => $$"""{ "type": "expression"{{more}}, "settings": { "condition": {{condition}} } }""";
	private static string Read(string id) => $$"""{ "kind": "computed", "source": "{{id}}" }""";
	private static string Hold(string source, string layer = "landing") => $$"""{ "kind": "hold", "id": "lc-{{layer}}", "source": {{source}}, "layer": "{{layer}}" }""";
	private static string Layer(string id) => $$"""{ "id": "{{id}}", "name": "{{char.ToUpperInvariant(id[0])}}{{id[1..]}}" }""";

	private static string Route(string source, int button = 3) =>
		$$"""
		{ "kind": "button", "id": "r-{{button}}", "layer": "main", "source": {{source}},
		  "target": { "kind": "outputButton", "output": "vjoy", "button": {{button}} } }
		""";

	private static string Profile(string computed, string routes = "", string layerControls = "", string layers = "") =>
		Json(routes, layers.Length > 0 ? layers : Layer("landing"), layerControls).Replace("\"curves\": {", $"\"computed\": {{ {computed} }}, \"curves\": {{");

	private static CompiledProfile Compile(LoadedProfile profile) =>
		ProfileCompiler.Compile(profile, profile.Devices.Keys.ToDictionary(static alias => alias, static _ => 0), CustomTypes.All);

	private static string[] Problems(string json) =>
		[..ProfileValidator.Validate(Load(json), CustomTypes.All).Select(static problem => $"{problem.Code} @ {problem.Path}")];

	private static readonly string _Ready = Group("all", Not(Button1), Group("any", Compare("less", "\"number\": 0.2"), Mode("landing")));

	private static readonly IButtonSource _ReadyInCode = !new ButtonBinding(0, 1) & (new AxisBinding(0, Axis.X) < 0.2 | new LayerState("landing"));

	[Fact]
	public void AState_AndAMode_BecomeTheSameTree()
	{
		var json = Profile($"\"s\": {State(_Ready)}", Route(Read("s")), Hold(Group("none", Button2, Read("s")), "other"), $"{Layer("landing")}, {Layer("other")}");
		Assert.Empty(Problems(json));
		var routes = Compile(Load(json)).Routes;
		Assert.Equal(_ReadyInCode, routes.OfType<ButtonToTargetRoute>().Single().Source);
		Assert.Equal(!(new ButtonBinding(0, 2) | _ReadyInCode), routes.OfType<LayerHoldRoute>().Single().Source);
	}

	/// <summary>An app from before says that the profile is from a newer one, instead of that it can't be read.</summary>
	[Fact]
	public void TheFile_HasItsOwnVersion()
	{
		foreach (var json in new[] { Profile($"\"s\": {State(Button1)}"), Profile("", layerControls: Hold(Mode("main"))) })
		{
			var document = ProfileJson.Parse(json);
			var text = ProfileJson.Write(document);
			Assert.Contains("\"formatVersion\": 8", text, StringComparison.Ordinal);
			Assert.Equal(text, ProfileJson.Write(ProfileJson.Parse(text)));
		}

		Assert.Contains("\"formatVersion\": 10", ProfileJson.Write(ProfileJson.Parse(Profile($"\"s\": {State(Group("none", Range("\"number\": 0, \"isIncluded\": true", "\"number\": 1, \"isIncluded\": false")))}"))), StringComparison.Ordinal);
		Assert.Contains("\"formatVersion\": 1", ProfileJson.Write(ProfileJson.Parse(Profile(""))), StringComparison.Ordinal);
	}

	[Fact]
	public void Mistakes_AreFoundWhereTheyAre()
	{
		const string at = "computed.s.settings.condition";
		Assert.Equal([$"expression.empty @ {at}"], Of(Group("all")));
		Assert.Equal([$"expression.range @ {at}.parts[0].number"], Of(Group("all", Compare("less", "\"number\": 1.5"))));
		Assert.Equal([$"expression.sign @ {at}.sign"], Of(Compare("equal", "\"number\": 0.5")));
		Assert.Equal([$"expression.compare @ {at}"], Of(Compare("less", "\"number\": 0.5, \"other\": " + AxisX)));
		Assert.Equal([$"expression.empty-range @ {at}"], Of(Range("\"number\": 0.5, \"isIncluded\": true", "\"number\": 0.5, \"isIncluded\": false")));
		Assert.Equal([$"expression.range @ {at}.upper.number"], Of(Range("\"number\": 0.5, \"isIncluded\": true", "\"number\": 1.5, \"isIncluded\": true")));
		Assert.Equal([$"expression.compare @ {at}.lower"], Of(Range("\"isIncluded\": true", "\"number\": 0.5, \"isIncluded\": true")));
		Assert.Equal(["layer.unknown @ computed.s.settings.condition.source.layer"], Of(Not(Mode("nowhere"))));
		Assert.Contains($"@ {at}.parts[1]", Assert.Single(Of(Group("any", Button1, Button1.Replace("1 }", "0 }")))), StringComparison.Ordinal);
		Assert.Equal(["expression.place @ routes[0].source"], Problems(Profile("", Route(_Ready))));
		Assert.Equal(["expression.place @ layerControls[0].source"], Problems(Profile("", layerControls: $$"""{ "kind": "cycle", "id": "c", "source": {{_Ready}}, "layers": [ "landing" ] }""")));

		static string[] Of(string condition) => Problems(Profile($"\"s\": {State(condition)}"));
	}

	[Fact]
	public void AState_CantContainItself()
	{
		Assert.Equal(["computed.cycle @ computed.a"], Problems(Profile($"\"a\": {State(Group("any", Button1, Read("b")))}, \"b\": {State(Not(Read("a")))}")));
	}

	[Fact]
	public void AMode_CantTakeAwayWhatHoldsIt()
	{
		Assert.Equal(["layer.flickers @ layerControls[0]"], Problems(Profile("", layerControls: Hold(Not(Mode("landing"))))));
		// Through a state too.
		Assert.Equal(["layer.flickers @ layerControls[0]"], Problems(Profile($"\"s\": {State(Group("none", Mode("landing"), Button1))}", layerControls: Hold(Group("all", Button2, Read("s"))))));
		Assert.Equal(["layer.ends @ layerControls[0]"], Problems(Profile("", layerControls: Hold(Mode("other")), layers: $"{Layer("landing")}, {Layer("other")}")));
		Assert.Empty(Problems(Profile("", layerControls: Hold(Group("any", Mode("landing"), Button1)))));
		// It reads itself too, so it stays on without the other one. Also where a state says so.
		var two = $"{Layer("landing")}, {Layer("other")}";
		Assert.Empty(Problems(Profile("", layerControls: Hold(Group("all", Button1, Group("any", Mode("other"), Mode("landing")))), layers: two)));
		Assert.Empty(Problems(Profile($"\"s\": {State(Group("any", Mode("other"), Mode("landing")))}", layerControls: Hold(Group("all", Button1, Read("s"))), layers: two)));
		Assert.Equal(["layer.ends @ layerControls[0]"], Problems(Profile("", layerControls: Hold(Group("all", Mode("other"), Group("any", Button1, Mode("landing")))), layers: two)));
	}

	[Fact]
	public void WhatMustNotPressAnything_IsFoundInAnExpression()
	{
		const string game = """ "g": { "type": "test.gameRule", "name": "Gear down", "settings": { "game": "G" } }, """;
		var problem = Assert.Single(ProfileValidator.Validate(Load(Profile(game + $"\"s\": {State(Group("all", Button1, Read("g")), """, "name": "Ready" """)}", Route(Read("s")))), CustomTypes.All));
		Assert.Equal("'Ready' comes from 'Gear down', so it can't be the input of a route. The game doesn't allow that.", problem.Message);
		// By way of a mode.
		problem = Assert.Single(ProfileValidator.Validate(Load(Profile(game + $"\"s\": {State(Mode("landing"), """, "name": "Ready" """)}", Route(Read("s")), Hold(Read("g")))), CustomTypes.All));
		Assert.Equal("'Ready' comes from 'Gear down', so it can't be the input of a route. The game doesn't allow that.", problem.Message);
		Assert.Empty(Problems(Profile(game + $"\"s\": {State(Group("all", Button1, Read("g")))}", layerControls: Hold(Read("s")))));
	}

	// ---- Scripts ----------------------------------------------------------------------------------

	private static ProfileDocument Import(CompiledScript script) => ProfileExporter.Export(new()
	{
		Name = script.Name, Routes = script.Routes, Layers = script.Layers, CustomTypes = CustomTypes.All, Outputs = script.Shown,
	}).Document;

	public static TheoryData<string> Trees => new(
	[
		_Ready,
		Group("all", Group("all", Button1, Button2), Mode("main")),
		Group("all", Button1, Group("all", Button2, Mode("main"))),
		Group("any", Group("all", Button1, Button2), Group("none", Button1, Compare("greaterOrEqual", "\"other\": " + AxisX.Replace("\"x\"", "\"y\"")))),
		Group("notAll", Group("notAll", Button1, Button2), Not(Mode("landing"))),
		Group("none", Group("any", Button1, Button2), Button1),
		Group("any", Button1),
		Group("none", Not(Button1)),
		Compare("lessOrEqual", "\"number\": -0.25"),
		Range("\"number\": -0.5, \"isIncluded\": false", "\"number\": 0.25, \"isIncluded\": true"),
		Group("none", Range("\"other\": " + AxisX.Replace("\"x\"", "\"y\"") + ", \"isIncluded\": true", "\"number\": 0.25, \"isIncluded\": false")),
		Mode("landing"),
		Not(Mode("landing")),
	]);

	/// <summary>The profile as a script, and the script as a profile again.</summary>
	[Theory]
	[MemberData(nameof(Trees))]
	public void TheTree_IsTheSameAfterAScript(string tree)
	{
		var json = Profile($"\"s\": {State(tree, """, "name": "Ready to \"jump\"" """)}", Route(Read("s")), Hold(tree, "other"), $"{Layer("landing")}, {Layer("other")}");
		var profile = Load(json);
		var script = ProfileScript.Export(profile, CustomTypes.All, "1.2.3");
		Assert.Empty(script.Notes);
		var again = Import(CompiledScript.Run(script.Text));

		var state = Assert.Single(again.Computed!).Value;
		Assert.Equal("Ready to \"jump\"", state.Name);
		var expected = BuiltInSources.ConditionIn(profile.Document.Computed!["s"])!;
		// The import gives the stick another alias, and the mode an id from its name.
		Assert.Equal(Text(expected), Text(BuiltInSources.ConditionIn(state)!));

		string Text(ButtonSourceDto source) => ProfileScriptText(source).Replace(again.Devices?.Keys.FirstOrDefault() ?? "stick", "stick", StringComparison.Ordinal).Replace("Landing", "landing", StringComparison.Ordinal);
		static string ProfileScriptText(ButtonSourceDto source) => JsonSerializer.Serialize(source, ProfileJsonContext.Default.ButtonSourceDto);
	}

	[Fact]
	public void AtAMode_ItStaysAtTheMode()
	{
		var profile = Load(Profile("", layerControls: Hold(_Ready, "other"), layers: $"{Layer("landing")}, {Layer("other")}"));
		var script = ProfileScript.Export(profile, CustomTypes.All, "1.2.3");
		Assert.Contains(" & (", script.Text, StringComparison.Ordinal);
		Assert.Contains("modes.Landing.IsActive)).UseLayer(modes.Other)", script.Text, StringComparison.Ordinal);
		var again = Import(CompiledScript.Run(script.Text));
		Assert.Null(again.Computed);
		Assert.Equal(CombinationKind.All, Assert.IsType<GroupSourceDto>(Assert.Single(again.LayerControls!.Value).Source).Of);
	}

	/// <summary>A route can't have one itself. What a mode shares with it is that state too.</summary>
	[Fact]
	public void ForARoute_ItIsAState_ThatAModeSharesWithIt()
	{
		var ready = new ButtonBinding(0, 1) & new ButtonBinding(0, 2);
		var named = (new ButtonBinding(0, 3) | new ButtonBinding(0, 4)).Named("Either");
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test", Layers = [new("A"), new("B")], CustomTypes = CustomTypes.All,
			Routes = [ready.UseLayer("A"), named.UseLayer("B"), ready.RouteTo(new OutputButtonBinding(1, 1))],
		}).Document;
		Assert.Equal(["Either", null], exported.Computed!.Values.Select(static state => state.Name).OrderDescending());
		Assert.All(exported.LayerControls!.Value, static control => Assert.IsType<ComputedButtonSourceDto>(control.Source));
	}

	/// <summary>An inverted zone in an expression is the zone that other routes use too, and "not" before it.</summary>
	[Fact]
	public void AnInvertedState_IsTheStateAndNot()
	{
		var zone = new AxisBinding(0, Axis.X).InZone(0.5, 1).Named("Far");
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test", Layers = [new("A")], CustomTypes = CustomTypes.All,
			Routes = [(!zone & new ButtonBinding(0, 1)).UseLayer("A"), zone.RouteTo(new OutputButtonBinding(1, 1))],
		}).Document;
		var (id, state) = Assert.Single(exported.Computed!);
		Assert.Equal(("Far", null), (state.Name, state.Inverted));
		Assert.Equal(new NotSourceDto { Source = new ComputedButtonSourceDto { Source = id } }, Assert.IsType<GroupSourceDto>(exported.LayerControls!.Value[0].Source).Parts[0]);
	}

	private static string Zone(string name, string range, string axis = AxisX) =>
		$$"""{ "type": "axisZone", "name": "{{name}}", "settings": { "axis": {{axis}}, {{range}} } }""";

	/// <summary>Zones are at their device, states and modes in a group each, and a state that another one uses is a variable before them.</summary>
	[Fact]
	public void AScript_HasItsZonesStatesAndModesInGroups()
	{
		var low = Zone("Low", "\"min\": -1, \"max\": -0.5");
		var high = Zone("High", "\"min\": 0.5, \"max\": 1");
		var left = Zone("Left", "\"min\": -1, \"max\": 0", AxisX.Replace("\"x\"", "\"y\""));
		var computed = $"""
			"low": {low}, "high": {high}, "left": {left},
			"ready": {State(Group("all", Button1, Read("low")), """, "name": "Ready" """)},
			"go": {State(Group("any", Read("ready"), Read("high"), Button2), """, "name": "Go" """)}
			""";
		var routes = string.Join(", ", Route(Read("go"), 3), Route(Read("left"), 4), Route(Read("ready"), 5));
		var profile = Load(Profile(computed, routes, $"{Hold(Read("go"))}, {Hold(Button2, "other")}", $"{Layer("landing")}, {Layer("other")}"));
		var script = ProfileScript.Export(profile, CustomTypes.All, "1.2.3");
		Assert.Empty(script.Notes);
		Assert.Contains("""
					) switch
					{
						var (x, y) => (
							Self: stick,
							Axes: (
								X: x,
								Y: y
							),
							Buttons: (
								Button1: stick.BindButton(1),
								Button2: stick.BindButton(2)
							),
							Zones: (
								Low: x.InZone(-1, -0.5).ListedAsState().Named("Low"),
								High: x.InZone(0.5, 1).ListedAsState().Named("High"),
								Left: y.InZone(-1, 0).ListedAsState().Named("Left")
							)
						),
					},
			""".ReplaceLineEndings("\n"), script.Text, StringComparison.Ordinal);
		Assert.Contains("""
			var ready = (Stick.Buttons.Button1 & Stick.Zones.Low).Named("Ready");

			var states = (
				Ready: ready,
				Go: (ready | Stick.Zones.High | Stick.Buttons.Button2).Named("Go")
			);

			var modes = (
				Landing: new Layer("Landing"),
				Other: new Layer("Other")
			);
			""".ReplaceLineEndings("\n"), script.Text, StringComparison.Ordinal);
		Assert.Contains("Stick.Zones.Left.RouteTo(", script.Text, StringComparison.Ordinal);
		var again = Import(CompiledScript.Run(script.Text));
		Assert.Equal(["Go", "High", "Left", "Low", "Ready"], again.Computed!.Values.Select(static state => state.Name).Order());
	}

	/// <summary>C# has no tuple of one.</summary>
	[Fact]
	public void AScript_HasASingleOne_InAnObject()
	{
		var computed = $"""
			"low": {Zone("Low", "\"min\": -1, \"max\": -0.5")}, "go": {State(Group("all", Button1, Button2), """, "name": "Go" """)}
			""";
		var script = ProfileScript.Export(Load(Profile(computed, $"{Route(Read("go"))}, {Route(Read("low"), 4)}", Hold(Button2))), CustomTypes.All, "1.2.3");
		foreach (var part in (string[])[
			"stick.BindAxis(Axis.X) switch\n", "\tvar x => (\n", "Zones: new\n", "\tLow = x.InZone(", "var states = new\n{\n\tGo = (", "var modes = new\n{\n\tLanding = new Layer(",
		])
		{
			Assert.Contains(part, script.Text, StringComparison.Ordinal);
		}

		Assert.Equal(["Go", "Low"], Import(CompiledScript.Run(script.Text)).Computed!.Values.Select(static state => state.Name).Order());
	}
}
