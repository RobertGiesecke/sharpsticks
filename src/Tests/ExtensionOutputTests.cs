using System.Collections.Concurrent;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>
/// Outputs that were written outside of the library. The one here only writes down what it is told, so no device is touched.
/// </summary>
public sealed class ExtensionOutputTests : IDisposable
{
	/// <summary>A light on a device. Each test has lights of its own, by their place.</summary>
	[DeriveConfig("test.light")]
	internal sealed record Light : ButtonTarget
	{
		public required string Place { get; init; }
		public int Color { get; init; }

		[ConfigIgnore] public static ConcurrentDictionary<string, ConcurrentQueue<string>> Written { get; } = [];

		public override IButtonStateSink CreateRuntimeSink(IButtonSinkContext context)
		{
			Say("open");
			return Color == 13 ? throw new IOException("Unlucky.") : new Sink(this);
		}

		private void Say(string what) => Written.GetOrAdd(Place, static _ => []).Enqueue($"{Color} {what}");

		private sealed class Sink(Light light) : IButtonStateSink, IDisposable
		{
			public void SetButtonState(bool pressed)
			{
				light.Say(pressed ? "on" : "off");
				if (light.Color == 99 && !pressed)
				{
					throw new IOException("The device is gone.");
				}
			}

			public void Dispose() => light.Say("close");
		}
	}

	/// <summary>Switches a light on that is one of its settings, and one that only its code knows.</summary>
	[DeriveConfig("test.lights")]
	internal sealed record Lights : IMacroAction
	{
		public required ButtonTarget Shown { get; init; }
		public required string HiddenPlace { get; init; }

		private Light Hidden => new() { Place = HiddenPlace, Color = 7 };

		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		public void FillTargets(ICollection<ButtonTarget> targets)
		{
			targets.Add(Shown);
			targets.Add(Hidden);
		}

		public IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext context) =>
			new Runtime(context.TryGetTargetStateIndex(Shown)!.Value, context.TryGetTargetStateIndex(Hidden)!.Value);

		private sealed class Runtime(OutputButtonStateIndex shown, OutputButtonStateIndex hidden) : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				ctx.Press(shown);
				ctx.Press(hidden);
				return MacroStatus.Done;
			}
		}
	}

	private readonly string _Place = Guid.NewGuid().ToString("N");
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDeviceFactory _Outputs = new();
	private readonly ProfileOutputs<FakeOutputDevice> _Kept;
	private readonly List<IDisposable> _Running = [];

	public ExtensionOutputTests()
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
		Light.Written.TryRemove(_Place, out _);
	}

	private string[] Said()
	{
		var said = Light.Written.TryRemove(_Place, out var lines) ? lines.ToArray() : [];
		return said;
	}

	private string LightJson(int color = 1, string kind = "custom", string? place = null) =>
		$$"""{ "kind": "{{kind}}", "type": "test.light", "values": { "place": "{{place ?? _Place}}", "color": {{color}} } }""";

	private string Button(int button = 1, int color = 1) =>
		$$"""{ "kind": "button", "id": "b{{button}}", "layer": "main", "source": { "kind": "button", "device": "stick", "button": {{button}} }, "target": {{LightJson(color)}} }""";

	private static string Macro(string onPress, string onRelease = "", int button = 1) =>
		$$"""{ "kind": "macro", "id": "m{{button}}", "layer": "main", "source": { "kind": "button", "device": "stick", "button": {{button}} }, "onPress": [ {{onPress}} ], "onRelease": [ {{onRelease}} ] }""";

	private ProfileRuntime<FakeJoystickDevice, FakeOutputDevice> Build(params string[] routes)
	{
		var runtime = ProfileRuntime.Build(Load(Json(string.Join(",", routes))), _Fakes.InputDeviceFactory, _Outputs, CustomTypes.All, _Kept);
		_Running.Add(runtime);
		return runtime;
	}

	private static string[] Problems(params string[] routes) =>
		[..ProfileValidator.Validate(Load(Json(string.Join(",", routes))), CustomTypes.All).Select(static problem => $"{problem.Code} @ {problem.Path}")];

	// ---- While it runs ------------------------------------------------------------------------------

	[Fact]
	public void AButton_SwitchesIt_AndTheEndLetsGo()
	{
		var running = Build(Button());
		Assert.Equal(["1 open"], Said());

		running.ProcessFrame();
		Assert.Empty(Said());
		_Stick.PressButton(1);
		running.ProcessFrame();
		running.ProcessFrame();
		Assert.Equal(["1 on"], Said());

		running.Dispose();
		Assert.Equal(["1 off", "1 close"], Said());
	}

	/// <summary>Two routes with the same settings are one output, and it is on as long as one of them is pressed.</summary>
	[Fact]
	public void TwoRoutesWithTheSameSettings_ShareOne()
	{
		var running = Build(Button(1), Button(2), Button(3, color: 2));
		Assert.Equal(["1 open", "2 open"], Said().Order());

		_Stick.PressButton(1);
		_Stick.PressButton(2);
		running.ProcessFrame();
		_Stick.ReleaseButton(1);
		running.ProcessFrame();
		Assert.Equal(["1 on"], Said());
		_Stick.ReleaseButton(2);
		running.ProcessFrame();
		Assert.Equal(["1 off"], Said());
	}

	[Fact]
	public void TheStepsOfAMacro_PressAndReleaseIt()
	{
		var running = Build(Macro(LightJson(kind: "pressCustom"), LightJson(kind: "releaseCustom")));
		Said();
		_Stick.PressButton(1);
		running.ProcessFrame();
		running.ProcessFrame();
		Assert.Equal(["1 on"], Said());
		_Stick.ReleaseButton(1);
		running.ProcessFrame();
		running.ProcessFrame();
		Assert.Equal(["1 off"], Said());
	}

	[Fact]
	public void AStepWithOutputsOfItsOwn_HasThemOpened()
	{
		var step = $$"""{ "kind": "custom", "type": "test.lights", "values": { "shown": {{LightJson()}}, "hiddenPlace": "{{_Place}}" } }""";
		var running = Build(Macro(step));
		Assert.Equal(["1 open", "7 open"], Said().Order());
		_Stick.PressButton(1);
		running.ProcessFrame();
		running.ProcessFrame();
		Assert.Equal(["1 on", "7 on"], Said().Order());
	}

	/// <summary>What stays the same is never let go. Everything else goes off before something new goes on: it can be the same light.</summary>
	[Fact]
	public void AnApply_KeepsWhatStays_AndLetsGoOfTheRestFirst()
	{
		var old = Build(Button(1), Button(2, color: 2));
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		old.ProcessFrame();
		Said();

		var next = Build(Button(1), Button(2, color: 3));
		Assert.Equal(["1 open", "3 open"], Said().Order());
		next.TakeOverFrom(old);
		var said = Said();
		Assert.Equal("2 off", said[0]);
		Assert.Equal(["1 on", "3 on"], said[1..].Order());

		old.Dispose();
		Assert.Equal(["1 close", "2 close"], Said().Order());
		next.Dispose();
		Assert.Equal(["1 off", "3 off"], Said().Where(static line => line.EndsWith("off", StringComparison.Ordinal)).Order());
	}

	[Fact]
	public void APause_LetsGo_AndGoesOnWithWhatIsPressed()
	{
		var running = Build(Button());
		_Stick.PressButton(1);
		running.ProcessFrame();
		Said();

		running.PauseNow();
		Assert.Equal(["1 off"], Said());
		// Nothing keeps it paused, so it goes on with the next frame.
		running.ProcessFrame();
		Assert.Equal(["1 on"], Said());
	}

	/// <summary>A process that only shows values must not touch the devices of an extension: another process has them.</summary>
	[Fact]
	public void AWatcher_NeverOpensIt()
	{
		using var watcher = ProfileRuntime.Build(Load(Json(Button())), _Fakes.InputDeviceFactory, WatchOutputDeviceFactory.Instance, CustomTypes.All);
		_Stick.PressButton(1);
		watcher.ProcessFrame();
		Assert.Empty(Said());
	}

	[Fact]
	public void ABuildThatFails_ClosesWhatItHasOpened()
	{
		Assert.ThrowsAny<Exception>(() => Build([..Enumerable.Range(1, 4).Select(number => Button(number, color: number)), Button(5, color: 13)]));
		var said = Said();
		Assert.Equal(said.Count(static line => line.EndsWith("open", StringComparison.Ordinal)) - 1, said.Count(static line => line.EndsWith("close", StringComparison.Ordinal)));
	}

	[Fact]
	public void OneThatFails_DoesNotKeepTheOthersOn()
	{
		var running = Build(Button(1, color: 99), Button(2, color: 2));
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		running.ProcessFrame();
		Said();
		Assert.Throws<IOException>(running.Dispose);
		_Running.Remove(running);
		Assert.Equal(["2 close", "2 off", "99 close", "99 off"], Said().Order());
	}

	// ---- After a crash --------------------------------------------------------------------------------

	[Fact]
	public void TheReleaseAfterACrash_SetsEachOff_AlsoWhatOnlyCodeKnows()
	{
		var step = $$"""{ "kind": "custom", "type": "test.lights", "values": { "shown": {{LightJson(3)}}, "hiddenPlace": "{{_Place}}" } }""";
		var profile = Load(Json(string.Join(",", Button(1), Button(2), Button(3, color: 13), Macro(LightJson(2, "pressCustom") + "," + step, button: 4))));
		var failures = new List<Exception>();

		ExtensionOutputRelease.Run(ExtensionOutputRelease.NeededFor(profile)!, CustomTypes.All, null, failures.Add);

		Assert.Equal(["1 close", "1 off", "1 open", "13 open", "2 close", "2 off", "2 open", "3 close", "3 off", "3 open", "7 close", "7 off", "7 open"],
			Said().Order(StringComparer.Ordinal));
		Assert.Equal("Unlucky.", Assert.Single(failures).Message);
		Assert.Null(ExtensionOutputRelease.NeededFor(Load(Json(ButtonRoute))));
	}

	// ---- In the profile ------------------------------------------------------------------------------

	/// <summary>An older app would drop such a route without a word, so it must not open the profile.</summary>
	[Fact]
	public void OnlyAProfileWithOne_HasTheNewFormatVersion()
	{
		Assert.Equal(1, VersionOf(ButtonRoute));
		Assert.Equal(4, VersionOf(Button()));
		Assert.Equal(4, VersionOf(Macro(LightJson(kind: "pressCustom"))));

		static int VersionOf(string route) => ProfileJson.Parse(ProfileJson.Write(ProfileJson.Parse(Json(route)))).FormatVersion;
	}

	[Fact]
	public void TheFile_KeepsItAsItIs()
	{
		var document = ProfileJson.Parse(Json(string.Join(",", Button(), Macro(LightJson(kind: "pressCustom"), LightJson(kind: "releaseCustom"), button: 2))));
		var again = ProfileJson.Parse(ProfileJson.Write(document));
		var target = Assert.IsType<CustomButtonTargetDto>(Assert.IsType<ButtonRouteDto>(again.Routes!.Value[0]).Target);
		Assert.Equal(Assert.IsType<ButtonRouteDto>(document.Routes!.Value[0]).Target, target);
		Assert.Equal(target, Assert.IsType<PressCustomDto>(Assert.IsType<MacroRouteDto>(again.Routes.Value[1]).OnPress!.Value[0]).Target);
	}

	[Fact]
	public void CodeWithOne_BecomesAProfile_AndBack()
	{
		var light = new Light { Place = _Place, Color = 5 };
		var stick = new ButtonBinding(0, 1);
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test", CustomTypes = CustomTypes.All,
			Routes =
			[
				stick.RouteTo(light),
				new ButtonMacroRoute { Binding = new ButtonBinding(0, 2), OnPress = [light.Press()], OnRelease = [light.Release()] },
			],
		});
		Assert.Empty(exported.Problems.Where(static problem => problem.Severity == ProblemSeverity.Error));
		var target = Assert.IsType<CustomButtonTargetDto>(Assert.IsType<ButtonRouteDto>(exported.Document.Routes!.Value[0]).Target);
		Assert.Equal(("test.light", 5), (target.Type, target.Values["color"]!.GetValue<int>()));
		Assert.Equal(target, Assert.IsType<ReleaseCustomDto>(Assert.IsType<MacroRouteDto>(exported.Document.Routes.Value[1]).OnRelease!.Value[0]).Target);
	}

	[Fact]
	public void ProblemsOfItsSettings_AreAtTheirPlace()
	{
		const string broken = """{ "kind": "custom", "type": "test.light", "values": { "color": 1 } }""";
		Assert.Equal(["value.missing @ routes[0].target.values.place"], Problems(Button().Replace(LightJson(), broken)));
		Assert.Equal(["value.missing @ routes[0].onPress[0].values.place"], Problems(Macro(broken.Replace("\"custom\"", "\"pressCustom\""), broken.Replace("\"custom\"", "\"releaseCustom\"")))
			.Where(static problem => problem.Contains("onPress")));
		// A tap is one step in the editor, so it says what is wrong once.
		Assert.Single(Problems(Macro($"{broken.Replace("\"custom\"", "\"pressCustom\"")}, {broken.Replace("\"custom\"", "\"releaseCustom\"")}")));
		Assert.Equal(["target.custom.unknown @ routes[0].target"], Problems(Button().Replace("test.light", "test.gone")));
		Assert.Empty(Problems(Button()));
	}

	// ---- Live ----------------------------------------------------------------------------------------

	[Fact]
	public void TheValues_SayWhichOneAMacroHolds()
	{
		var layout = new LiveLayout
		{
			Number = 1, Profile = "test", Modes = ["main"], Routes = [new("m1", true, [])],
			Targets = [new() { Type = "test.light", Values = new() { ["place"] = "left" } }, new() { Type = "test.light", Package = "P", Values = new() { ["place"] = "right" } }],
		};
		var writer = new LiveMessageWriter();
		writer.WriteLayout(layout);
		Assert.True(LiveMessage.TryReadHeader(writer.Written, out _, out var number));
		var read = LiveLayout.Parse(number, writer.Written[LiveMessage.HeaderSize..].ToArray())!;
		Assert.Equal(layout.Targets, read.Targets);

		Assert.Equal([new(HeldControlKind.ExtensionOutput, 0, 1)], HeldWith(1)!);
		Assert.Null(HeldWith(2));
		return;

		LiveHeldControl[]? HeldWith(int place)
		{
			writer.BeginRoutes(layout, true, 0, 0);
			writer.AddRoute(0, default);
			writer.BeginHeld();
			writer.AddHeld(new(HeldControlKind.ExtensionOutput, 0, place));
			if (!LiveRoutesReader.TryRead(read, writer.Written, out var routes))
			{
				return null;
			}

			var held = new List<LiveHeldControl>();
			while (routes.MoveNext())
			{
				foreach (var control in routes.Held)
				{
					held.Add(control);
				}
			}

			return [..held];
		}
	}
}

