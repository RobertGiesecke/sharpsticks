using SharpSticks.App;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Outputs with values of their own in a profile. The lamp here only writes down what it is told, so no device is touched.</summary>
public sealed class ValueOutputProfileTests : IDisposable
{
	internal enum Level { Off, Medium, Full }

	internal readonly record struct Color
	{
		[FollowsAxis] public Level Red { get; init; }
		[FollowsAxis] public Level Green { get; init; }

		[Preview(PreviewAs.Color)] public string? Preview => (Red, Green) == default ? null : $"#{(int)Red * 127:X2}{(int)Green * 127:X2}00";
	}

	/// <summary>Each test has lamps of its own, by their place.</summary>
	[DeriveConfig("test.lamp")]
	internal sealed record Lamp : OutputTarget<Color>
	{
		public required string Place { get; init; }
		public int Number { get; init; } = 1;

		[ConfigIgnore] public static ConcurrentDictionary<string, ConcurrentQueue<string>> Written { get; } = [];

		public override IOutputSink<Color> CreateRuntimeSink(IOutputSinkContext context)
		{
			Say("open");
			return Number == 13 ? throw new IOException("Unlucky.") : new Sink(this);
		}

		private void Say(string what) => Written.GetOrAdd(Place, static _ => []).Enqueue($"{Number} {what}");

		private sealed class Sink(Lamp lamp) : IOutputSink<Color>, IDisposable, IReportsProblem
		{
			public string? Problem => lamp.Number == 9 ? "Nobody is home." : null;
			public void Set(Color value) => lamp.Say($"{value.Red}/{value.Green}");
			public void Release() => lamp.Say("back");
			public void Dispose() => lamp.Say("close");
		}
	}

	/// <summary>One whose value is a single choice.</summary>
	[DeriveConfig("test.dial")]
	internal sealed record Dial : OutputTarget<Level>
	{
		public override IOutputSink<Level> CreateRuntimeSink(IOutputSinkContext context) => throw new NotSupportedException();
	}

	private readonly string _Place = Guid.NewGuid().ToString("N");
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDeviceFactory _Outputs = new();
	private readonly ProfileOutputs<FakeOutputDevice> _Kept;
	private readonly List<IDisposable> _Running = [];

	public ValueOutputProfileTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
		_Outputs.Register(new(1, [Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz], 16));
		_Kept = new(_Outputs);
	}

	public void Dispose()
	{
		foreach (var running in _Running)
		{
			running.Dispose();
		}

		_Kept.Dispose();
		_Fakes.Dispose();
		Lamp.Written.TryRemove(_Place, out _);
	}

	private string[] Said() => Lamp.Written.TryRemove(_Place, out var lines) ? lines.ToArray() : [];

	private static string Pressed(int button) => $$"""{ "kind": "input", "source": { "kind": "button", "device": "stick", "button": {{button}} } }""";
	private static string InMode(string mode) => $$"""{ "kind": "mode", "layer": "{{mode}}" }""";
	private static string Rule(string id, string when, string value = """{ "green": "full" }""") => $$"""{ "id": "{{id}}", "when": {{when}}, "value": {{value}} }""";

	private string Output(string id, params string[] rules) => OutputOf(id, 1, rules);

	private string OutputOf(string id, int number, params string[] rules) =>
		$$"""{ "id": "{{id}}", "type": "test.lamp", "values": { "place": "{{_Place}}", "number": {{number}} }, "rules": [ {{string.Join(",", rules)}} ] }""";

	private static string With(string outputs, string routes = "", string layers = "") => Json(routes, layers).Replace("\"routes\":", $"\"valueOutputs\": [ {outputs} ], \"routes\":");

	private ProfileRuntime<FakeJoystickDevice, FakeOutputDevice> Build(string json)
	{
		var runtime = ProfileRuntime.Build(Load(json), _Fakes.InputDeviceFactory, _Outputs, CustomTypes.All, _Kept);
		_Running.Add(runtime);
		return runtime;
	}

	private static string[] Problems(string json, CustomKinds? kinds = null) =>
		[..ProfileValidator.Validate(Load(json), kinds ?? CustomTypes.All).Select(static problem => $"{problem.Code} @ {problem.Path}")];

	// ---- Hold to test ---------------------------------------------------------------------------------

	private OutputTest Test(int number, string value = """{ "red": "full" }""") => new()
	{
		Output = new() { Id = "new", Type = "test.lamp", Values = new() { ["place"] = _Place, ["number"] = number } },
		Value = JsonNode.Parse(value)!,
	};

	/// <summary>The output with the other number was never applied.</summary>
	[Fact]
	public void ATest_ShowsWhatTheEditorHas()
	{
		var runtime = Build(With(Output("a", Rule("r", Pressed(1)))));
		Said();
		Assert.True(runtime.TestOutput(OutputTest.FromJson(Test(2).ToJson())));
		runtime.ProcessFrame();
		Assert.Equal(["2 open", "2 Full/Off"], Said());

		// Its code refuses, somebody is still typing, or the type isn't there: the profile goes on, and nothing is shown.
		Assert.False(runtime.TestOutput(Test(13)));
		Assert.False(runtime.TestOutput(Test(2, """{ "red": "blinding" }""")));
		Assert.False(runtime.TestOutput(Test(2) with { Output = Test(2).Output with { Type = "test.gone" } }));
		runtime.ProcessFrame();
		Assert.Equal(["13 open", "2 back"], Said().Where(static line => line != "2 close"));

		Assert.True(runtime.TestOutput(Test(2)));
		runtime.ProcessFrame();
		Assert.True(runtime.TestOutput(null));
		runtime.ProcessFrame();
		Assert.Contains("2 back", Said());
	}

	/// <summary>A page that is gone can't say that the button was let go.</summary>
	[Fact]
	public async Task ATest_EndsByItself_WhenNobodySaysThatItIsHeld()
	{
		using var toProfile = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
		using var commands = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, toProfile.ClientSafePipeHandle);
		using var host = new SupervisedRunnerHost(new StreamReader(commands), Stream.Null);
		var shown = System.Threading.Channels.Channel.CreateUnbounded<OutputTest?>();
		host.OfferOutputTest(shown.Writer.TryWrite);
		using var stop = new CancellationTokenSource();
		using var _ = host.StopWhenAsked(stop);
		await using var input = new StreamWriter(toProfile) { AutoFlush = true };
		var token = TestContext.Current.CancellationToken;

		// Before it is sent: on a busy PC the time has begun long before this test hears of it.
		var since = System.Diagnostics.Stopwatch.StartNew();
		await input.WriteLineAsync(RunnerMessage.TestCommand + Test(2).ToJson());
		Assert.Equal(2, (int)(await shown.Reader.ReadAsync(token))!.Output.Values["number"]!);
		Assert.Null(await shown.Reader.ReadAsync(token));
		Assert.InRange(since.Elapsed.TotalSeconds, 0.5, 10.0);

		await input.WriteLineAsync(RunnerMessage.TestCommand + Test(3).ToJson());
		Assert.NotNull(await shown.Reader.ReadAsync(token));
		await input.WriteLineAsync(RunnerMessage.TestCommand);
		Assert.Null(await shown.Reader.ReadAsync(token));
	}

	// ---- The description ------------------------------------------------------------------------------

	[Fact]
	public void TheDescription_SaysWhatItShows_WithThePreviews()
	{
		var schema = Described().Find("test.lamp")!.Schema;
		Assert.Equal(CustomCategories.ValueOutput, schema.Category);
		var shown = schema.Shown!;
		Assert.Equal((CustomValueKinds.Parts, CustomPreviews.Color), (shown.Value, shown.Preview));
		Assert.Equal(["red", "green"], shown.Parts.Select(static part => part.Name));
		Assert.All(shown.Parts, static part => Assert.Equal((CustomValueKinds.Enum, "\"off\"", false), (part.Value, part.DefaultJson, part.Required)));
		Assert.Equal(["off", "medium", "full"], shown.Parts[0].Options);

		Assert.Equal("#00FE00", shown.Find(JsonNode.Parse("""{ "green": "full" }""")));
		Assert.Equal("#FE7F00", shown.Find(JsonNode.Parse("""{ "red": "full", "green": "medium" }""")));
		// It has none if the code says so, or nobody knows the value.
		Assert.Null(shown.Find(JsonNode.Parse("{}")));
		Assert.Null(shown.Find(JsonNode.Parse("""{ "red": "blinding" }""")));

		var dial = Described().Find("test.dial")!.Schema.Shown!;
		Assert.Equal((CustomValueKinds.Enum, null), (dial.Value, dial.Preview));
	}

	/// <summary>As a program without the code gets them.</summary>
	private static CustomKinds Described()
	{
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			CustomTypes.All.WriteSchemas(writer);
		}

		using var json = JsonDocument.Parse(stream.ToArray());
		return CustomKinds.ReadSchemas(json.RootElement);
	}

	// ---- While it runs ------------------------------------------------------------------------------

	/// <summary>The profile has nothing but rules, and still reads the stick.</summary>
	[Fact]
	public void TheFirstRuleThatHolds_Counts()
	{
		var running = Build(With(Output("o", Rule("w1", Pressed(1)), Rule("w2", Pressed(2), """{ "red": "full", "green": "medium" }"""))));
		Assert.Equal(["1 open"], Said());
		_Stick.PressButton(2);
		running.ProcessFrame();
		Assert.Equal(["1 Full/Medium"], Said());
		_Stick.PressButton(1);
		running.ProcessFrame();
		Assert.Equal(["1 Off/Full"], Said());
		running.Dispose();
		Assert.Equal(["1 back", "1 close"], Said());
	}

	[Fact]
	public void AMode_CountsWithItsChildren()
	{
		const string layers = """{ "id": "flight" }, { "id": "landing", "base": "flight" }""";
		var json = With(Output("o", Rule("w1", InMode("flight"))), layers: layers)
			.Replace("\"layerControls\": [", """ "layerControls": [ { "id": "c", "kind": "hold", "layer": "landing", "source": { "kind": "button", "device": "stick", "button": 1 } }""");
		var running = Build(json);
		running.ProcessFrame();
		Said();
		_Stick.PressButton(1);
		running.ProcessFrame();
		Assert.Equal(["1 Off/Full"], Said());
		_Stick.ReleaseButton(1);
		running.ProcessFrame();
		Assert.Equal(["1 back"], Said());
	}

	[Fact]
	public void AWatcher_NeverOpensIt_AndOneWithoutRulesIsNotOpened()
	{
		using var watcher = ProfileRuntime.Build(Load(With(Output("o", Rule("w1", Pressed(1))))), _Fakes.InputDeviceFactory, WatchOutputDeviceFactory.Instance, CustomTypes.All);
		_Stick.PressButton(1);
		watcher.ProcessFrame();
		Build(With(Output("o"))).ProcessFrame();
		Assert.Empty(Said());
	}

	[Fact]
	public void TheReleaseAfterACrash_GivesEachBack()
	{
		var profile = Load(With(string.Join(",", OutputOf("a", 1, Rule("w1", Pressed(1))), OutputOf("b", 13, Rule("w2", Pressed(1))), OutputOf("c", 3, Rule("w3", Pressed(1))), OutputOf("d", 4))));
		var failures = new List<Exception>();
		ExtensionOutputRelease.Run(ExtensionOutputRelease.NeededFor(profile)!, CustomTypes.All, null, failures.Add);
		Assert.Equal(["1 open", "1 back", "1 close", "13 open", "3 open", "3 back", "3 close"], Said());
		Assert.Equal("Unlucky.", Assert.Single(failures).Message);
	}

	/// <summary>The page finds the output by its id, not by its settings.</summary>
	[Fact]
	public async Task WhyItDoesNotWork_ComesWithItsId()
	{
		var running = Build(With(OutputOf("dark", 9, Rule("w1", Pressed(1)))));
		var got = new TaskCompletionSource<(SetupPartKind, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
		using var reporter = running.ReportTo(message =>
		{
			if (LiveProblemsReader.TryRead(message, out var problems) && problems.MoveNext())
			{
				got.TrySetResult((problems.Kind, problems.Key, problems.Text));
			}
		});
		reporter.Watch(new() { Number = 1, Profile = "test", Controls = true });
		for (var round = 0; round < 200 && !got.Task.IsCompleted; round++)
		{
			running.ProcessFrame();
			await Task.Delay(10, TestContext.Current.CancellationToken);
		}

		Assert.Equal((SetupPartKind.ValueOutput, "dark", "Nobody is home."), await got.Task.WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
	}

	/// <summary>Nobody could tell a wrong number from a light that can't be shown at all.</summary>
	[Theory]
	[InlineData(9, "Nobody is home.")]
	[InlineData(13, "Unlucky.")]
	public async Task WhyATestShowsNothing_IsSaid_AlsoOfWhatIsntApplied(int number, string text)
	{
		var running = Build(With(Output("a", Rule("w1", Pressed(1)))));
		var said = new ConcurrentQueue<string>();
		using var reporter = running.ReportTo(message =>
		{
			if (LiveProblemsReader.TryRead(message, out var problems))
			{
				said.Enqueue(problems.MoveNext() ? $"{problems.Kind} {problems.Key}: {problems.Text}" : "");
			}
		});
		reporter.Watch(new() { Number = 1, Profile = "test", Controls = true });
		Assert.Equal(number != 13, running.TestOutput(Test(number)));
		await UntilAsync($"Test new: {text}");
		running.TestOutput(null);
		await UntilAsync("");

		async Task UntilAsync(string wanted)
		{
			for (var round = 0; round < 300 && said.LastOrDefault() != wanted; round++)
			{
				running.ProcessFrame();
				await Task.Delay(10, TestContext.Current.CancellationToken);
			}

			Assert.Equal(wanted, said.LastOrDefault());
		}
	}

	// ---- In the file ----------------------------------------------------------------------------------

	[Fact]
	public void OnlyAProfileWithOne_HasTheNewFormatVersion()
	{
		Assert.Equal(1, Again(Json(ButtonRoute)).FormatVersion);
		var before = ProfileJson.Parse(With(Output("o", Rule("w1", Pressed(1)), Rule("w2", InMode("main")))));
		var after = Again(With(Output("o", Rule("w1", Pressed(1)), Rule("w2", InMode("main")))));
		Assert.Equal(5, after.FormatVersion);
		var (one, other) = (before.ValueOutputs!.Value[0], after.ValueOutputs!.Value[0]);
		Assert.Equal(one.Rules!.Value.Select(static rule => (rule.Id, rule.When, rule.Value!.ToJsonString())), other.Rules!.Value.Select(static rule => (rule.Id, rule.When, rule.Value!.ToJsonString())));

		static ProfileDocument Again(string json) => ProfileJson.Parse(ProfileJson.Write(ProfileJson.Parse(json)));
	}

	[Fact]
	public void Problems_AreAtTheirPlace()
	{
		Assert.Empty(Problems(With(Output("o", Rule("w1", Pressed(1)), Rule("w2", Pressed(2))))));
		Assert.Equal(["value.option @ valueOutputs[0].rules[0].value.red"], Problems(With(Output("o", Rule("w1", Pressed(1), """{ "red": "blinding" }""")))));
		Assert.Equal(["value.unknown @ valueOutputs[0].rules[0].value.blue"], Problems(With(Output("o", Rule("w1", Pressed(1), """{ "blue": "full" }""")))));
		Assert.Equal(["value.type @ valueOutputs[0].rules[0].value"], Problems(With(Output("o", Rule("w1", Pressed(1), "\"full\"")))));
		Assert.Equal(["layer.unknown @ valueOutputs[0].rules[0].when.layer"], Problems(With(Output("o", Rule("w1", InMode("gone"))))));
		Assert.Equal(["device.unknown @ valueOutputs[0].rules[0].when.source.device"], Problems(With(Output("o", Rule("w1", Pressed(1).Replace("stick", "gone"))))));
		Assert.Equal(["output.custom.unknown @ valueOutputs[0]"], Problems(With(Output("o", Rule("w1", Pressed(1)))), CustomKinds.Empty));
		Assert.Equal(["id.duplicate @ valueOutputs[0].rules[1].id"], Problems(With(Output("o", Rule("w1", Pressed(1)), Rule("w1", Pressed(2))))));
	}

	/// <summary>The second one names the first, however its settings are written.</summary>
	[Fact]
	public void TwoListsForOneOutput_AreAProblem()
	{
		var first = Output("o1", Rule("w1", Pressed(1)));
		foreach (var second in (string[])[Output("o2", Rule("w2", Pressed(2))), Output("o2", Rule("w2", Pressed(2))).Replace(", \"number\": 1", "")])
		{
			var problem = Assert.Single(ProfileValidator.Validate(Load(With($"{first}, {second}")), CustomTypes.All));
			Assert.Equal((ProfileValidator.DuplicateValueOutput, "valueOutputs[1]", ProblemSeverity.Error), (problem.Code, problem.Path, problem.Severity));
			Assert.Equal(["o2", "o1"], problem.Ids);
		}
	}

	[Fact]
	public void ARuleThatNeverCounts_IsAWarning()
	{
		const string layers = """{ "id": "flight" }, { "id": "landing", "base": "flight" }""";
		Assert.Equal(["output.rule.unreachable @ valueOutputs[0].rules[1]"], Problems(With(Output("o", Rule("w1", Pressed(1)), Rule("w2", Pressed(1))))));
		Assert.Equal(["output.rule.unreachable @ valueOutputs[0].rules[1]"], Problems(With(Output("o", Rule("w1", InMode("flight")), Rule("w2", InMode("landing"))), layers: layers)));
		Assert.Equal(["output.rule.unreachable @ valueOutputs[0].rules[1]"], Problems(With(Output("o", Rule("w1", InMode("main")), Rule("w2", Pressed(1))))));
		Assert.Empty(Problems(With(Output("o", Rule("w1", InMode("landing")), Rule("w2", InMode("flight"))), layers: layers)));
	}

	// ---- As code --------------------------------------------------------------------------------------

	[Fact]
	public void Code_BecomesAProfile()
	{
		var landing = new Layer("landing");
		ButtonBinding gear = new(0, 1);
		var lamp = new Lamp { Place = _Place };
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test", CustomTypes = CustomTypes.All, Layers = [landing],
			Outputs = [lamp.Show(new(gear, new() { Green = Level.Full }), new(landing, new() { Red = Level.Full, Green = Level.Medium }))],
		});
		Assert.DoesNotContain(exported.Problems, static problem => problem.Severity == ProblemSeverity.Error);
		var output = Assert.Single(exported.Document.ValueOutputs!.Value);
		Assert.Equal(("test.lamp", $$"""{"place":"{{_Place}}"}"""), (output.Type, output.Values.ToJsonString()));
		Assert.Equal(["""{"green":"full"}""", """{"red":"full","green":"medium"}"""], output.Rules!.Value.Select(static rule => rule.Value!.ToJsonString()));
		Assert.IsType<DeviceButtonSourceDto>(Assert.IsType<InputConditionDto>(output.Rules.Value[0].When).Source);
		Assert.Equal("landing", Assert.IsType<LayerConditionDto>(output.Rules.Value[1].When).Layer);

		// Without a description it can't be stored, and somebody has to be told.
		var plain = ProfileExporter.Export(new() { Name = "Test", Outputs = [lamp.ShowWhile(gear, default)] });
		Assert.Null(plain.Document.ValueOutputs);
		Assert.Equal(["output.not-exported"], plain.Document.Origin!.Notes!.Value.Select(static note => note.Code));
	}

	/// <summary>The other names, so that a script which is imported again keeps what the user has said about it.</summary>
	[Fact]
	public void AnImportAgain_KeepsTheIds()
	{
		var before = ProfileJson.Parse(With(Output("mine", Rule("a", Pressed(1)), Rule("b", Pressed(2)))));
		var now = ProfileJson.Parse(With(Output("mine", Rule("x", Pressed(3)), Rule("y", Pressed(2), """{ "red": "full" }"""), Rule("z", Pressed(1)))));
		Assert.Equal(["x", "b", "a"], ImportPairing.Align(before, now).ValueOutputs!.Value[0].Rules!.Value.Select(static rule => rule.Id));
	}

	[Fact]
	public void AProfile_BecomesAScript()
	{
		var json = With(string.Join(",", Output("o", Rule("w1", Pressed(1)), Rule("w2", InMode("landing"), """{ "red": "full", "green": "medium" }""")), OutputOf("p", 2, Rule("w3", InMode("main")))),
			layers: """{ "id": "landing", "name": "Landing" }""");
		// The class in the script has the same names, but none around it.
		var kinds = CustomKinds.FromSchemas([Renamed(CustomTypes.All.Find("test.lamp")!.Schema)]);
		var script = ProfileScript.Export(Load(json), kinds);
		var run = CompiledScript.Run(script.Text,
			"""
			public enum Level { Off, Medium, Full }
			public readonly record struct Color { public Level Red { get; init; } public Level Green { get; init; } }
			public sealed record Lamp : OutputTarget<Color>
			{
				public required string Place { get; init; }
				public int Number { get; init; } = 1;
				public override IOutputSink<Color> CreateRuntimeSink(IOutputSinkContext context) => null!;
			}
			""");
		Assert.Equal(2, run.Shown.Length);
		Assert.Contains("Color { Red = Full, Green = Medium }", run.Shown[0].ToString()! + string.Join(" ", Rules(run.Shown[0])));
		Assert.Contains(".ShowWhile(Layer.Main, new() { Green = Level.Full })", script.Text);

		static string[] Rules(OutputRules output) => [..((System.Collections.IEnumerable)output.GetType().GetProperty("Rules")!.GetValue(output)!).Cast<object>().Select(static rule => rule.ToString()!)];

		static CustomSchema Renamed(CustomSchema schema) => schema with { Code = Last(schema.Code), Shown = Short(schema.Shown!) };
		static CustomSettingSchema Short(CustomSettingSchema setting) => setting with { Code = Last(setting.Code), Parts = [..setting.Parts.Select(Short)] };
		static string? Last(string? code) => code?[(code.LastIndexOf('.') + 1)..];
	}
}

