using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Setups that set themselves off again, in code and in profiles.</summary>
public sealed class CircleTests
{
	/// <summary>A runtime with devices of its own: a Build that fails takes them with it.</summary>
	private sealed class Running : IDisposable
	{
		private readonly FakeDeviceManager _Fakes = new();
		private readonly IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>? _Runtime;

		public Running(RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options)
		{
			Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(16).Build();
			Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).Build();
			try
			{
				_Runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options with
				{
					ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource,
					InputSynthesizer = new FakeInputSynthesizer(), HostInput = options.HostInput ?? _Fakes.HostInput,
				});
			}
			catch
			{
				Dispose();
				throw;
			}
		}

		public FakeJoystickDevice Stick { get; }
		public FakeOutputDevice Output { get; }

		public void Step()
		{
			_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(1));
			_Runtime!.ProcessFrame();
		}

		public void Dispose()
		{
			_Runtime?.Dispose();
			_Fakes.Dispose();
		}
	}

	private static readonly AxisBinding _X = new(0, Axis.X);

	private static ButtonBinding Button(int number) => new(0, number);
	private static OutputButtonBinding Output(int number) => new(1, number);

	private static RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> Options(ImmutableArray<Layer> layers, params IConfigurableRoute[] routes) =>
		new() { Name = "test", ConnectedDevices = [], Routes = [..routes], Layers = layers };

	private static void Build(RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options) => new Running(options).Dispose();

	/// <summary>What Build throws, with the possible ones too.</summary>
	private static string? Refusal(RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options)
	{
		var failure = Record.Exception(() => Build(options with { PossibleCircles = PossibleCircles.Throw }));
		return failure is null ? null : Assert.IsType<InvalidOperationException>(failure).Message;
	}

	/// <summary>Not refused unless the possible ones are asked for.</summary>
	private static string? OnlyPossible(RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options)
	{
		var text = Refusal(options);
		Assert.Null(Record.Exception(() => Build(options with { PossibleCircles = PossibleCircles.Ignore })));
		return text;
	}

	private static Layer Mode(string name, string? parent, params IMacroAction[] steps) =>
		parent is null ? new(name) { OnActivated = [..steps] } : new(name, parent) { OnActivated = [..steps] };

	private static string Layer(string id, string steps = "", string more = "", string leaving = "") =>
		$$"""{ "id": "{{id}}", "name": "{{char.ToUpperInvariant(id[0])}}{{id[1..]}}"{{more}}, "onActivated": [ {{steps}} ], "onDeactivated": [ {{leaving}} ] }""";

	private static string Activate(string id) => $$"""{ "kind": "activateLayer", "layer": "{{id}}" }""";

	private const string PressF9 = """{ "kind": "pressKey", "key": "F9" }""";
	private const string Wait = """{ "kind": "wait", "durationMs": 500 }""";
	private const string F9 = """{ "kind": "key", "key": "F9" }""";

	private static string Hold(string source, string layer) =>
		$$"""{ "kind": "hold", "id": "hold-{{layer}}", "source": {{source}}, "layer": "{{layer}}" }""";

	private static ProfileProblem[] Problems(string json) => [..ProfileValidator.Validate(Load(json))];

	private static string WithReadBack(string json, string entries) => json.Replace("\"curves\": {", $"\"readBack\": [ {entries} ], \"curves\": {{");

	private static string KeyRoute(string source, string target, string layer = "main") =>
		$$"""{ "kind": "button", "id": "r", "layer": "{{layer}}", "source": {{source}}, "target": {{target}} }""";

	// ---- Modes that switch to each other ------------------------------------------------------------

	private const string TwoModes = "Entering 'Combat' switches to 'Landing', and entering 'Landing' switches back to 'Combat'. This never stops. Remove one of the two steps.";

	[Fact]
	public void TwoModes_ThatSwitchToEachOther_AreAnError()
	{
		var problem = Assert.Single(Problems(Json(layers: $"{Layer("landing", Activate("combat"))}, {Layer("combat", Activate("landing"))}")));
		Assert.Equal((ProblemSeverity.Error, "layer.cascade", "layers[2]", TwoModes), (problem.Severity, problem.Code, problem.Path, problem.Message));
		Assert.Equal(["combat", "landing"], problem.Ids);

		Assert.Equal(TwoModes, Assert.Throws<InvalidOperationException>(() => Build(Options(
		[
			Mode("Landing", null, Macros.ActivateLayer("Combat")), Mode("Combat", null, Macros.ActivateLayer("Landing")),
		]))).Message);
	}

	[Fact]
	public void ThreeModes_AreNamedInOrder()
	{
		var problem = Assert.Single(Problems(Json(layers: $"{Layer("c", Activate("a"))}, {Layer("a", Activate("b"))}, {Layer("b", Activate("c"))}")));
		Assert.Equal("Entering 'A' switches to 'B', entering 'B' switches to 'C', and entering 'C' switches back to 'A'. This never stops. Remove one of these steps.", problem.Message);
		Assert.Equal(["a", "b", "c"], problem.Ids);
	}

	/// <summary>Going back to the base enters nothing, so it stops there.</summary>
	[Fact]
	public void AModeAndItsBase_AreFine()
	{
		Assert.Empty(Problems(Json(layers: $"{Layer("air", Activate("landing"))}, {Layer("landing", Activate("air"), ", \"base\": \"air\"")}")));
		Assert.Null(Refusal(Options([Mode("Air", null, Macros.ActivateLayer("Landing")), Mode("Landing", "Air", Macros.ActivateLayer("Air"))])));
	}

	[Fact]
	public void OnlyTheLastStepCounts()
	{
		Assert.Empty(Problems(Json(layers: $"{Layer("landing", $"{Activate("combat")}, {Activate("landing")}")}, {Layer("combat", Activate("landing"))}")));
		Assert.Null(Refusal(Options(
		[
			Mode("Landing", null, Macros.ActivateLayer("Combat"), Macros.ActivateLayer("Landing")), Mode("Combat", null, Macros.ActivateLayer("Landing")),
		])));
	}

	[Fact]
	public void WithAWait_ItCanBeMeant()
	{
		const string text = "Entering 'Combat' switches to 'Landing', and entering 'Landing' switches back to 'Combat'. This can go round by itself.";
		var problem = Assert.Single(Problems(Json(layers: $"{Layer("landing", $"{Wait}, {Activate("combat")}")}, {Layer("combat", Activate("landing"))}")));
		Assert.Equal((ProblemSeverity.Warning, "cascade.possible", text), (problem.Severity, problem.Code, problem.Message));
		Assert.Equal(text, OnlyPossible(Options(
		[
			Mode("Landing", null, Macros.WaitFor(TimeSpan.FromMilliseconds(500)), Macros.ActivateLayer("Combat")),
			Mode("Combat", null, Macros.ActivateLayer("Landing")),
		])));
	}

	[Fact]
	public void TheStepsOfABase_CountForTheModesOnIt()
	{
		// Entering 'landing' enters 'air' too, and that one switches to 'combat'.
		var problem = Assert.Single(Problems(Json(layers:
			$"{Layer("air", Activate("combat"))}, {Layer("landing", "", ", \"base\": \"air\"")}, {Layer("combat", Activate("landing"))}")));
		Assert.Equal("layer.cascade", problem.Code);
		Assert.Equal(["combat", "landing"], problem.Ids);
	}

	/// <summary>A step that switches a layer, without the check knowing that it does.</summary>
	private sealed class HiddenActivate(string layer) : IMacroAction
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		public IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext runtimeContext) => new Runtime(runtimeContext, runtimeContext.ResolveLayer(layer));

		private sealed class Runtime(IRuntimeContext context, int layer) : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx)
			{
				context.ActivateLayer(layer);
				return MacroStatus.Done;
			}
		}
	}

	/// <summary>Whatever the check says about modes is what the runtime really does with them.</summary>
	[Fact]
	public void WhatIsRefused_IsWhatNeverStops()
	{
		const int modes = 4;
		var random = new Random(7);
		var (endless, quiet) = (0, 0);
		for (var round = 0; round < 400; round++)
		{
			// A mode is based on an earlier one or on none.
			var parents = Enumerable.Range(0, modes).Select(mode => random.Next(3) == 0 && mode > 0 ? $"m{random.Next(mode)}" : null).ToArray();
			var steps = Enumerable.Range(0, modes).Select(_ => Enumerable.Range(0, random.Next(5) switch { < 2 => 0, < 4 => 1, _ => 2 })
				.Select(_ => random.Next(modes + 1) is var to && to == modes ? "main" : $"m{to}").ToArray()).ToArray();
			ImmutableArray<Layer> Layers(Func<string, IMacroAction> step) =>
				[..Enumerable.Range(0, modes).Select(mode => Mode($"m{mode}", parents[mode], [..steps[mode].Select(step)]))];

			var neverStops = Enumerable.Range(0, modes).Any(first =>
			{
				using var runtime = new Running(Options(Layers(static layer => new HiddenActivate(layer)),
					[
						Button(1).CycleLayers($"m{first}"),
						..Enumerable.Range(0, modes).Select(mode => Button(2).Inverted().RouteTo(Output(mode + 1)).In($"m{mode}")),
					]) with { PossibleCircles = PossibleCircles.Ignore });
				runtime.Stick.SetButtonState(1, true);
				var changes = 0;
				string? before = null;
				for (var frame = 0; frame < 60; frame++)
				{
					runtime.Step();
					var active = string.Concat(Enumerable.Range(1, modes).Select(button => runtime.Output.GetButtonState(button) ? '1' : '0'));
					changes += frame >= 30 && active != before ? 1 : 0;
					before = active;
				}

				return changes > 10;
			});

			var text = Record.Exception(() => Build(Options(Layers(static layer => Macros.ActivateLayer(layer))) with { PossibleCircles = PossibleCircles.Ignore }))?.Message;
			Assert.True(neverStops == text is not null,
				$"{string.Join(", ", Enumerable.Range(0, modes).Select(mode => $"m{mode}({parents[mode]}): {string.Join('+', steps[mode])}"))} | {neverStops} | {text}");
			(endless, quiet) = neverStops ? (endless + 1, quiet) : (endless, quiet + 1);
		}

		Assert.InRange(endless, 40, 360);
		Assert.InRange(quiet, 40, 360);
	}

	// ---- A route to its own input -------------------------------------------------------------------

	[Fact]
	public void ARouteToItsOwnInput_IsAnError()
	{
		const string text = "This route presses F9 while F9 is pressed, so it holds itself down.";
		var problem = Assert.Single(Problems(Json(KeyRoute(F9, F9))));
		Assert.Equal((ProblemSeverity.Error, "route.self", "routes[0]", text), (problem.Severity, problem.Code, problem.Path, problem.Message));
		Assert.Equal(["r"], problem.Ids);
		Assert.Equal(text, Assert.Throws<InvalidOperationException>(() => Build(Options([], Keyboard.Key(NamedKey.F9).RouteTo(new KeyTarget(NamedKey.F9))))).Message);

		const string left = """{ "kind": "mouseButton", "button": "left" }""";
		Assert.Equal("This route presses the left mouse button while the left mouse button is pressed, so it holds itself down.",
			Assert.Single(Problems(Json(KeyRoute(left, left)))).Message);
	}

	[Fact]
	public void InAnotherMode_ItIsOnlyPossible() =>
		Assert.Equal((ProblemSeverity.Warning, "cascade.possible", "F9 presses F9. This can go round by itself. If that is intended, mark F9 as read back."),
			Assert.Single(Problems(Json(KeyRoute(F9, F9, "combat"), Layer("combat")))) is var problem ? (problem.Severity, problem.Code, problem.Message) : default);

	// ---- What is sent and read again ----------------------------------------------------------------

	private const string F9Circle = "F9 switches 'Landing' on, and entering 'Landing' presses F9. This can go round by itself. If that is intended, mark F9 as read back.";

	private static readonly string _F9Profile = Json(layers: Layer("landing", PressF9), layerControls: Hold(F9, "landing"));

	private static RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> F9Setup() =>
		Options([Mode("Landing", null, Macros.PressKey(NamedKey.F9))], Keyboard.Key(NamedKey.F9).UseLayer("Landing"));

	[Fact]
	public void AKey_ThatComesBack_IsAWarning()
	{
		var problem = Assert.Single(Problems(_F9Profile));
		Assert.Equal((ProblemSeverity.Warning, "cascade.possible", "layerControls[0]", F9Circle), (problem.Severity, problem.Code, problem.Path, problem.Message));
		Assert.Equal(["key:F9", "landing"], problem.Ids);
		Assert.Equal(F9Circle, OnlyPossible(F9Setup()));
	}

	[Fact]
	public void MarkedAsReadBack_ItIsFine_UntilNothingNeedsTheMark()
	{
		Assert.Empty(Problems(WithReadBack(_F9Profile, F9)));
		Assert.Null(Refusal(F9Setup() with { ReadBack = [NamedKey.F9] }));

		var problem = Assert.Single(Problems(WithReadBack(Json(layers: Layer("landing"), layerControls: Hold(F9, "landing")), F9)));
		Assert.Equal((ProblemSeverity.Warning, "readback.unused", "readBack[0]"), (problem.Severity, problem.Code, problem.Path));
	}

	[Fact]
	public void ReadBack_IsKeptInTheFile()
	{
		var json = WithReadBack(_F9Profile,
			"""
			{ "kind": "key", "key": "F9" }, { "kind": "mouseButton", "button": "left" }, { "kind": "mouseAxis", "axis": "wheel" },
			{ "kind": "outputButton", "output": "vjoy", "button": 3 }, { "kind": "outputAxis", "output": "vjoy", "axis": "x" },
			{ "kind": "outside", "state": "Shift 1" }
			""");
		var document = ProfileJson.Parse(json);
		Assert.Equal(6, document.ReadBack!.Value.Length);
		Assert.Equal(ProfileJson.Write(document), ProfileJson.Write(ProfileJson.Parse(ProfileJson.Write(document))));
		Assert.Equal("output.unknown", Problems(WithReadBack(_F9Profile, F9 + """, { "kind": "outputButton", "output": "no", "button": 3 }"""))[0].Code);
	}

	[Fact]
	public void ReadBack_IsExported()
	{
		var setup = F9Setup();
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test", Routes = setup.Routes, Layers = setup.Layers,
			ReadBack = [NamedKey.F9, OutputMouseButton.Left, MouseAxis.Wheel, new OutputButtonBinding(1, 3), new OutputAxisBinding(1, Axis.X), new OutsideState("Shift 1")],
		});
		var output = Assert.Single(exported.Document.Outputs!).Key;
		Assert.Equal(
		[
			new ReadBackKeyDto { Key = NamedKey.F9 }, new ReadBackMouseButtonDto { Button = OutputMouseButton.Left },
			new ReadBackMouseAxisDto { Axis = MouseAxis.Wheel }, new ReadBackOutputButtonDto { Output = output, Button = 3 },
			new ReadBackOutputAxisDto { Output = output, Axis = Axis.X }, new ReadBackOutsideDto { State = "Shift 1" },
		], exported.Document.ReadBack!.Value);
		Assert.DoesNotContain(exported.Problems, static problem => problem.Code == "cascade.possible");
	}

	/// <summary>Through a state, a macro step and the leaving of a mode.</summary>
	[Fact]
	public void TheWayBack_CanBeLong()
	{
		var json = Json("""
			{ "kind": "macro", "id": "m", "layer": "landing", "source": { "kind": "computed", "source": "gear" },
			  "onPress": [ { "kind": "activateLayer", "layer": "main" } ] }
			""", Layer("landing", leaving: PressF9)).Replace("\"curves\": {",
			$$"""
			"computed": { "gear": { "name": "Gear", "type": "buttonState", "settings": { "button": {{F9}}, "how": "toggle" } } }, "curves": {
			""");
		var problem = Assert.Single(Problems(json));
		Assert.Equal("F9 changes 'Gear', 'Gear' switches 'Landing' off, and leaving 'Landing' presses F9. This can go round by itself. If that is intended, mark F9 as read back.", problem.Message);
		Assert.Equal(["key:F9", "gear", "landing"], problem.Ids);

		var gear = Keyboard.Key(NamedKey.F9).Toggled();
		var text = OnlyPossible(Options([new("Landing") { OnDeactivated = [Macros.PressKey(NamedKey.F9)] }],
			new ButtonMacroRoute { Binding = gear, OnPress = [Macros.ActivateLayer("main")] }.In("Landing")));
		Assert.Equal($"F9 changes '{gear}', '{gear}' switches 'Landing' off, and leaving 'Landing' presses F9. This can go round by itself. If that is intended, mark F9 as read back.", text);
	}

	[Fact]
	public void WithoutAWayBack_NothingIsSaid()
	{
		// F9 is read and sent, but reading it leads to F10 only.
		var json = Json($"{KeyRoute(F9, F9.Replace("F9", "F10"))}, {KeyRoute("""{ "kind": "button", "device": "stick", "button": 1 }""", F9).Replace("\"r\"", "\"r2\"")}");
		Assert.Empty(Problems(json));
		Assert.Null(Refusal(Options([], Keyboard.Key(NamedKey.F9).RouteTo(new KeyTarget(NamedKey.F10)), Button(1).RouteTo(new KeyTarget(NamedKey.F9)))));
	}

	[Fact]
	public void TheMouse_CanMoveItself()
	{
		Assert.Equal("Mouse X moves the mouse left or right. This can go round by itself. If that is intended, mark mouse X as read back.",
			OnlyPossible(Options([], Mouse.X.RouteToMouse(MouseDirection.X))));
		Assert.Null(Refusal(Options([], Mouse.X.RouteToMouse(MouseDirection.Y))));
		Assert.Null(Refusal(Options([], Mouse.X.RouteToMouse(MouseDirection.X)) with { ReadBack = [MouseAxis.X] }));
	}

	/// <summary>The modifier of a route reads the control that the route moves.</summary>
	[Fact]
	public void AModifier_IsAWayBackToo()
	{
		var json = Json("""
			{ "kind": "axisToMouse", "id": "look", "layer": "main", "direction": "x", "source": { "kind": "axis", "device": "stick", "axis": "x" },
			  "modifier": { "kind": "whenPressed", "buttons": [ { "kind": "key", "key": "F9" } ], "pressed": { "kind": "curve", "max": 1 } } }
			""");
		Assert.DoesNotContain(Problems(json), static problem => problem.Code == "cascade.possible");
		Assert.Contains(Problems(json.Replace("\"kind\": \"axis\", \"device\": \"stick\", \"axis\": \"x\"", "\"kind\": \"mouseAxis\", \"axis\": \"x\"")),
			static problem => problem.Code == "cascade.possible" && problem.Ids is ["mouse:x"]);
	}

	// ---- Outputs that are read as inputs ------------------------------------------------------------

	private static string VJoyRoute(int from, int to) => Json($$"""
		{ "kind": "button", "id": "r", "layer": "main", "source": { "kind": "button", "device": "stick", "button": {{from}} },
		  "target": { "kind": "outputButton", "output": "vjoy", "button": {{to}} } }
		""").Replace("00000001-0000-0000-0000-504944564944", "bead1234-0000-0000-0000-504944564944");

	/// <summary>All vJoy devices look the same as an input, so only the single one is certain to be the one that is written to.</summary>
	[Fact]
	public void AnOutput_ThatIsReadAgain_IsAWarning_IfItIsCertainToBeThatOne()
	{
		var problem = Assert.Single(Problems(VJoyRoute(3, 3)));
		Assert.Equal((ProblemSeverity.Warning, "cascade.possible"), (problem.Severity, problem.Code));
		Assert.Equal("Button 3 of 'vjoy' presses button 3 of 'vjoy'. This can go round by itself. If that is intended, mark button 3 of 'vjoy' as read back.", problem.Message);
		Assert.Equal(["output:vjoy.button.3"], problem.Ids);
		Assert.Empty(Problems(VJoyRoute(3, 4)));
		Assert.Empty(Problems(VJoyRoute(3, 3).Replace("\"outputs\": {", "\"outputs\": { \"second\": { \"deviceId\": 2 },")));
		Assert.Empty(Problems(WithReadBack(VJoyRoute(3, 3), """{ "kind": "outputButton", "output": "vjoy", "button": 3 }""")));
	}

	// ---- Build --------------------------------------------------------------------------------------

	private sealed record ClosableHostInput : IHostInputFactory
	{
		public Condition? Opened { get; private set; }
		public MouseDevice? OpenMouse() => null;
		public KeyboardDevice? OpenKeyboard() => null;
		public IRuntimeCondition? OpenProcessCondition(ProcessCondition condition) => Opened = new();

		public sealed class Condition : IRuntimeCondition
		{
			public bool IsDisposed { get; private set; }
			public bool IsActive => false;
			public WaitHandle? Changed => null;
			public void Dispose() => IsDisposed = true;
		}
	}

	[Fact]
	public void ABuildThatFails_ClosesWhatItOpened()
	{
		var host = new ClosableHostInput();
		// The second one fails, after the program was opened.
		var failure = Record.Exception(() => Build(Options([], ProcessEvents.For("Game.exe").Running.RouteTo(Output(1)),
			Button(1).RouteTo(Output(2)), _X.InZone(1, 0).RouteTo(Output(3))) with { HostInput = host }));
		Assert.IsType<InvalidOperationException>(failure);
		Assert.True(host.Opened!.IsDisposed);
	}

	[Fact]
	public void Reporting_WritesItOnce()
	{
		var before = Console.Error;
		using var text = new StringWriter();
		Console.SetError(text);
		try
		{
			using var runtime = new Running(F9Setup());
			runtime.Step();
			runtime.Step();
		}
		finally
		{
			Console.SetError(before);
		}

		// Other tests can write there at the same time.
		Assert.Equal(2, text.ToString().Split(F9Circle).Length);
	}

	/// <summary>
	/// An editor checks again with each change, so this mustn't grow faster than the routes and states do. The steps
	/// are counted, because the time depends on what else the PC does.
	/// </summary>
	[Fact]
	public void TheWorkForALargeProfile_GrowsWithIt()
	{
		// The steps don't depend on the time, so few are enough. What grows with the square is far beyond the limit here already.
		var (small, medium, large) = (StepsFor(40), StepsFor(80), StepsFor(160));
		// The modes are the same each time, so the differences are what the routes and states take.
		var (first, second) = (medium - small, large - medium);
		Assert.True(first >= 40, $"{first} steps aren't all of them");
		Assert.True(second <= first * 2.01, $"{small}, {medium} and {large} steps");
	}

	/// <summary>With a chain of that many states, and a route for each one.</summary>
	private static long StepsFor(int count)
	{
		var layers = string.Join(", ", Enumerable.Range(0, 30).Select(static n => Layer($"m{n}", $"{Activate($"m{n + 1}")}, {PressF9}")).Append(Layer("m30")));
		var routes = string.Join(", ", Enumerable.Range(0, count).Select(static n =>
			$$"""{ "kind": "button", "id": "r{{n}}", "layer": "m{{n % 30}}", "source": { "kind": "computed", "source": "s{{n}}" }, "target": { "kind": "key", "key": "A" } }"""));
		var computed = string.Join(", ", Enumerable.Range(0, count).Select(static n =>
			$$"""
			"s{{n}}": { "type": "buttonState", "settings": { "how": "toggle", "button": {{(n == 0 ? F9 : $$"""{ "kind": "computed", "source": "s{{n - 1}}" }""")}} } }
			"""));
		var profile = Load(Json(routes, layers).Replace("\"curves\": {", $"\"computed\": {{ {computed} }}, \"curves\": {{"));
		var before = ProfileValidator.CircleSteps;
		Assert.Empty(ProfileValidator.Validate(profile));
		return ProfileValidator.CircleSteps - before;
	}
}
