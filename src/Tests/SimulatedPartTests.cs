using System.Text.Json;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A step that stops at its second run.</summary>
[DeriveConfig("test.onlyOnce")]
internal sealed record OnlyOnce : IMacroAction
{
	public void FillOutputs(ICollection<OutputButtonBinding> outputs)
	{
	}

	public IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext runtimeContext) => new Runtime();

	private sealed class Runtime : IRuntimeMacroAction
	{
		private int _Runs;

		public MacroStatus Step(MacroContext ctx) => ++_Runs == 1 ? MacroStatus.Done : throw new InvalidOperationException("Not again");
	}
}

/// <summary>Computed inputs and macro steps that are made once and kept.</summary>
public sealed class SimulatedPartTests
{
	private const string Axis = """
		{ "type": "test.buttonAxis", "settings": { "left": { "kind": "button", "device": "stick", "button": 1 },
		  "right": { "kind": "button", "device": "stick", "button": 2 }, "rampMs": 100 } }
		""";

	private static LoadedProfile Source(string source, string computed = "")
	{
		var profile = Load(Json(layers: """{ "id": "combat" }""").Replace("\"curves\": {", $"\"computed\": {{ {computed} }}, \"curves\": {{"));
		return ModifierSimulator.PrepareSource(profile, JsonSerializer.Deserialize(source, ProfileJsonContext.Default.ComputedSourceDto)!);
	}

	private static LoadedProfile Action(string action) => ModifierSimulator.PrepareAction(
		Load(Json(layers: """{ "id": "combat" }""")), JsonSerializer.Deserialize(action, ProfileJsonContext.Default.MacroActionDto)!);

	private static SimulatedPart Open(LoadedProfile prepared) => SimulatedPart.Open(prepared, CustomTypes.All);

	private static SimulatedInputs Inputs(params (string Name, double Value)[] settings) =>
		new() { Settings = settings.ToImmutableSortedDictionary(static setting => setting.Name, static setting => setting.Value) };

	private static readonly SimulatedInputs _Run = new() { Run = true };

	private static string Sent(SimulatedStep step) => string.Join(", ", step.Sent.Select(static action => action switch
	{
		PressDto press => $"+{press.Output} {press.Button}",
		ReleaseDto release => $"-{release.Output} {release.Button}",
		PressKeyDto key => $"+{key.Key}",
		ReleaseKeyDto key => $"-{key.Key}",
		_ => action.ToString(),
	}));

	// ---- Computed inputs --------------------------------------------------------------------------

	[Fact]
	public void AnAxis_KeepsItsValueFromStepToStep()
	{
		using var source = Open(Source(Axis));
		Assert.Equal(SimulatedKind.Source, SimulatedPart.KindOf(Source(Axis)));
		Assert.True(source.IsContinuous);
		Assert.Equal(0, source.Step(new(), 4).Output);
		Assert.Equal(0.25, source.Step(Inputs(("right", 1)), 25).Output, 6);
		Assert.Equal(0.5, source.Step(new(), 25).Output, 6);
		Assert.Equal(0, source.Step(Inputs(("right", 0), ("left", 1)), 50).Output, 6);
		Assert.Equal(-1, source.Step(new(), 500).Output, 6);
	}

	[Fact]
	public void AButton_IsZeroOrOne()
	{
		const string both = """
			{ "type": "test.bothHeld", "settings": { "first": { "kind": "button", "device": "stick", "button": 1 }, "second": { "kind": "key", "key": "A" } } }
			""";
		using var source = Open(Source(both));
		Assert.False(source.IsContinuous);
		Assert.Equal(0, source.Step(Inputs(("first", 1)), 4).Output);
		Assert.Equal(1, source.Step(Inputs(("second", 1)), 4).Output);

		// Other settings keep what is held.
		source.Set(Source(both.Replace("\"settings\"", "\"inverted\": true, \"settings\"")));
		Assert.Equal(0, source.Step(new(), 4).Output);
		Assert.Equal(1, source.Step(Inputs(("first", 0)), 4).Output);

		var problem = Assert.Single(Assert.Throws<ProfileException>(() => source.Step(Inputs(("third", 1)), 4)).Problems);
		Assert.Equal(("input.unknown", "The computed input has no input 'third' that can be moved."), (problem.Code, problem.Message));
	}

	[Fact]
	public void TheStatesOfTheLibrary_WorkWithoutOtherCode()
	{
		const string toggle = """{ "type": "buttonState", "settings": { "button": { "kind": "button", "device": "stick", "button": 1 }, "how": "toggle" } }""";
		using var state = SimulatedPart.Open(Source(toggle));
		Assert.Equal(1, state.Step(Inputs(("button", 1)), 4).Output);
		Assert.Equal(1, state.Step(Inputs(("button", 0)), 4).Output);
		state.Set(Source(toggle));
		Assert.Equal(1, state.Step(new(), 4).Output);
		Assert.Equal(0, state.Step(Inputs(("button", 1)), 4).Output);

		using var zone = SimulatedPart.Open(Source("""
			{ "type": "axisZone", "settings": { "axis": { "kind": "axis", "device": "stick", "axis": "z" }, "min": 0.5, "max": 1, "margin": 0.1 } }
			"""));
		Assert.Equal([0, 1, 1, 0], new[] { 0.45, 0.6, 0.45, 0.3 }.Select(value => zone.Step(Inputs(("axis", value)), 4).Output));

		using var program = SimulatedPart.Open(Source("""{ "type": "program", "settings": { "program": "Game.exe", "when": "focused" } }"""));
		Assert.Equal([0, 1, 0], new double[] { 0, 1, 0 }.Select(value => program.Step(Inputs(("program", value)), 4).Output));
	}

	[Fact]
	public void TheInputsOfAnotherSource_AreReachedThroughIt()
	{
		using var source = Open(Source(
			"""{ "type": "test.bothHeld", "settings": { "first": { "kind": "computed", "source": "zone" }, "second": { "kind": "key", "key": "A" } } }""",
			"""
			"zone": { "type": "axisZone", "settings": { "axis": { "kind": "axis", "device": "stick", "axis": "z" }, "min": 0.5, "max": 1 } }
			"""));
		source.Step(Inputs(("second", 1)), 4);
		Assert.Equal(1, source.Step(Inputs(("first.axis", 0.7)), 4).Output);
	}

	[Fact]
	public void ASourceWithErrors_IsRefused()
	{
		Assert.Throws<ProfileException>(() => Open(Source("""{ "type": "nobody.knows", "settings": { } }""")));
		using var source = Open(Source(Axis));
		source.Step(Inputs(("right", 1)), 50);
		Assert.Throws<ProfileException>(() => source.Set(Source("""{ "type": "test.buttonAxis", "settings": { } }""")));
		Assert.Equal(1, source.Step(new(), 50).Output, 6);
	}

	// ---- Macro steps ------------------------------------------------------------------------------

	private const string Burst = """
		{ "kind": "custom", "type": "test.burst", "values": { "button": { "kind": "outputButton", "output": "vjoy", "button": 3 }, "holdMs": 20, "along": "A" } }
		""";

	[Fact]
	public void AStep_SaysWhatItSendsAndHowLongItRuns()
	{
		using var action = Open(Action(Burst));
		Assert.Equal((false, ""), At(action.Step(new(), 4)));
		Assert.Equal((true, "+A, -A, +vjoy 3"), At(action.Step(_Run, 4)));
		Assert.Equal((true, ""), At(action.Step(new(), 10)));
		Assert.Equal((true, "-vjoy 3"), At(action.Step(new(), 10)));
		Assert.Equal((true, "+A, -A, +vjoy 3"), At(action.Step(new(), 20)));
		Assert.Equal((true, "-vjoy 3"), At(action.Step(new(), 20)));
		Assert.Equal((false, ""), At(action.Step(new(), 20)));
		Assert.Equal((false, ""), At(action.Step(new(), 20)));

		// Again, with what it holds let go if it still runs.
		Assert.Equal((true, "+A, -A, +vjoy 3"), At(action.Step(_Run, 4)));
		Assert.StartsWith("-vjoy 3", Sent(action.Step(_Run, 4)));

		static (bool, string) At(SimulatedStep step) => (step.IsRunning, Sent(step));
	}

	[Fact]
	public void AWait_EndsWithTheTime()
	{
		using var action = SimulatedPart.Open(Action("""{ "kind": "wait", "durationMs": 50 }"""));
		var step = action.Step(_Run, 4);
		Assert.Equal((true, 50), (step.IsRunning, step.WaitMs));
		step = action.Step(new(), 20);
		Assert.Equal((true, 30), (step.IsRunning, step.WaitMs));
		step = action.Step(new(), 30);
		Assert.Equal((false, null), (step.IsRunning, step.WaitMs));
	}

	[Theory]
	[InlineData("""{ "kind": "activateLayer", "layer": "combat" }""")]
	[InlineData("""{ "kind": "cycleLayers", "layers": ["main", "combat"] }""")]
	[InlineData("""{ "kind": "scroll", "direction": "left", "amount": 2, "unit": "notch" }""")]
	[InlineData("""{ "kind": "moveMouse", "dx": 3, "dy": -4 }""")]
	[InlineData("""{ "kind": "pressMouseButton", "button": "left" }""")]
	[InlineData("""{ "kind": "press", "output": "vjoy", "button": 2 }""")]
	public void WhatIsSent_ReadsLikeTheStepThatSendsIt(string text)
	{
		using var action = SimulatedPart.Open(Action(text));
		var sent = MacroActionJson.ToElement(action.Step(_Run, 4).Sent);
		using var expected = JsonDocument.Parse($"[{text}]");
		Assert.True(JsonElement.DeepEquals(expected.RootElement, sent), sent.GetRawText());
		Assert.Single(MacroActionJson.Parse(sent));
	}

	[Fact]
	public void OtherSettings_EndTheRun()
	{
		using var action = Open(Action(Burst));
		action.Step(_Run, 4);
		Assert.Throws<ProfileException>(() => action.Set(Action("""{ "kind": "custom", "type": "test.burst", "values": { } }""")));
		Assert.True(action.Step(new(), 4).IsRunning);

		action.Set(Action(Burst.Replace("3", "4")));
		var step = action.Step(new(), 4);
		Assert.Equal((false, ""), (step.IsRunning, Sent(step)));
		Assert.EndsWith("+vjoy 4", Sent(action.Step(_Run, 4)));
	}
}
