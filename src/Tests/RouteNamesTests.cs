using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A route has no name of its own, unless it is a macro. It is called like its output.</summary>
public sealed class RouteNamesTests
{
	private const string Source = """ "source": { "kind": "axis", "device": "stick", "axis": "x" } """;
	private const string Button = """ "source": { "kind": "button", "device": "stick", "button": 1 } """;

	/// <summary>With names for button 1 of the stick, and for axis X and button 1 of the output.</summary>
	private static string Named(string routes) => Json(routes)
		.Replace("\"name\": \"Right stick\",", """ "name": "Right stick", "buttons": { "1": { "name": "Trigger" } }, """)
		.Replace("\"buttonCount\": 16,", """ "name": "Game", "buttonCount": 16, "axisNames": { "x": "Roll" }, "buttonNames": { "1": "Fire" }, """);

	private static string NameOf(string route)
	{
		var document = ProfileJson.Parse(Named(route));
		return new RouteText(document).Name(Assert.Single(document.Routes!.Value));
	}

	private static string Zone(int number, int button) =>
		$$"""{ "id": "z{{number}}", "min": 0.{{number}}, "max": 0.{{number + 1}}, "target": { "kind": "outputButton", "output": "vjoy", "button": {{button}} } }""";

	[Theory]
	[InlineData("\"Old name\"")]
	[InlineData("\"\"")]
	[InlineData("7")]
	public void AnOldFileLoads_AndLosesTheName(string name)
	{
		var plain = Json(string.Join(",", ButtonRoute, AxisRoute()));
		var old = Json(string.Join(",", ButtonRoute.Replace("\"id\": \"fire\",", $"\"id\": \"fire\", \"name\": {name},"), AxisRoute(extra: $", \"name\": {name}")));
		Assert.NotEqual(plain, old);

		var written = ProfileJson.Write(ProfileJson.Parse(old));

		Assert.Equal(ProfileJson.Write(ProfileJson.Parse(plain)), written);
		Assert.Empty(ProfileValidator.Validate(Load(old)));
		Assert.Equal(["fire", "roll"], ProfileJson.Parse(written).Routes!.Value.Select(static route => route.Id));
	}

	[Fact]
	public void TheOldNameIsNoDifference()
	{
		var routes = ProfileJson.Parse(Json(AxisRoute(extra: ", \"name\": \"A\""))).Routes!.Value;

		Assert.Equal(ProfileJson.Parse(Json(AxisRoute(extra: ", \"name\": \"B\""))).Routes!.Value[0], routes[0]);
	}

	[Fact]
	public void OtherUnknownProperties_AreStillRefused() =>
		Assert.Throws<ProfileException>(() => ProfileJson.Parse(Json(AxisRoute(extra: ", \"title\": \"A\""))));

	[Fact]
	public void OneOutput_GivesItsName()
	{
		Assert.Equal("Roll", NameOf(AxisRoute()));
		Assert.Equal("Fire", NameOf(ButtonRoute));
	}

	[Fact]
	public void AnOutputWithoutAName_IsSaidWithItsDevice() => Assert.Equal("Game · Y", NameOf(AxisRoute(target: "y")));

	[Fact]
	public void SeveralOutputs_GiveTheFirstAndANumber()
	{
		Assert.Equal("Fire", NameOf($$"""{ "kind": "zones", "id": "a", "layer": "main", {{Source}}, "zones": [ {{Zone(1, 1)}} ] }"""));
		Assert.Equal("Fire +2", NameOf($$"""{ "kind": "zones", "id": "a", "layer": "main", {{Source}}, "zones": [ {{Zone(1, 1)}}, {{Zone(2, 2)}}, {{Zone(3, 3)}}, {{Zone(4, 1)}} ] }"""));
		Assert.Equal("Roll +1", NameOf(
			$$"""{ "kind": "fineAxis", "id": "a", "layer": "main", {{Source}}, "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "y" }, "fineScale": 0.5 }"""));
	}

	[Fact]
	public void TheNumberAfterTheFirstOutput_HasTheOthersForItsTooltip()
	{
		RouteText Text(string route, out RouteDto parsed)
		{
			var document = ProfileJson.Parse(Named(route));
			parsed = Assert.Single(document.Routes!.Value);
			return new(document);
		}

		var zones = Text($$"""{ "kind": "zones", "id": "a", "layer": "main", {{Source}}, "zones": [ {{Zone(1, 1)}}, {{Zone(2, 2)}}, {{Zone(3, 3)}}, {{Zone(4, 1)}} ] }""", out var three);
		Assert.Equal("Also to Game · Button 2, Game · Button 3", zones.Also(three));
		Assert.Equal("Main: Fire +2, also to Game · Button 2, Game · Button 3", zones.WithAll("Main: Fire +2", three));

		var fine = Text($$"""{ "kind": "fineAxis", "id": "a", "layer": "main", {{Source}}, "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "y" }, "fineScale": 0.5 }""", out var two);
		Assert.Equal("Also to Game · Y", fine.Also(two));

		var plain = Text(AxisRoute(), out var one);
		Assert.Null(plain.Also(one));
		Assert.Equal("Main: Roll", plain.WithAll("Main: Roll", one));
	}

	/// <summary>The search makes the line and the outputs of a route once and takes all its texts from them.</summary>
	[Fact]
	public void TheSearch_SaysTheSameOfARoute()
	{
		var document = ProfileJson.Parse(Named(string.Join(",",
			AxisRoute(),
			$$"""{ "kind": "zones", "id": "three", "layer": "main", {{Source}}, "zones": [ {{Zone(1, 1)}}, {{Zone(2, 2)}}, {{Zone(3, 3)}}, {{Zone(4, 1)}} ] }""",
			$$"""{ "kind": "fineAxis", "id": "two", "layer": "main", {{Source}}, "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "y" }, "fineScale": 0.5 }""",
			$$"""{ "kind": "macro", "id": "steps", "layer": "main", {{Button}}, "onPress": [ { "kind": "press", "output": "vjoy", "button": 1 } ] }""")));
		var text = new RouteText(document);

		SearchItem[] items = [..SearchItems.Of(new("a", 1, document)).Where(static item => item.Group == SearchGroup.Routes)];

		Assert.Equal(["Roll", "Fire +2", "Roll +1", "Trigger"], items.Select(static item => item.Title));
		Assert.Equal(["from Right stick · X, Main", "from Right stick · X, Main", "from Right stick · X, Main", "macro, Main"], items.Select(static item => item.Detail));
		Assert.Equal([null, "Fire +2, also to Game · Button 2, Game · Button 3", "Roll +1, also to Game · Y", null], items.Select(static item => item.Tip));
		Assert.Equal(document.Routes!.Value.Select(text.Name), items.Select(static item => item.Title));
		Assert.Equal([2, 4, 3, 1], items.Select(static item => Assert.IsType<CardSubject.Control>(item.Of).End.Links.Count()));
	}

	[Fact]
	public void NoSingleOutput_GivesTheInput()
	{
		Assert.Equal("Trigger", NameOf(
			$$"""{ "kind": "macro", "id": "a", "layer": "main", {{Button}}, "onPress": [ { "kind": "press", "output": "vjoy", "button": 1 }, { "kind": "press", "output": "vjoy", "button": 2 } ] }"""));
		Assert.Equal("Right stick · X", NameOf($$"""{ "kind": "zones", "id": "a", "layer": "main", {{Source}}, "zones": [] }"""));
	}

	/// <summary>With a mode "Gimbals" beside Main.</summary>
	private static string TitleOf(string route)
	{
		var document = ProfileJson.Parse(Named(route).Replace("{ \"id\": \"main\" }", """{ "id": "main" }, { "id": "gimbals", "name": "Gimbals" }"""));
		return new RouteText(document).Title(Assert.Single(document.Routes!.Value));
	}

	[Fact]
	public void AmongChanges_ARouteIsCalledByInputOutputAndMode()
	{
		Assert.Equal("Right stick · X → Roll, Main", TitleOf(AxisRoute()));
		Assert.Equal("Trigger → Fire, Main", TitleOf(ButtonRoute));
		Assert.Equal("Right stick · X → Roll, Gimbals", TitleOf(AxisRoute(layer: "gimbals")));
		Assert.Equal("Right stick · X → Game · Y, Main", TitleOf(AxisRoute(target: "y")));
	}

	[Fact]
	public void AmongChanges_SeveralOutputsGiveTheFirstAndANumber_AndAMacroItsSteps()
	{
		Assert.Equal("Right stick · X → Fire +2, Main", TitleOf(
			$$"""{ "kind": "zones", "id": "a", "layer": "main", {{Source}}, "zones": [ {{Zone(1, 1)}}, {{Zone(2, 2)}}, {{Zone(3, 3)}} ] }"""));
		Assert.Equal("Trigger → 2 steps, Gimbals", TitleOf(
			$$"""{ "kind": "macro", "id": "a", "layer": "gimbals", {{Button}}, "onPress": [ { "kind": "press", "output": "vjoy", "button": 1 }, { "kind": "press", "output": "vjoy", "button": 2 } ] }"""));
	}

	private static RouteText NamedText => new(ProfileJson.Parse(Named("")));

	private static Endpoint Input(string axis, string device = "stick") =>
		NamedText.Source(new DeviceAxisSourceDto { Device = device, Axis = Enum.Parse<Axis>(axis) });

	/// <summary>The links in square brackets.</summary>
	private static string Marked(Endpoint end, string text) =>
		string.Concat(end.PiecesOf(text).Select(piece => piece.End is null ? text[piece.From..piece.To] : $"[{text[piece.From..piece.To]}]"));

	[Fact]
	public void OnlyTheNameInAText_IsALink()
	{
		var fire = NamedText.Target(new OutputButtonTargetDto { Output = "vjoy", Button = 1 });
		var x = Input("X");

		Assert.Equal("[Fire]", Marked(fire, "Fire"));
		Assert.Equal("[Fire] +2", Marked(fire, "Fire +2"));
		Assert.Equal("Main: [Fire] (blend)", Marked(fire, "Main: Fire (blend)"));
		Assert.Equal("Something else", Marked(fire, "Something else"));
		Assert.Equal("[X]", Marked(x, "X"));
		Assert.Equal("[Right stick · X]", Marked(x, "Right stick · X"));
	}

	[Fact]
	public void EveryControlOfAJoinedName_IsALinkOfItsOwn()
	{
		var both = Endpoint.Join([Input("X"), Input("Y")], " + ");

		Assert.Equal("[X] + [Y]", Marked(both, "X + Y"));
		Assert.Equal(["X", "Y"], both.PiecesOf("X + Y").Where(static piece => piece.End is not null).Select(static piece => piece.End!.Name));
		Assert.Equal(2, both.Links.Count());
		Assert.Same(both.Parts[0], Endpoint.Join([both.Parts[0]], " + "));
	}

	[Fact]
	public void WhatIsNowhereInTheLists_IsNoLink()
	{
		Endpoint[] ends =
		[
			Input("X", "gone"),
			NamedText.Target(new OutputButtonTargetDto { Output = "gone", Button = 1 }),
			NamedText.Source(new ComputedAxisSourceDto { Source = "gone" }),
			Endpoint.Plain("2 steps"),
		];

		Assert.All(ends, static end =>
		{
			Assert.Empty(end.Links);
			Assert.Equal(end.Name, Marked(end, end.Name));
		});
		Assert.Single(Input("X").Links);
	}

	[Fact]
	public void AStep_HasTheOutputThatItPresses()
	{
		Assert.Equal("Fire", NamedText.Target(new PressDto { Output = "vjoy", Button = 1 })?.Name);
		Assert.Equal("Fire", NamedText.Target(new ReleaseDto { Output = "vjoy", Button = 1 })?.Name);
		Assert.Null(NamedText.Target(new WaitDto { DurationMs = 5 }));
	}
}
