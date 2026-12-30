using System.Globalization;
using SharpSticks.ProfileEditor;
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
	public void AnAxisInsideAModifier_FollowsTheSameRule()
	{
		Assert.Equal((AxisMode.Unsigned, true), Inner(""));
		Assert.Equal((null, null), Inner(", \"base\": \"raw\""));
		Assert.Equal((null, true), Inner(", \"base\": \"raw\", \"invert\": true"));
		Assert.Equal((AxisMode.Unsigned, true), Inner(", \"base\": \"axis\""));
		Assert.Equal((AxisMode.Unsigned, null), Inner(", \"base\": \"axis\", \"invert\": true"));
		Assert.Equal("source.base.mode", Assert.Single(Errors(Axis(route: Lever(", \"base\": \"axis\", \"mode\": \"signed\"")), High)).Code);

		(AxisMode?, bool?) Inner(string source) =>
			ReadingOf(Assert.IsType<AxisValueDto>(Written<AxisRouteDto>(Axis(route: Lever(source)), High).Modifier).Source);
	}

	[Theory]
	[InlineData(", \"mode\": \"signed\"")]
	[InlineData(", \"mode\": \"unsigned\"")]
	[InlineData(", \"invert\": true")]
	[InlineData(", \"deadzone\": 0.1")]
	public void SettingsOfALeverWithoutTheChoice_AreAnError(string source)
	{
		var problem = Assert.Single(Errors(Axis(route: Lever(source)), Low, "Brake"));

		Assert.Equal(("source.base.missing", "routes[0].modifier.source.base"), (problem.Code, problem.Path));
		Assert.Equal("Brake rests at its low end, and this lever has settings of its own. Choose how it reads the axis.", problem.Message);
		Assert.Empty(Errors(Axis(route: Lever(source)), Center));
	}

	/// <summary>A lever that nobody described is read as before, also a slider, which most likely rests at an end.</summary>
	[Theory]
	[InlineData("slider1", null)]
	[InlineData("z", null)]
	[InlineData("z", Center)]
	[InlineData("z", Elsewhere)]
	public void OnlyAStoredRestingPositionCounts(string axis, string? neutral)
	{
		var route = Blend(axis);
		var profile = Load(neutral is null ? Json(route) : Json(route).Replace("\"identities\"", $$""" "axes": { "{{axis}}": { "neutral": {{neutral}} } }, "identities" """));
		var compiled = ProfileCompiler.Compile(profile, new Dictionary<string, int> { ["stick"] = 0 }).Routes;

		var lever = Assert.IsType<AxisBinding>(Assert.Single(Assert.IsType<BlendedAxisCurve>(Assert.IsType<AxisRoute>(Assert.Single(compiled)).Modifier).ModifierAxes));
		Assert.Equal((AxisMode.Signed, false), (lever.Mode, lever.Invert));
		Assert.DoesNotContain(ProfileValidator.Validate(profile), static problem => problem.Code is "lever.half-dead" or "source.base.missing");
	}

	/// <summary>A position at the very end is that end: there is no travel beyond it, so no center either.</summary>
	[Theory]
	[InlineData("-1", AxisEnd.Low)]
	[InlineData("1", AxisEnd.High)]
	[InlineData("-0.99", null)]
	[InlineData("0", null)]
	public void APositionAtAnEnd_IsThatEnd(string value, AxisEnd? expected)
	{
		var profile = Profile(Axis(), $$"""{ "kind": "value", "value": {{value}} }""");

		Assert.Equal(expected, AxisReading.RestingEnd(profile.Devices["stick"], InputAbstractions.Axis.X));
		Assert.Equal(expected is null ? AxisMode.Signed : AxisMode.Unsigned, Binding(Axis(), $$"""{ "kind": "value", "value": {{value}} }""").Mode);
	}

	private static string Blend(string axis = "z", string source = "") =>
		$$"""
		{ "kind": "axis", "id": "roll", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" },
		  "target": { "output": "vjoy", "axis": "x" },
		  "modifier": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0 },
		    "factors": [ { "kind": "axisValue", "source": {{Source(source, axis)}} } ] } }
		""";

	private static string BlendProfile(string neutral, string source = "", string more = "") =>
		Json(Blend(source: source) + more).Replace("\"identities\"", $$""" "axes": { "z": { "name": "BrakeLever", "neutral": {{neutral}} } }, "identities" """);

	/// <summary>The brake lever of a real profile: "rests at" is stored as the position -1, and the blend says nothing about it.</summary>
	[Theory]
	[InlineData("""{ "kind": "value", "value": -1 }""", "", 0.0, 0.5, 1.0)]
	[InlineData(Low, "", 0.0, 0.5, 1.0)]
	[InlineData(Low, ", \"base\": \"raw\"", 0.0, 0.0, 1.0)]
	public void ALeverThatRestsAtItsLowEnd_BlendsFromTheStartOfThePull(string neutral, string source, double atRest, double half, double full)
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(InputAbstractions.Axis.X).AddAxis(InputAbstractions.Axis.Z).Build();
		var output = fakes.AddOutputDevice().AddAxis(InputAbstractions.Axis.X).Build();
		var profile = Load(BlendProfile(neutral, source));
		var compiled = ProfileCompiler.Compile(profile, DeviceMatching.AssignIds(profile.Devices, DeviceMatching.Windows));
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "test", ConnectedDevices = fakes.InputDevices, InputSynthesizer = new FakeInputSynthesizer(),
			MainLayer = compiled.MainLayer, Layers = compiled.Layers, Routes = compiled.Routes,
		});
		var lever = Assert.IsType<AxisBinding>(Assert.Single(Assert.IsType<BlendedAxisCurve>(Assert.IsType<AxisRoute>(Assert.Single(compiled.Routes)).Modifier).ModifierAxes));
		stick.SetAxisValue(InputAbstractions.Axis.X, 0.8);

		Assert.Equal((atRest, half, full), (Pulled(0), Pulled(0.5), Pulled(1)));
		return;

		// The precision curve gives 0, so what is left of the input tells the blend.
		double Pulled(double pull)
		{
			// The fake takes the value in the range of the binding, not the position on the device.
			stick.SetAxisValue(InputAbstractions.Axis.Z, lever.Mode == AxisMode.Unsigned ? pull : pull * 2 - 1);
			runtime.ProcessFrame();
			return Math.Round(1 - output.GetAxisValue(InputAbstractions.Axis.X) / 0.8, 6);
		}
	}

	[Theory]
	[InlineData(Low, "", null)]
	[InlineData(Low, ", \"base\": \"axis\"", null)]
	[InlineData(Low, ", \"base\": \"raw\", \"mode\": \"unsigned\"", null)]
	[InlineData(Low, ", \"base\": \"raw\"", "first")]
	[InlineData(Low, ", \"base\": \"raw\", \"invert\": true", "second")]
	[InlineData(High, ", \"base\": \"raw\", \"mode\": \"signed\"", "second")]
	[InlineData(High, ", \"base\": \"raw\", \"invert\": true", "first")]
	[InlineData(Center, "", null)]
	public void ALeverThatIgnoresItsEnd_IsAWarning(string neutral, string source, string? half)
	{
		var problems = ProfileValidator.Validate(Load(BlendProfile(neutral, source))).Where(static problem => problem.Code == "lever.half-dead").ToList();

		if (half is null)
		{
			Assert.Empty(problems);
			return;
		}

		var problem = Assert.Single(problems);
		Assert.Equal((ProblemSeverity.Warning, "routes[0].modifier.factors[0].source"), (problem.Severity, problem.Path));
		Assert.Equal($"BrakeLever is read from -1 to 1 as a lever, so the {half} half of its pull does nothing.", problem.Message);
	}

	/// <summary>Its edges were written for -1 to 1, so it asks instead of changing without a word.</summary>
	[Fact]
	public void AZoneOnTheSameLever_AsksForTheChoice()
	{
		var zone = ", " + Zones().Replace("\"roll\"", "\"zoom\"").Replace("\"axis\": \"x\"", "\"axis\": \"z\"").Replace("\"min\": 0.5", "\"min\": -0.8");

		var problem = Assert.Single(ProfileValidator.Validate(Load(BlendProfile("""{ "kind": "value", "value": -1 }""", more: zone))),
			static problem => problem.Severity == ProblemSeverity.Error);

		Assert.Equal(("source.base.missing", "routes[1].source.base"), (problem.Code, problem.Path));
	}

	private static string FineWithSwitch(string source = "", string route = "") =>
		Fine(", \"base\": \"raw\"", $$""", "switchAxes": [ { "kind": "axisValue", "source": {{Source(source, "y")}} } ]{{route}}""");

	[Fact]
	public void TheThresholdOfAFineAxis_IsAPositionInTheRange()
	{
		Assert.Empty(Errors(FineWithSwitch(), Low));
		Assert.Empty(Errors(FineWithSwitch(route: ", \"switchThreshold\": 0.6"), Center));
		Assert.Empty(Errors(FineWithSwitch(", \"base\": \"axis\"", ", \"switchThreshold\": 0.6"), Low));
		foreach (var source in (ReadOnlySpan<string>)["", ", \"invert\": true"])
		{
			var problem = Assert.Single(Errors(FineWithSwitch(source, ", \"switchThreshold\": 0.6"), Low));
			Assert.Equal(("source.base.missing", "routes[0].switchAxes[0].source.base"), (problem.Code, problem.Path));
		}
	}

	[Theory]
	[InlineData(0.7, "axis", 0.85)]
	// The library's usual threshold stays out of the file.
	[InlineData(0.8, "axis", null)]
	[InlineData(0.6, "raw", 0.6)]
	[InlineData(null, "axis", 0.95)]
	public void TheThreshold_StaysWhereItWasOnTheDevice(double? threshold, string choice, double? expected)
	{
		var stated = threshold is { } value ? string.Create(CultureInfo.InvariantCulture, $", \"switchThreshold\": {value}") : "";
		var before = Profile(FineWithSwitch(", \"mode\": \"signed\"", stated), Low).Document;

		var after = RouteReading.ChooseInner(before, "roll", "switchAxes[0].source", Enum.Parse<AxisBase>(choice, ignoreCase: true));

		Assert.Equal(expected, Assert.IsType<FineAxisRouteDto>(after.Routes!.Value[0]).SwitchThreshold);
		Assert.Empty(ProfileValidator.Validate(LoadedProfile.FromDocument(after)).Where(static problem => problem.Severity == ProblemSeverity.Error));
	}

	[Fact]
	public void TheChoiceOfALever_IsFoundInsideOtherModifiers()
	{
		var inside = Blend(source: ", \"base\": \"raw\"").Replace("\"modifier\": {", "\"modifier\": { \"kind\": \"whenPressed\", \"buttons\": [ { \"kind\": \"button\", \"device\": \"stick\", \"button\": 1 } ], \"notPressed\": {") + "}";
		var before = ProfileJson.Parse(Json(inside.TrimEnd('}') + "} }").Replace("\"identities\"", $$""" "axes": { "z": { "neutral": {{Low}} } }, "identities" """));
		var use = Assert.Single(RouteReading.InnerUses(before, before.Routes!.Value[0]));

		var after = RouteReading.ChooseInner(before, "roll", use.Input.Path, AxisBase.Axis);

		Assert.Equal("modifier.notPressed.factors[0].source", use.Input.Path);
		Assert.True(use.HasChoice);
		Assert.Equal(AxisBase.Axis, Assert.Single(RouteReading.InnerUses(after, after.Routes!.Value[0])).Input.Source.Base);
	}

	/// <summary>"Set all as detected": one text for all axes, with each route counted once.</summary>
	[Fact]
	public void SeveralRestingPositionsAtOnce_SayTogetherWhatAsks()
	{
		var before = ProfileJson.Parse(Json(Zones().Replace("\"roll\"", "\"zoom\"").Replace("\"axis\": \"x\"", "\"axis\": \"z\"") + ", " + AxisRoute("own", source: "y", target: "y", extra: ", \"scale\": 0.5")
			+ ", " + AxisRoute("plain", source: "z", target: "x")));
		var after = DevicesEdits.SetNeutral(DevicesEdits.SetNeutral(before, "stick", InputAbstractions.Axis.Z, new() { Kind = NeutralKind.Min }), "stick", InputAbstractions.Axis.Y, new() { Kind = NeutralKind.Min });

		Assert.Equal("1 route on these axes now reads them from their resting ends. 2 routes on these axes have settings of their own. Choose how they read them.",
			RouteReading.Describe(before, after, "stick", [InputAbstractions.Axis.Z, InputAbstractions.Axis.Y], out var asks));
		Assert.True(asks);
	}

	/// <summary>A route that has lacked a choice all along, and what came along with the change, are not about it.</summary>
	[Fact]
	public void DevicesThatRestAsBefore_AreNotSaid()
	{
		const string more = """, "scale": 0.5""";
		var before = DevicesEdits.SetNeutral(ProfileJson.Parse(Json(AxisRoute("own", source: "z", target: "y", extra: more))), "stick", InputAbstractions.Axis.Z, new() { Kind = NeutralKind.Min });
		var arrived = ProfileJson.Parse(Json(AxisRoute("own", source: "z", target: "y", extra: more) + ", " + AxisRoute("new", source: "y", target: "x", extra: more)));
		var after = DevicesEdits.SetNeutral(before with { Routes = arrived.Routes }, "stick", InputAbstractions.Axis.Y, new() { Kind = NeutralKind.Min });

		Assert.Null(RouteReading.DescribeDevices(before, after, out var asks));
		Assert.False(asks);
		Assert.Null(RouteReading.DescribeDevices(after with { Devices = null }, after, out asks));
		Assert.False(asks);

		Assert.NotNull(RouteReading.DescribeDevices(before with { Routes = arrived.Routes }, after, out asks));
		Assert.True(asks);
	}

	[Fact]
	public void AnotherRestingPosition_SaysWhatFollowsAndWhatAsks()
	{
		var before = ProfileJson.Parse(Json(Blend() + ", " + Zones().Replace("\"roll\"", "\"zoom\"").Replace("\"axis\": \"x\"", "\"axis\": \"z\"")
			+ ", " + AxisRoute("plain", source: "z", target: "y")));
		var after = DevicesEdits.SetNeutral(before, "stick", InputAbstractions.Axis.Z, new() { Kind = NeutralKind.Min });

		Assert.Equal("1 route and 1 lever on this axis now read it from its resting end. 1 route on this axis has settings of its own. Choose how it reads it.",
			RouteReading.Describe(before, after, "stick", InputAbstractions.Axis.Z, out var asks));
		Assert.True(asks);
		Assert.Equal("1 route and 1 lever on this axis now read its raw travel.", RouteReading.Describe(after, before, "stick", InputAbstractions.Axis.Z, out asks));
		Assert.False(asks);
		Assert.Null(RouteReading.Describe(before, DevicesEdits.SetNeutral(before, "stick", InputAbstractions.Axis.Y, new() { Kind = NeutralKind.Min }), "stick", InputAbstractions.Axis.Y, out _));
	}
}
