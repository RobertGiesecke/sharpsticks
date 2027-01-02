using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>An axis that is split into two halves, in a profile and in a script.</summary>
public sealed class SplitProfileTests
{
	private const string Left = """{ "output": "vjoy", "axis": "x" }""";
	private const string Right = """{ "output": "vjoy", "axis": "y" }""";

	/// <param name="settings">Of the route, each with a comma in front.</param>
	/// <param name="lower">What the half has.</param>
	/// <param name="upper">The same for the other one.</param>
	private static LoadedProfile Profile(string settings = "", string lower = "\"target\": " + Left, string upper = "\"target\": " + Right) => Load(Json($$"""
		{ "kind": "split", "id": "s", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "lower": { {{lower}} }, "upper": { {{upper}} }{{settings}} }
		"""));

	private static ImmutableArray<ProfileProblem> Errors(LoadedProfile profile) => [..ProfileValidator.Validate(profile).Where(static found => found.Severity == ProblemSeverity.Error)];

	private static CompiledProfile Compile(LoadedProfile profile, string device = "stick", bool isTunable = false) =>
		ProfileCompiler.Compile(profile, new Dictionary<string, int> { [device] = 0 }, CustomTypes.All, isTunable: isTunable);

	private static SplitAxisOptions OptionsOf(ImmutableArray<IConfigurableRoute> routes) => Assert.IsType<SplitAxisRoute>(Assert.Single(routes)).Options;

	[Theory]
	[InlineData("", false)]
	[InlineData(""", "splitAt": 0.2, "gap": 0.05, "travel": "fromCenter" """, true)]
	public void ItIsTheSame_InAProfile_InAScript_AndAfterAnImport(string settings, bool hasAll)
	{
		var lower = "\"target\": " + Left + (hasAll ? """, "invert": true, "modifier": { "kind": "curve", "exponent": 2 }""" : "");
		var expected = new SplitAxisOptions
		{
			Lower = new() { OutputBinding = new(1, Axis.X), Invert = hasAll, Modifier = hasAll ? new AxisCurve { Exponent = 2.0 } : null },
			Upper = new() { OutputBinding = new(1, Axis.Y) },
			SplitAt = hasAll ? 0.2 : null, Gap = hasAll ? 0.05 : 0.0, Travel = hasAll ? SplitTravel.FromCenter : SplitTravel.Whole,
		};
		var profile = Profile(settings, lower);
		Assert.Empty(Errors(profile));
		var compiled = Compile(LoadedProfile.FromDocument(ProfileJson.Parse(ProfileJson.Write(profile.Document))));
		Assert.Equal(expected, OptionsOf(compiled.Routes));

		var script = ProfileScript.Export(profile, CustomTypes.All, "1.2.3");
		Assert.Contains(".SplitIntoHalves(new()", script.Text, StringComparison.Ordinal);
		Assert.Equal(expected, OptionsOf(CompiledScript.Run(script.Text).Routes));

		var again = ProfileExporter.Export(new() { Name = "again", Routes = compiled.Routes }).Document;
		Assert.Equal(expected, OptionsOf(Compile(LoadedProfile.FromDocument(again), "device0").Routes));
	}

	[Fact]
	public void OnlyAProfileWithIt_NeedsANewerApp()
	{
		Assert.Equal(14, Version(Profile()));
		Assert.Equal(ProfileDocument.NewestFormatVersion, Version(Profile()));
		Assert.Equal(ProfileDocument.CurrentFormatVersion, Version(Load(Json("""
			{ "kind": "axis", "id": "r", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "target": { "output": "vjoy", "axis": "x" } }
			"""))));

		static int Version(LoadedProfile profile) => ProfileJson.Parse(ProfileJson.Write(profile.Document)).FormatVersion;
	}

	[Theory]
	[InlineData(""", "splitAt": 1 """, "routes[0].splitAt")]
	[InlineData(""", "splitAt": -1.5 """, "routes[0].splitAt")]
	[InlineData(""", "gap": -0.1 """, "routes[0].gap")]
	[InlineData(""", "splitAt": 0.5, "gap": 0.5 """, "routes[0].gap")]
	[InlineData(""", "gap": 1 """, "routes[0].gap")]
	public void ASplitThatLeavesNoTravel_IsAProblem(string settings, string path) => Assert.Equal(path, Assert.Single(Errors(Profile(settings))).Path);

	/// <summary>A lever that goes from 0 to 1 has its middle at 0.5.</summary>
	[Theory]
	[InlineData(0.25, true)]
	[InlineData(-0.25, false)]
	public void TheLimits_AreThoseOfHowTheInputIsRead(double splitAt, bool isFine)
	{
		var document = Profile().Document;
		var split = (SplitAxisRouteDto)document.Routes!.Value[0];
		var errors = Errors(LoadedProfile.FromDocument(document with { Routes = [split with { Source = new DeviceAxisSourceDto { Device = "stick", Axis = Axis.X, Mode = AxisMode.Unsigned }, SplitAt = splitAt }] }));

		Assert.Equal(isFine ? [] : ["routes[0].splitAt"], errors.Select(static found => found.Path));
	}

	[Fact]
	public void BothHalvesOnOneAxis_AreAProblem() =>
		Assert.Contains(Errors(Profile(upper: "\"target\": " + Left)), static found => (found.Code, found.Path) == ("split.same-target", "routes[0].upper.target"));

	[Fact]
	public void AProblemInTheModifierOfAHalf_NamesIt() =>
		Assert.Equal("routes[0].upper.modifier.exponent", Assert.Single(Errors(Profile(upper: "\"target\": " + Right + """, "modifier": { "kind": "curve", "exponent": -1 }"""))).Path);

	[Fact]
	public void AHalfWithoutAnOutput_IsLeftOut()
	{
		var half = Profile(lower: "");
		Assert.Empty(Errors(half));
		Assert.Null(OptionsOf(Compile(half).Routes).Lower);
		var script = ProfileScript.Export(half, CustomTypes.All, "1.2.3");
		Assert.Contains("//TODO: The lower half of the route", script.Text, StringComparison.Ordinal);
		Assert.Null(OptionsOf(CompiledScript.Run(script.Text).Routes).Lower);

		var none = Profile(lower: "", upper: "");
		Assert.Empty(Errors(none));
		Assert.Empty(Compile(none).Routes);
		Assert.Empty(CompiledScript.Run(ProfileScript.Export(none, CustomTypes.All, "1.2.3").Text).Routes);
	}

	[Fact]
	public void Everything_CanBeTuned()
	{
		const string Curve = """, "modifier": { "kind": "curve", "exponent": 2 }""";
		var profile = Profile(lower: "\"target\": " + Left + Curve, upper: "\"target\": " + Right + Curve);
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
		var output = new FakeOutputDevice(1, [Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz], 16);
		using var outputs = new FakeOutputDeviceFactory();
		outputs.Register(output);
		using var runtime = ProfileRuntime.Build(profile, fakes.InputDeviceFactory, outputs, settings: new() { EnableLiveTuning = true });
		stick.SetAxisValue(Axis.X, 0.5);
		Assert.Equal((-1.0, -0.5), Outputs());

		Assert.True(runtime.TryTune("route:s/upper", new Dictionary<string, double> { ["exponent"] = 1 }));
		Assert.Equal((-1.0, 0.0), Outputs());
		Assert.True(runtime.TryTune("route:s", new Dictionary<string, double> { ["gap"] = 0.2 }));
		Assert.Equal((-1.0, -0.25), Outputs());
		// The gap stays as it was set before.
		Assert.True(runtime.TryTune("route:s", new Dictionary<string, double> { ["splitAt"] = -0.2 }));
		Assert.Equal((-1.0, 0.0), Outputs());
		Assert.True(runtime.TryTune("route:s/lower", new Dictionary<string, double> { ["exponent"] = 1 }));
		stick.SetAxisValue(Axis.X, -0.7);
		Assert.Equal((0.0, -1.0), Outputs());

		Assert.False(runtime.TryTune("route:s", new Dictionary<string, double> { ["gap"] = -1 }));
		Assert.False(runtime.TryTune("route:s/middle", new Dictionary<string, double> { ["exponent"] = 1 }));

		(double, double) Outputs()
		{
			runtime.ProcessFrame();
			return (Math.Round(output.GetAxisValue(Axis.X), 9), Math.Round(output.GetAxisValue(Axis.Y), 9));
		}
	}

	[Theory]
	[InlineData("")]
	// Numbers that the validator refuses still give a picture.
	[InlineData(""", "splitAt": 5, "gap": 3 """)]
	public void TheGraph_HasBothHalves(string settings)
	{
		foreach (var lower in (string[])["\"target\": " + Left, ""])
		{
			var profile = Profile(settings, lower);
			Assert.Equal(2, ProfileCompiler.Simulate(profile, profile.Document.Routes!.Value[0])!.Parts.Length);
		}
	}
}