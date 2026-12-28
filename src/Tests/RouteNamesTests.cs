using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A route has no name of its own. It is called like its output.</summary>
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
	public void NoSingleOutput_GivesTheInput()
	{
		Assert.Equal("Trigger", NameOf(
			$$"""{ "kind": "macro", "id": "a", "layer": "main", {{Button}}, "onPress": [ { "kind": "press", "output": "vjoy", "button": 1 }, { "kind": "press", "output": "vjoy", "button": 2 } ] }"""));
		Assert.Equal("Right stick · X", NameOf($$"""{ "kind": "zones", "id": "a", "layer": "main", {{Source}}, "zones": [] }"""));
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
