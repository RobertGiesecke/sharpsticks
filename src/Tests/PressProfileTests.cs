using SharpSticks.App;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>The ways in which a button can count, in profiles.</summary>
public sealed class PressProfileTests
{
	private const string One = """{ "kind": "button", "device": "stick", "button": 1 }""";
	private const string Two = """{ "kind": "button", "device": "stick", "button": 2 }""";

	private static string Press(string how, string more = "", string source = One) => $$"""{ "kind": "press", "how": "{{how}}", "source": {{source}}{{more}} }""";

	private static string Route(string source, int button = 3) =>
		$$"""{ "kind": "button", "id": "r-{{button}}", "layer": "main", "source": {{source}}, "target": { "kind": "outputButton", "output": "vjoy", "button": {{button}} } }""";

	private static CompiledProfile Compile(string json) => ProfileCompiler.Compile(Load(json), new Dictionary<string, int> { ["stick"] = 0 }, CustomKinds.Empty);

	private static string[] Problems(string json) => [..ProfileValidator.Validate(Load(json)).Select(static problem => $"{problem.Code} @ {problem.Path}")];

	public static TheoryData<string, IButtonSource> Ways
	{
		get
		{
			var (one, two) = (new ButtonBinding(0, 1), new ButtonBinding(0, 2));
			return new()
			{
				{ Press("tapped"), one.Tapped() },
				{ Press("tapped", """, "ms": 200, "pulseMs": 30"""), one.Tapped(200, 30) },
				{ Press("heldFor"), one.HeldFor() },
				{ Press("heldFor", """, "ms": 500"""), one.HeldFor(500) },
				{ Press("pressedTwice"), one.PressedTwice() },
				{ Press("pressedOnce", """, "pulseMs": 30"""), one.PressedOnce(pulseMs: 30) },
				{ Press("toggled"), one.Toggled() },
				{ Press("toggledOrHeld", """, "ms": 250"""), one.ToggledOrHeld(250) },
				{ Press("pressedWhile", $", \"while\": {Two}"), one.PressedWhile(two) },
				{ Press("pressedWhile", $$""", "while": { "kind": "not", "source": {{Two}} }"""), one.PressedWhile(two.Inverted()) },
				{ Press("tapped", source: Press("heldFor")), one.HeldFor().Tapped() },
			};
		}
	}

	[Theory]
	[MemberData(nameof(Ways), DisableDiscoveryEnumeration = true)]
	public void EachWay_BecomesItsSource_AndTheSameAgain(string stored, IButtonSource expected)
	{
		var json = Json(Route(stored));
		Assert.Empty(Problems(json));
		Assert.Equal(expected, ((ButtonToTargetRoute)Compile(json).Routes.Single()).Source);

		var exported = ProfileExporter.Export(new() { Name = "Test", Routes = [expected.RouteTo(new OutputButtonBinding(1, 3))] });
		Assert.Empty(exported.Problems.Where(static problem => problem.Severity == ProblemSeverity.Error));
		var source = Assert.IsType<ButtonRouteDto>(Assert.Single(exported.Document.Routes!.Value)).Source;
		var again = Assert.IsType<PressSourceDto>(source);
		var written = Assert.IsType<PressSourceDto>(Assert.IsType<ButtonRouteDto>(Load(json).Document.Routes!.Value[0]).Source);
		Assert.Equal((written.How, written.Ms, written.PulseMs, written.While is null), (again.How, again.Ms, again.PulseMs, again.While is null));
	}

	/// <summary>The time of the place, then that of the named settings. What isn't said is left to the levels above.</summary>
	[Fact]
	public void NamedSettings_AreTheTimes()
	{
		var json = SharedSettingsProfileTests.Document(""" "namedSettings": { "quick": { "type": "tapTimes", "name": "Quick", "values": { "heldMs": 100 } } } """,
			$"{Route(Press("heldFor", ", \"settings\": \"quick\""))}, {Route(Press("heldFor", ", \"ms\": 50, \"settings\": \"quick\""), 4)}");
		Assert.Empty(Problems(json));
		var found = Compile(json).Routes.Cast<ButtonToTargetRoute>().Select(static route => Assert.IsType<PressState>(route.Source)).ToArray();
		Assert.Equal([null, 50.0], found.Select(static press => press.Ms));
		Assert.All(found, static press => Assert.NotNull(press.Times));
	}

	/// <summary>They keep their name and stay one thing, in C# and back.</summary>
	[Fact]
	public void NamedSettings_ComeBackFromTheScript()
	{
		var json = SharedSettingsProfileTests.Document(""" "namedSettings": { "quick": { "type": "tapTimes", "name": "Quick", "values": { "heldMs": 100, "longestMs": 120 } } } """,
			$"{Route(Press("heldFor", ", \"settings\": \"quick\""))}, {Route(Press("tapped", ", \"ms\": 50, \"settings\": \"quick\""), 4)}");
		var script = ProfileScript.Export(Load(json), CustomKinds.Empty, "1.2.3").Text;
		Assert.Contains(".HeldFor(times: quick)", script, StringComparison.Ordinal);
		Assert.Contains(".Tapped(50, times: quick)", script, StringComparison.Ordinal);

		var run = CompiledScript.Run(script);
		var made = ProfileExporter.Export(new() { Name = run.Name, Routes = run.Routes, Layers = run.Layers, MainLayer = run.MainLayer, Defaults = run.Defaults }).Document;
		var id = Assert.Single(made.NamedSettings!).Key;
		Assert.Equal([(null, id), (50.0, id)], made.Routes!.Value.Cast<ButtonRouteDto>().Select(static route => Assert.IsType<PressSourceDto>(route.Source)).Select(static press => (press.Ms, press.Settings)));
	}

	[Theory]
	[InlineData("pressedWhile", "", "press.while @ routes[0].source.while")]
	[InlineData("pressedWhile", ", \"while\": { \"kind\": \"button\", \"device\": \"gone\", \"button\": 1 }", "device.missing @ routes[0].source.while.device")]
	[InlineData("tapped", ", \"while\": { \"kind\": \"button\", \"device\": \"stick\", \"button\": 2 }", "value.unexpected @ routes[0].source.while")]
	[InlineData("toggled", ", \"ms\": 20", "value.unexpected @ routes[0].source.ms")]
	[InlineData("heldFor", ", \"pulseMs\": 20", "value.unexpected @ routes[0].source.pulseMs")]
	public void WhatCantBe_IsSaid(string how, string more, string expected)
	{
		var problem = Assert.Single(ProfileValidator.Validate(Load(Json(Route(Press(how, more))))).Where(static problem => problem.Severity == ProblemSeverity.Error));
		Assert.Equal(expected.Split(" @ ")[1], problem.Path);
		if (!expected.StartsWith("device", StringComparison.Ordinal))
		{
			Assert.Equal(expected.Split(" @ ")[0], problem.Code);
		}
	}

	/// <summary>Everything that looks for the uses of an input finds the one in the condition too.</summary>
	[Fact]
	public void TheCondition_IsAUseOfItsInput()
	{
		var document = Load(Json(Route(Press("pressedWhile", $", \"while\": {Two}")))).Document;
		var source = Assert.IsType<ButtonRouteDto>(document.Routes!.Value[0]).Source;
		Assert.Equal([1, 2], Expressions.Inputs(source).OfType<DeviceButtonSourceDto>().Select(static button => button.Button).Order());
		Assert.Equal([1, 2], DocumentParts.Of(document).OfType<DeviceButtonSourceDto>().Select(static button => button.Button).Distinct().Order());
	}

	[Fact]
	public void WhatATapSwitches_HasANameForTheNextProcess()
	{
		var names = Compile(Json(Route(Press("toggledOrHeld")))).HandoverNames;
		Assert.Equal(new ButtonBinding(0, 1), Assert.Single(names.Presses).Value.Button);
		Assert.Empty(names.Toggles);
	}

	[Theory]
	[InlineData("routes[0].source.how", "p-when")]
	[InlineData("routes[0].source.ms", "p-when-ms")]
	[InlineData("routes[0].source.pulseMs", "p-when-pulse")]
	[InlineData("routes[0].source.while", "p-when-while")]
	[InlineData("routes[0].source.while.source.device", "p-when-while")]
	[InlineData("routes[0].source.source.device", "origin-in")]
	public void AProblemLeadsToItsField(string path, string field)
	{
		var document = Load(Json(Route(Press("pressedWhile", $", \"while\": {Two}")))).Document;
		Assert.Equal(field, ProblemField.Of(document, new() { Severity = ProblemSeverity.Error, Code = "test", Path = path, Message = "" }, "main"));
	}

	[Fact]
	public void TheTexts_SayTheWay()
	{
		var document = Load(Json(string.Join(", ", Route(Press("tapped")), Route(Press("pressedWhile", $", \"while\": {Two}"), 4), Route(Press("pressedWhile", $$""", "while": { "kind": "not", "source": {{Two}} }"""), 5)))).Document;
		var texts = new RouteText(document);
		Assert.Equal(["Button 1, tapped", "Button 1, pressed while Right stick.Button 2", "Button 1, pressed while not Right stick.Button 2"],
			document.Routes!.Value.Cast<ButtonRouteDto>().Select(route => texts.Source(route.Source).Name));
	}
}
