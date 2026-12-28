using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What a route reads from an axis that rests at an end of its travel.</summary>
public sealed class AxisReadingTests
{
	private const string Low = """{ "kind": "min" }""";
	private const string High = """{ "kind": "max" }""";
	private const string Center = """{ "kind": "center" }""";
	private const string Elsewhere = """{ "kind": "value", "value": -0.8 }""";

	private static string Source(string extra = "", string axis = "x") =>
		$$"""{ "kind": "axis", "device": "stick", "axis": "{{axis}}"{{extra}} }""";

	private static string Axis(string source = "", string route = "") =>
		$$"""
		{ "kind": "axis", "id": "roll", "layer": "main", "source": {{Source(source)}},
		  "target": { "output": "vjoy", "axis": "x" }{{route}} }
		""";

	private static string Merged(string first = "", string second = "", string secondRoute = "") =>
		$$"""
		{ "kind": "mergedAxis", "id": "roll", "layer": "main",
		  "first": { "source": {{Source(first)}} }, "second": { "source": {{Source(second, "y")}}{{secondRoute}} },
		  "target": { "output": "vjoy", "axis": "x" } }
		""";

	private static string Zones(string source = "") =>
		$$"""
		{ "kind": "zones", "id": "roll", "layer": "main", "source": {{Source(source)}},
		  "zones": [ { "id": "z", "min": 0.5, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } } ] }
		""";

	private static string Fine(string source = "", string route = "") =>
		$$"""
		{ "kind": "fineAxis", "id": "roll", "layer": "main", "source": {{Source(source)}},
		  "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "y" }, "fineScale": 0.2{{route}} }
		""";

	private static string AbsoluteRelative(string source = "") =>
		$$"""
		{ "kind": "absoluteRelative", "id": "roll", "layer": "main", "source": {{Source(source)}},
		  "increase": { "output": "vjoy", "axis": "x" }, "decrease": { "output": "vjoy", "axis": "y" } }
		""";

	private static string Lever(string source = "") =>
		$$""", "modifier": { "kind": "axisValue", "source": {{Source(source, "y")}} }""";

	/// <summary>X and Y of the stick both rest there.</summary>
	private static LoadedProfile Profile(string route, string? neutral, string? name = null)
	{
		var entry = $$"""{ {{(name is null ? "" : $"\"name\": \"{name}\", ")}}"neutral": {{neutral}} }""";
		var json = Json(route);
		return Load(neutral is null
			? json
			: json.Replace("\"identities\"", "\"axes\": { \"x\": " + entry + ", \"y\": " + entry + " }, \"identities\""));
	}

	private static ImmutableArray<IConfigurableRoute> Compile(string route, string? neutral)
	{
		var profile = Profile(route, neutral);
		return ProfileCompiler.Compile(profile, profile.Devices.Keys.ToDictionary(static alias => alias, static _ => 0)).Routes;
	}

	private static AxisBinding Binding(string route, string? neutral) =>
		Assert.IsType<AxisBinding>(Assert.IsType<AxisRoute>(Assert.Single(Compile(route, neutral))).Source);

	/// <summary>The compiled route written as a profile again, to see the bindings inside it.</summary>
	private static T Written<T>(string route, string? neutral) where T : RouteDto =>
		Assert.IsType<T>(Assert.Single(ProfileExporter
			.Export(new() { Name = "Test", Routes = Compile(route, neutral) }).Document.Routes!.Value));

	private static (AxisMode?, bool?) ReadingOf(AxisSourceDto source) =>
		Assert.IsType<DeviceAxisSourceDto>(source) is var axis ? (axis.Mode, axis.Invert) : default;

	private static ProfileProblem[] Errors(string route, string? neutral, string? name = null) =>
		[..ProfileValidator.Validate(Profile(route, neutral, name)).Where(static problem => problem.Severity == ProblemSeverity.Error)];

	[Theory]
	[InlineData("axis", AxisBase.Axis)]
	[InlineData("raw", AxisBase.Raw)]
	public void TheChoice_IsReadAndWritten(string text, AxisBase expected)
	{
		var document = Profile(Axis($", \"base\": \"{text}\""), null).Document;

		Assert.Equal(expected, Assert.IsType<DeviceAxisSourceDto>(Assert.IsType<AxisRouteDto>(document.Routes!.Value[0]).Source).Base);
		Assert.Contains($"\"base\": \"{text}\"", ProfileJson.Write(document));
	}

	[Fact]
	public void WithoutTheChoice_TheFileDoesNotNameIt() =>
		Assert.DoesNotContain("\"base\"", ProfileJson.Write(Profile(Axis(), Low).Document));

	[Theory]
	[InlineData(Low, "", false)]
	[InlineData(High, "", true)]
	[InlineData(Low, ", \"base\": \"axis\"", false)]
	[InlineData(High, ", \"base\": \"axis\"", true)]
	// Reversed by the route too: from the other end, so the two cancel out for an axis that rests high.
	[InlineData(Low, ", \"base\": \"axis\", \"invert\": true", true)]
	[InlineData(High, ", \"base\": \"axis\", \"invert\": true", false)]
	public void FollowingTheAxis_ReadsZeroToOneFromTheRestingEnd(string neutral, string source, bool isInverted) =>
		Assert.Equal(new(0, InputAbstractions.Axis.X, AxisMode.Unsigned, isInverted), Binding(Axis(source), neutral));

	[Fact]
	public void FollowingTheAxis_KeepsTheRoutesOwnSettings()
	{
		var route = Assert.IsType<AxisRoute>(Assert.Single(
			Compile(Axis(", \"base\": \"axis\", \"deadzone\": 0.1", ", \"scale\": 2, \"offset\": -1"), High)));

		Assert.Equal(new AxisBinding(0, InputAbstractions.Axis.X, AxisMode.Unsigned, true, 0.1), route.Source);
		Assert.Equal((2.0, -1.0), (route.Scale, route.Offset));
	}

	[Theory]
	[InlineData(Low)]
	[InlineData(High)]
	public void Raw_IgnoresWhereTheAxisRests(string neutral)
	{
		Assert.Equal(new(0, InputAbstractions.Axis.X), Binding(Axis(", \"base\": \"raw\""), neutral));
		Assert.Equal(new(0, InputAbstractions.Axis.X, AxisMode.Unsigned, true, 0.1),
			Binding(Axis(", \"base\": \"raw\", \"mode\": \"unsigned\", \"invert\": true, \"deadzone\": 0.1"), neutral));
	}

	// Everything that was in a profile before the choice existed.
	[Theory]
	[InlineData(null)]
	[InlineData(Center)]
	[InlineData(Elsewhere)]
	public void AnAxisThatDoesNotRestAtAnEnd_IsReadAsBefore(string? neutral)
	{
		foreach (var choice in (ReadOnlySpan<string>)["", ", \"base\": \"raw\""])
		{
			Assert.Equal(new(0, InputAbstractions.Axis.X), Binding(Axis(choice), neutral));
			Assert.Equal(new(0, InputAbstractions.Axis.X, AxisMode.Signed, true, 0.1),
				Binding(Axis(choice + ", \"mode\": \"signed\", \"invert\": true, \"deadzone\": 0.1"), neutral));
			Assert.Equal(new(0, InputAbstractions.Axis.X, AxisMode.Unsigned),
				Binding(Axis(choice + ", \"mode\": \"unsigned\"", ", \"scale\": 2, \"offset\": -1"), neutral));
		}

		Assert.Equal(new(0, InputAbstractions.Axis.X, AxisMode.Signed, true),
			Binding(Axis(", \"base\": \"axis\", \"invert\": true"), neutral));
		Assert.Empty(Errors(Zones(), neutral));
		Assert.Equal((null, null), ReadingOf(Written<ZonesRouteDto>(Zones(), neutral).Source));
	}

	[Theory]
	[InlineData(", \"mode\": \"signed\"", "")]
	[InlineData(", \"mode\": \"unsigned\"", "")]
	[InlineData(", \"invert\": true", "")]
	[InlineData(", \"deadzone\": 0.1", "")]
	[InlineData("", ", \"scale\": 0.5")]
	[InlineData("", ", \"offset\": 0.5")]
	public void OwnSettingsWithoutTheChoice_AreAnError(string source, string route)
	{
		var problem = Assert.Single(Errors(Axis(source, route), Low));

		Assert.Equal("source.base.missing", problem.Code);
		Assert.Equal("routes[0].source.base", problem.Path);
		Assert.Equal(["roll"], problem.Ids);
		Assert.Empty(Errors(Axis(source + ", \"base\": \"raw\"", route), Low));
		Assert.Throws<ProfileException>(() => Compile(Axis(source, route), Low));
	}

	[Fact]
	public void TheMissingChoice_NamesTheInputAndTheEnd()
	{
		Assert.Equal("Throttle rests at its low end, and this route has settings of its own. Choose how it reads the axis.",
			Assert.Single(Errors(Axis(", \"invert\": true"), Low, "Throttle")).Message);
		Assert.Equal("X of 'Right stick' rests at its high end, and this route has settings of its own. Choose how it reads the axis.",
			Assert.Single(Errors(Axis(", \"invert\": true"), High)).Message);
	}

	[Theory]
	[InlineData(", \"invert\": false, \"deadzone\": 0", ", \"scale\": 1, \"offset\": 0")]
	[InlineData("", ", \"modifier\": { \"kind\": \"curve\", \"exponent\": 2 }")]
	public void ValuesThatDoNotDependOnTheRange_AreNoSettings(string source, string route)
	{
		Assert.Empty(Errors(Axis(source, route), Low));
		Assert.Equal(AxisMode.Unsigned, Binding(Axis(source, route), Low).Mode);
	}

	[Theory]
	[InlineData(null)]
	[InlineData(Low)]
	public void AStatedModeOfARouteThatFollowsTheAxis_IsAnError(string? neutral)
	{
		var problem = Assert.Single(Errors(Axis(", \"base\": \"axis\", \"mode\": \"unsigned\""), neutral));

		Assert.Equal(("source.base.mode", "routes[0].source.mode"), (problem.Code, problem.Path));
	}

	[Fact]
	public void Zones_AreASettingOfTheirOwn()
	{
		Assert.Equal("source.base.missing", Assert.Single(Errors(Zones(), Low)).Code);
		Assert.Equal((AxisMode.Unsigned, true), ReadingOf(Written<ZonesRouteDto>(Zones(", \"base\": \"axis\""), High).Source));
		Assert.Equal((null, null), ReadingOf(Written<ZonesRouteDto>(Zones(", \"base\": \"raw\""), High).Source));
	}

	[Fact]
	public void BothInputsOfAMergedRoute_ChooseForThemselves()
	{
		var followed = Written<MergedAxisRouteDto>(Merged(), High);
		Assert.Equal((AxisMode.Unsigned, true), ReadingOf(followed.First.Source));
		Assert.Equal((AxisMode.Unsigned, true), ReadingOf(followed.Second.Source));

		Assert.Equal("routes[0].second.source.base", Assert.Single(Errors(Merged(secondRoute: ", \"scale\": -1"), High)).Path);

		var mixed = Written<MergedAxisRouteDto>(Merged(second: ", \"base\": \"raw\"", secondRoute: ", \"scale\": -1"), High);
		Assert.Equal((AxisMode.Unsigned, true), ReadingOf(mixed.First.Source));
		Assert.Equal((null, null), ReadingOf(mixed.Second.Source));
	}

	[Fact]
	public void TheOtherRoutes_FollowToo()
	{
		Assert.Equal((AxisMode.Unsigned, true), ReadingOf(Written<FineAxisRouteDto>(Fine(), High).Source));
		Assert.Equal("source.base.missing", Assert.Single(Errors(Fine(route: ", \"scale\": 0.5"), High)).Code);
		Assert.Equal((AxisMode.Unsigned, true), ReadingOf(Written<AbsoluteRelativeRouteDto>(AbsoluteRelative(), High).Source));

		const string mouse = """, "direction": "x" }""";
		const string scroll = """, "axis": "vertical" }""";
		var toMouse = $$"""{ "kind": "axisToMouse", "id": "m", "layer": "main", "source": {{Source()}}""" + mouse;
		var toScroll = $$"""{ "kind": "axisToScroll", "id": "s", "layer": "main", "source": {{Source()}}""" + scroll;
		Assert.Equal((AxisMode.Unsigned, true), ReadingOf(Written<AxisToMouseRouteDto>(toMouse, High).Source));
		Assert.Equal((AxisMode.Unsigned, true), ReadingOf(Written<AxisToScrollRouteDto>(toScroll, High).Source));
	}

	[Fact]
	public void AnAxisInsideAModifier_ReadsTheRawTravelUnlessItSaysOtherwise()
	{
		Assert.Empty(Errors(Axis(route: Lever(", \"invert\": true")), High));
		Assert.Equal((null, true), Inner(", \"invert\": true"));
		Assert.Equal((null, null), Inner(", \"base\": \"raw\""));
		Assert.Equal((AxisMode.Unsigned, true), Inner(", \"base\": \"axis\""));
		Assert.Equal("source.base.mode", Assert.Single(Errors(Axis(route: Lever(", \"base\": \"axis\", \"mode\": \"signed\"")), High)).Code);

		(AxisMode?, bool?) Inner(string source) =>
			ReadingOf(Assert.IsType<AxisValueDto>(Written<AxisRouteDto>(Axis(route: Lever(source)), High).Modifier).Source);
	}
}
