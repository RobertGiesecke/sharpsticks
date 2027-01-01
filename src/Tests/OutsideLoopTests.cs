using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A state outside that a setup reads and also sets, see <see cref="INamesOutsideState"/>. Nothing here opens a device.</summary>
public sealed class OutsideLoopTests
{
	/// <summary>Holds a state of a stick.</summary>
	[DeriveConfig("test.shift")]
	internal sealed record Shift : ButtonTarget, INamesOutsideState
	{
		public required string State { get; init; }

		[ConfigIgnore] public string? OutsideState => State.Length == 0 ? null : State;

		public override IButtonStateSink CreateRuntimeSink(IButtonSinkContext context) => new Sink();

		private sealed class Sink : IButtonStateSink
		{
			public void SetButtonState(bool pressed)
			{
			}
		}
	}

	/// <summary>Reads one.</summary>
	[DeriveConfig("test.shift-state")]
	internal sealed record ShiftState : IComputedButtonSource, INamesOutsideState
	{
		public required string State { get; init; }

		[ConfigIgnore] public string? OutsideState => State.Length == 0 ? null : State;

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context) where TInputDevice : JoystickDevice => new Never();

		private sealed class Never : IRuntimeButtonSource
		{
			public bool IsPressed(InputFrame frame) => false;
		}
	}

	internal enum Glow { Off, On }

	/// <summary>Shows one, if its value is one that can be seen.</summary>
	[DeriveConfig("test.shift-light")]
	internal sealed record ShiftLight : OutputTarget<Glow>, INamesOutsideState<Glow>
	{
		public required string State { get; init; }

		public string? OutsideStateOf(Glow value) => value == Glow.Off ? null : State;

		public override IOutputSink<Glow> CreateRuntimeSink(IOutputSinkContext context) => new Sink();

		private sealed class Sink : IOutputSink<Glow>
		{
			public void Set(Glow value)
			{
			}

			public void Release()
			{
			}
		}
	}

	/// <summary>A step that sets one by itself, without an output.</summary>
	[DeriveConfig("test.shift-step")]
	internal sealed record ShiftStep : IMacroAction, INamesOutsideState
	{
		public required string State { get; init; }

		[ConfigIgnore] public string? OutsideState => State;

		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		public IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext context) => new Nothing();

		private sealed class Nothing : IRuntimeMacroAction
		{
			public MacroStatus Step(MacroContext ctx) => MacroStatus.Done;
		}
	}

	private static string Read(string state = "Shift 1", string id = "read") =>
		$$"""
		"{{id}}": { "type": "test.shift-state", "name": "Is shifted", "settings": { "state": "{{state}}" } }
		""";

	private static string Computed(string id) => $$"""{ "kind": "computed", "source": "{{id}}" }""";
	private static string Set(string state = "Shift 1", string kind = "custom") => $$"""{ "kind": "{{kind}}", "type": "test.shift", "values": { "state": "{{state}}" } }""";
	private const string StickButton = """{ "kind": "button", "device": "stick", "button": 1 }""";

	private static string Route(string source, string target, string layer = "main") =>
		$$"""{ "kind": "button", "id": "r", "layer": "{{layer}}", "source": {{source}}, "target": {{target}} }""";

	private static string Macro(string source, string step) =>
		$$"""{ "kind": "macro", "id": "m", "layer": "main", "source": {{source}}, "onPress": [ {{step}} ] }""";

	private static string Profile(string computed, string routes, string layers = "", string layerControls = "") =>
		Json(routes, layers, layerControls).Replace("\"curves\": {", $"\"computed\": {{ {computed} }}, \"curves\": {{");

	private static ImmutableArray<ProfileProblem> Problems(string profile) => ProfileValidator.Validate(Load(profile), CustomTypes.All);

	private static string Told(ProfileProblem problem) => $"{problem.Severity} {problem.Code} @ {problem.Path} [{string.Join(", ", problem.Ids)}]";

	[Fact]
	public void ARoute_ThatSetsWhatItReads_IsAnError_AndNamesBothPlaces()
	{
		var problem = Assert.Single(Problems(Profile(Read(), Route(Computed("read"), Set()))));
		Assert.Equal("Error outside.loop @ routes[0] [r, read]", Told(problem));
		Assert.Equal("The state 'Shift 1' changes 'Is shifted', and 'Is shifted' sets the state 'Shift 1'. So it keeps itself going. "
		             + "Read or set another state in one of the two places.", problem.Message);
	}

	[Theory]
	[InlineData("Shift 1", "shift 1 ", true)] // What counts is what a user would take for the same.
	[InlineData("Shift 1", "Shift 2", false)]
	[InlineData("", "", false)] // They say nothing.
	public void OnlyEqualNames_AreTheSameState(string read, string set, bool isLoop) =>
		Assert.Equal(isLoop, !Problems(Profile(Read(read), Route(Computed("read"), Set(set)))).IsEmpty);

	/// <summary>Reading and setting the same one is fine as long as nothing leads from the one to the other.</summary>
	[Fact]
	public void TheSameState_InTwoRoutesThatAreIndependent_IsFine() =>
		Assert.Empty(Problems(Profile(Read(),
			Route(StickButton, Set()) + ", " + Route(Computed("read"), """{ "kind": "outputButton", "output": "vjoy", "button": 1 }""").Replace("\"r\"", "\"r2\""))));

	/// <summary>Also through other inputs that are worked out from it, and through the steps of a macro.</summary>
	[Theory]
	[InlineData("pressCustom", true)]
	[InlineData("releaseCustom", false)] // Letting go starts nothing.
	public void TheWayBack_CanBeLong(string kind, bool isLoop)
	{
		var both = $$""", "both": { "type": "test.bothHeld", "settings": { "first": {{Computed("read")}}, "second": {{StickButton}} } }""";
		string[] expected = isLoop ? ["Error outside.loop @ routes[0] [m, read, both]"] : [];
		Assert.Equal(expected, Problems(Profile(Read() + both, Macro(Computed("both"), Set(kind: kind)))).Select(Told));
	}

	[Fact]
	public void AStepOfAnExtension_ThatSetsIt_IsFoundToo()
	{
		var step = $$"""{ "kind": "custom", "type": "test.lights", "values": { "shown": {{Set()}}, "hiddenPlace": "somewhere" } }""";
		Assert.Equal(["Error outside.loop @ routes[0] [m, read]"], Problems(Profile(Read(), Macro(Computed("read"), step))).Select(Told));
	}

	[Fact]
	public void AStepOfAnExtension_ThatNamesWhatItSets_IsFoundToo()
	{
		const string step = """{ "kind": "custom", "type": "test.shift-step", "values": { "state": "Shift 1" } }""";
		Assert.Equal(["Error outside.loop @ routes[0] [m, read]"], Problems(Profile(Read(), Macro(Computed("read"), step))).Select(Told));
	}

	private static string Shown(string when, string value = "on", string mark = "") =>
		Profile(Read(), "", """{ "id": "landing", "name": "Landing" }""", $$"""{ "kind": "hold", "id": "h", "source": {{Computed("read")}}, "layer": "landing" }""").Replace("\"routes\":",
			$$""" "readBack": [ {{mark}} ], "valueOutputs": [ { "id": "light", "type": "test.shift-light", "values": { "state": "Shift 1" }, "rules": [ { "id": "w", "when": {{when}}, "value": "{{value}}" } ] } ], "routes":""", StringComparison.Ordinal);

	private static readonly string _WhileRead = $$"""{ "kind": "input", "source": {{Computed("read")}} }""";
	private const string WhileLanding = """{ "kind": "mode", "layer": "landing" }""";
	private const string Mark = """{ "kind": "outside", "state": "Shift 1" }""";

	/// <summary>"If it is on, blink" can be meant, so it is only a warning, and it can be marked.</summary>
	[Fact]
	public void AValueThatSetsWhatItsRuleReads_IsAWarning_ThatCanBeMarkedAsIntended()
	{
		var problem = Assert.Single(Problems(Shown(_WhileRead)));
		Assert.Equal("Warning outside.shown @ valueOutputs[0].rules[0] [light, outside:Shift 1, read]", Told(problem));
		Assert.EndsWith("This can go round by itself. If that is intended, mark the state 'Shift 1' as read back.", problem.Message, StringComparison.Ordinal);

		var document = ProfileJson.Parse(Shown(_WhileRead));
		var mark = ReadBackMarks.Of(document, problem)!;
		Assert.Equal(new ReadBackOutsideDto { State = "shift 1 " }, mark);
		var marked = ProfileJson.Write(ReadBackMarks.Add(document, mark));
		Assert.Empty(Problems(marked));
		// An app from before says that it is too old, and not that it doesn't know a kind.
		Assert.Contains("\"formatVersion\": 6", marked, StringComparison.Ordinal);
	}

	[Fact]
	public void ThroughAMode_TheValueIsAWarningToo() =>
		Assert.Equal(["Warning outside.shown @ valueOutputs[0].rules[0] [light, outside:Shift 1, read, landing]"], Problems(Shown(WhileLanding)).Select(Told));

	/// <summary>The state depends on the value.</summary>
	[Fact]
	public void AValueThatSetsNothing_IsFine() => Assert.Empty(Problems(Shown(_WhileRead, "off")));

	[Fact]
	public void AMarkThatNothingNeeds_IsSaid() =>
		Assert.Equal(["Warning readback.unused @ readBack[0] []"], Problems(Shown(_WhileRead, "off", Mark)).Select(Told));

	/// <summary>The mark is for what shows it. A route that holds what it reads never ends.</summary>
	[Fact]
	public void TheMark_DoesNotAllowARouteToSetIt()
	{
		var profile = Shown(_WhileRead, mark: Mark).Replace("\"routes\": [", $"\"routes\": [ {Route(Computed("read"), Set())}", StringComparison.Ordinal);
		Assert.Equal(["Error outside.loop @ routes[0] [r, read]"], Problems(profile).Select(Told));
	}

	/// <summary>Which mode is on decides whether it happens, so it can be what somebody wants.</summary>
	[Fact]
	public void ThroughAMode_ItIsAWarning()
	{
		var layers = $$"""{ "id": "landing", "name": "Landing", "onActivated": [ {{Set(kind: "pressCustom")}} ] }""";
		var problem = Assert.Single(Problems(Profile(Read(), "", layers, $$"""{ "kind": "hold", "id": "h", "source": {{Computed("read")}}, "layer": "landing" }""")));
		Assert.Equal("Warning outside.possible @ layers[1].onActivated [landing, read]", Told(problem));
		Assert.Equal("The state 'Shift 1' changes 'Is shifted', 'Is shifted' switches 'Landing' on, and entering 'Landing' sets the state 'Shift 1'. "
		             + "This can go round by itself. Read or set another state in one of the two places.", problem.Message);
	}

	/// <summary>Without the code nobody knows what the settings are about.</summary>
	[Fact]
	public void WithoutTheCode_NothingIsSaid() =>
		Assert.DoesNotContain(ProfileValidator.Validate(Load(Profile(Read(), Route(Computed("read"), Set())))), static problem => problem.Code.StartsWith("outside.", StringComparison.Ordinal));

	// ---- In code ------------------------------------------------------------------------------------

	private static string? Refusal(PossibleCircles circles, ImmutableArray<Layer> layers, params IConfigurableRoute[] routes) => Refusal(circles, layers, [], [], routes);

	private static string? Refusal(PossibleCircles circles, ImmutableArray<Layer> layers, ImmutableArray<OutputRules> outputs, ImmutableArray<ReadBackControl> readBack, params IConfigurableRoute[] routes)
	{
		using var fakes = new FakeDeviceManager();
		fakes.AddInputDevice("Stick", deviceId: 0).AddButtons(4).Build();
		return Record.Exception(() => Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", Routes = [..routes], Layers = layers, PossibleCircles = circles, Outputs = outputs, ReadBack = readBack, InputSynthesizer = new FakeInputSynthesizer(),
			ConnectedDevices = fakes.InputDevices, OutputDeviceFactory = fakes.OutputDeviceFactory, TimeSource = fakes.TimeSource, HostInput = fakes.HostInput,
		}).Dispose())?.Message;
	}

	private static readonly ShiftState _Read = new() { State = "Shift 1" };
	private static readonly Shift _Set = new() { State = "Shift 1" };

	[Fact]
	public void AValueInCode_IsToldTheSame_AndCanBeMarked()
	{
		var light = new ShiftLight { State = "Shift 1" };
		var loop = light.ShowWhile(_Read, Glow.On);
		Assert.Contains("This can go round by itself.", Refusal(PossibleCircles.Throw, [], [loop], []), StringComparison.Ordinal);
		Assert.Null(Refusal(PossibleCircles.Report, [], [loop], []));
		Assert.Null(Refusal(PossibleCircles.Throw, [], [loop], [new OutsideState("shift 1")]));
		Assert.Null(Refusal(PossibleCircles.Throw, [], [light.ShowWhile(_Read, Glow.Off)], []));
		// A route that holds it stays an error.
		Assert.NotNull(Refusal(PossibleCircles.Report, [], [loop], [new OutsideState("Shift 1")], _Read.RouteTo(_Set)));
	}

	[Fact]
	public void ASetupInCode_IsToldTheSame()
	{
		Assert.Equal("This sets the state 'Shift 1' while it reads it, so it keeps itself going.", Refusal(PossibleCircles.Report, [], _Read.RouteTo(_Set)));
		Assert.Null(Refusal(PossibleCircles.Throw, [], _Read.RouteTo(new Shift { State = "Shift 2" }), new ButtonBinding(0, 1).RouteTo(_Set)));
		// Through another source, which has to be asked for what it reads.
		Assert.Contains("sets the state 'Shift 1'", Refusal(PossibleCircles.Report, [],
			new ComputedSourceTests.BothHeld { First = _Read, Second = new ButtonBinding(0, 1) }.RouteTo(_Set)), StringComparison.Ordinal);
	}
}
