using System.Text.RegularExpressions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;
using Measured = SharpSticks.Tests.MeasuredValueTests.Measured;
using Quantity = SharpSticks.Tests.MeasuredValueTests.Quantity;

namespace SharpSticks.Tests;

/// <summary>Smoothing in a profile and in a script: as a step of a route, on an output axis, and on an axis that is made from a value.</summary>
public sealed class SmoothingProfileTests
{
	private const string All = """{ "ignoreSpikesMs": 20, "overMs": 80, "followFastMoves": 0.5, "fallingMs": 300, "fullTravelMs": 1000 }""";

	private static string Step(string smoothing) => smoothing == "{}" ? """{ "kind": "smoothing" }""" : """{ "kind": "smoothing", """ + smoothing[1..];

	private static readonly Smoothing _All = new()
	{
		IgnoreSpikes = TimeSpan.FromMilliseconds(20), Over = TimeSpan.FromMilliseconds(80), FollowFastMoves = 0.5, Falling = TimeSpan.FromMilliseconds(300),
		FullTravel = TimeSpan.FromMilliseconds(1000),
	};

	/// <param name="modifier">Of the first route.</param>
	/// <param name="output">Of its output axis.</param>
	/// <param name="axis">Of the axis from a value, which the second route reads.</param>
	private static LoadedProfile Profile(string? modifier = null, string? output = null, string? axis = null) => Load(Json($$"""
		{ "kind": "axis", "id": "r", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "target": { "output": "vjoy", "axis": "x" }{{(modifier is null ? "" : ", \"modifier\": " + modifier)}} },
		{ "kind": "axis", "id": "v", "layer": "main", "source": { "kind": "computed", "source": "a" }, "target": { "output": "vjoy", "axis": "y" } }
		""").Replace("\"curves\": {", $$"""
		"computed": {
		  "fine": { "type": "test.measured", "name": "Crime stat", "settings": { "of": "fine" } },
		  "a": { "type": "valueAxis", "name": "Wanted", "settings": { "value": { "kind": "computed", "source": "fine" }, "points": [{ "number": 0, "at": 0 }, { "number": 5, "at": 1 }]{{(axis is null ? "" : ", \"smoothing\": " + axis)}} } }
		}, "curves": {
		""").Replace("\"deviceId\": 1", "\"deviceId\": 1" + (output is null ? "" : $$""", "smoothed": { "x": {{output}} }""")));

	private static ImmutableArray<ProfileProblem> Problems(LoadedProfile profile) => [..ProfileValidator.Validate(profile, MeasuredValueTests.Asked)];

	private static CompiledProfile Compile(LoadedProfile profile, string device = "stick") => ProfileCompiler.Compile(profile, new Dictionary<string, int> { [device] = 0 }, CustomTypes.All);

	[Theory]
	[InlineData("{}", "new Smoothing()", ".Smoothed()")]
	[InlineData("""{ "overMs": 80 }""", "new Smoothing { Over = TimeSpan.FromMilliseconds(80) }", ".Smoothed(over: TimeSpan.FromMilliseconds(80))")]
	[InlineData(All, "new Smoothing { IgnoreSpikes = TimeSpan.FromMilliseconds(20), Over = TimeSpan.FromMilliseconds(80), FollowFastMoves = 0.5, Falling = TimeSpan.FromMilliseconds(300), FullTravel = TimeSpan.FromMilliseconds(1000) }",
		".Smoothed(over: TimeSpan.FromMilliseconds(80), ignoreSpikes: TimeSpan.FromMilliseconds(20), followFastMoves: 0.5, falling: TimeSpan.FromMilliseconds(300), fullTravel: TimeSpan.FromMilliseconds(1000))")]
	public void ItIsTheSame_InAProfile_InAScript_AndAfterAnImport(string smoothing, string step, string call)
	{
		var expected = smoothing == All ? _All : smoothing == "{}" ? new() : new Smoothing { Over = TimeSpan.FromMilliseconds(80) };
		var profile = Profile(Step(smoothing), smoothing, smoothing);
		Assert.DoesNotContain(Problems(profile), static found => found.Severity == ProblemSeverity.Error);
		Assert.Equal(ProfileDocument.SmoothingFormatVersion, ProfileJson.Parse(ProfileJson.Write(profile.Document)).FormatVersion);

		var compiled = Compile(profile);
		AssertHas(compiled.Routes, compiled.SmoothedOutputs);

		var script = ProfileScript.Export(profile, CustomTypes.All, "1.2.3");
		Assert.Equal(ProfileScript.Export(Profile(), CustomTypes.All, "1.2.3").Notes, script.Notes);
		// A long one goes over several lines.
		Assert.Contains("modifier: " + step, Regex.Replace(script.Text.Replace(",\n", ", ", StringComparison.Ordinal), @"\s+", " ").Replace(", }", " }", StringComparison.Ordinal), StringComparison.Ordinal);
		Assert.Contains(".AsAxis(0, 5)" + call, script.Text, StringComparison.Ordinal);
		Assert.Contains("SmoothedOutputs =", script.Text, StringComparison.Ordinal);
		var ran = CompiledScript.Run(script.Text, MeasuredValueTests.InScript);
		AssertHas(ran.Routes, ran.SmoothedOutputs);

		var again = ProfileExporter.Export(new() { Name = "again", CustomTypes = CustomTypes.All, Routes = compiled.Routes, SmoothedOutputs = compiled.SmoothedOutputs }).Document;
		var back = Compile(LoadedProfile.FromDocument(again), "device0");
		AssertHas(back.Routes, back.SmoothedOutputs);

		void AssertHas(ImmutableArray<IConfigurableRoute> routes, ImmutableArray<SmoothedAxisOutput> outputs)
		{
			var axes = routes.Cast<AxisRoute>().ToArray();
			Assert.Equal(expected, axes[0].Modifier);
			Assert.Equal(expected, Assert.IsType<ValueAxis>(axes[1].Source).Smoothing);
			var output = Assert.Single(outputs);
			Assert.Equal((new OutputAxisBinding(1, Axis.X), expected), (output.Output, output.Smoothing));
		}
	}

	[Fact]
	public void OnlyAProfileWithIt_NeedsANewerApp()
	{
		Assert.Equal(ProfileDocument.ValueAxisFormatVersion, Version(Profile()));
		Assert.Equal(ProfileDocument.SmoothingFormatVersion, Version(Profile(Step("{}"))));
		Assert.Equal(ProfileDocument.SmoothingFormatVersion, Version(Profile($$"""{ "kind": "chain", "steps": [{ "kind": "curve", "max": 0.5 }, {{Step("{}")}}] }""")));
		Assert.Equal(ProfileDocument.SmoothingFormatVersion, Version(Profile(output: "{}")));
		Assert.Equal(ProfileDocument.SmoothingFormatVersion, Version(Profile(axis: "{}")));

		static int Version(LoadedProfile profile) => ProfileJson.Parse(ProfileJson.Write(profile.Document)).FormatVersion;
	}

	[Theory]
	[InlineData("""{ "ignoreSpikesMs": 201 }""", "ignoreSpikesMs")]
	[InlineData("""{ "overMs": -1 }""", "overMs")]
	[InlineData("""{ "followFastMoves": 1.5 }""", "followFastMoves")]
	[InlineData("""{ "fallingMs": -1 }""", "fallingMs")]
	[InlineData("""{ "fullTravelMs": -1 }""", "fullTravelMs")]
	public void NumbersOutsideOfTheirLimits_AreProblems(string smoothing, string setting)
	{
		AssertProblem(Profile(Step(smoothing)), "routes[0].modifier." + setting);
		AssertProblem(Profile(output: smoothing), "outputs.vjoy.smoothed.x." + setting);
		AssertProblem(Profile(axis: smoothing), "computed.a.settings.smoothing." + setting);

		static void AssertProblem(LoadedProfile profile, string path) => Assert.Equal(path, Assert.Single(Problems(profile), static found => found.Severity == ProblemSeverity.Error).Path);
	}

	/// <summary>The names that the page sends while somebody drags a slider.</summary>
	[Fact]
	public void EachOne_CanBeTuned()
	{
		var profile = Profile($$"""{ "kind": "chain", "steps": [{ "kind": "curve", "max": 0.5 }, {{Step("{}")}}] }""", "{}", "{}");
		string[] ids = [CurveTunes.InsideStep(CurveTunes.OfRoute("r"), 1), CurveTunes.OfOutput("vjoy", Axis.X), CurveTunes.OfAxis("a")];
		foreach (var id in ids)
		{
			var found = Assert.IsType<SmoothingDto>(CurveTunes.Find(profile.Document, id));
			var changed = Assert.IsType<SmoothingDto>(CurveTunes.With(found, new Dictionary<string, double>
			{
				["ignoreSpikesMs"] = 20, ["overMs"] = 80, ["followFastMoves"] = 0.5, ["fallingMs"] = 300, ["fullTravelMs"] = 1000,
			}, out _));
			Assert.Equal(_All with { Id = id }, ProfileCompiler.CompileTuned(profile, new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All, id, changed));
			Assert.Null(CurveTunes.With(found, new Dictionary<string, double> { ["ignoreSpikesMs"] = 201 }, out var refusal));
			Assert.Equal("curve.value", refusal.Code);
			Assert.Null(CurveTunes.With(found, new Dictionary<string, double> { ["followFastMoves"] = 1.1 }, out _));
		}

		// As it is compiled, each has the name by which it is found.
		var compiled = ProfileCompiler.Compile(profile, new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All, isTunable: true);
		var axes = compiled.Routes.Cast<AxisRoute>().ToArray();
		Assert.Equal(ids.AsEnumerable(), (string?[])[
			Assert.IsType<Smoothing>(Assert.IsType<ModifierChain>(axes[0].Modifier).Steps[1]).Id,
			compiled.SmoothedOutputs[0].Smoothing.Id,
			Assert.IsType<ValueAxis>(axes[1].Source).Smoothing!.Id,
		]);
	}

	[Fact]
	public void TheTwoOutputsOfAFineAxis_ShouldBeSmoothedAlike()
	{
		Assert.Contains(Of("""{ "x": { "overMs": 80 } }"""), static found => found is { Code: "fine-axis.smoothing", Path: "routes[0]" });
		Assert.Contains(Of("""{ "x": { "overMs": 80 }, "y": { "overMs": 90 } }"""), static found => found.Code == "fine-axis.smoothing");
		// 50 is the usual one.
		Assert.DoesNotContain(Of("""{ "x": { "overMs": 50 }, "y": {} }"""), static found => found.Code == "fine-axis.smoothing");
		Assert.DoesNotContain(Of("{}"), static found => found.Code == "fine-axis.smoothing");

		static ImmutableArray<ProfileProblem> Of(string smoothed) => Problems(Load(Json("""
			{ "kind": "fineAxis", "id": "f", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "y" }, "fineScale": 0.2 }
			""").Replace("\"deviceId\": 1", "\"deviceId\": 1, \"smoothed\": " + smoothed)));
	}

	/// <summary>A lever goes from 0 to 1, so its whole travel is that.</summary>
	[Fact]
	public void AnAxisFromAValue_GoesThereOverTime_AndFromARestAtOnce()
	{
		var ship = Guid.NewGuid().ToString("N");
		using var fakes = new FakeDeviceManager();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).Build();
		var fine = new Measured { Of = Quantity.Fine, Ship = ship };
		using var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = fakes.InputDevices, OutputDeviceFactory = fakes.OutputDeviceFactory, TimeSource = fakes.TimeSource, HostInput = fakes.HostInput,
			Routes =
			[
				fine.AsAxis(0, 5).Smoothed(TimeSpan.FromMilliseconds(100)).RouteTo(output.BindAxis(Axis.X)),
				fine.AsAxis(0, 5).Smoothed(TimeSpan.Zero, fullTravel: TimeSpan.FromMilliseconds(400)).RouteTo(output.BindAxis(Axis.Y)),
			],
		});
		Assert.Equal((0.2, 0.2), After(1, 1));
		After(5, 1);
		var (soft, limited) = After(5, 100);
		Assert.Equal(1.0 - 0.8 * Math.Exp(-1.0), soft, 2);
		Assert.Equal(0.45, limited, 2);
		Assert.Equal((1.0, 1.0), After(5, 2000));
		// Without data it rests at once, and it doesn't come back from there.
		Assert.Equal((0.0, 0.0), After(null, 1));

		(double, double) After(double? number, int milliseconds)
		{
			if (number is { } now)
			{
				Measured.Now[(ship, Quantity.Fine)] = now;
			}
			else
			{
				Measured.Now.TryRemove((ship, Quantity.Fine), out _);
			}

			for (; milliseconds > 0; milliseconds--)
			{
				fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(1));
				runtime.ProcessFrame();
			}

			return (Math.Round(output.GetAxisValue(Axis.X), 4), Math.Round(output.GetAxisValue(Axis.Y), 4));
		}
	}
}
