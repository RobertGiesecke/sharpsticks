using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A modifier that is made once and kept, as the editor has it for its graph.</summary>
public sealed class SimulatedModifierTests
{
	private const string Curves =
		"""
		"soft": { "kind": "curve", "max": 0.5 },
		"smooth": { "kind": "custom", "type": "globals.smooth", "values": { "delayMs": 100 } },
		"blend": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.2 },
		           "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z", "mode": "unsigned" } } ] }
		""";

	private static LoadedProfile Prepare(string modifier, string curves = Curves)
	{
		var profile = Load(Json(AxisRoute(extra: $", \"modifier\": {modifier}"), curves: curves));
		return ModifierSimulator.Prepare(profile, ((AxisRouteDto)profile.Document.Routes!.Value[0]).Modifier!);
	}

	private static string MouseAssist(string values = "") =>
		$$"""
		{ "kind": "custom", "type": "globals.mouseAssist",
		  "values": { "mouseDelta": { "kind": "mouseAxis", "axis": "x", "mode": "delta", "countsPerUnit": 1000 },
		              "reset": { "kind": "button", "device": "stick", "button": 3 }{{values}} } }
		""";

	private static SimulatedInputs Inputs(double? value = null, params (string Name, double Value)[] settings) =>
		new() { Value = value, Settings = settings.ToImmutableSortedDictionary(static setting => setting.Name, static setting => setting.Value) };

	private static double[] Rounded(IEnumerable<double> values) => [..values.Select(static value => Math.Round(value, 6))];

	[Fact]
	public void State_IsKeptFromStepToStep_AndASweepShowsIt()
	{
		using var modifier = SimulatedModifier.Open(Prepare(MouseAssist()), CustomTypes.All);
		Assert.False(modifier.IsContinuous);
		Assert.Equal([-1, 0, 1], Rounded(modifier.Sweep(-1, 1, 3)));

		Assert.Equal(0.25, modifier.Step(Inputs(0, ("mouseDelta", 0.25)), 4).Output, 6);
		Assert.Equal([-0.75, 0.25, 1], Rounded(modifier.Sweep(-1, 1, 3)));
		// The movement belongs to one step only, and the offset stays.
		Assert.Equal(0.25, modifier.Step(Inputs(), 4).Output, 6);
		Assert.Equal(0.35, modifier.Step(Inputs(0.1), 4).Output, 6);

		Assert.Equal([-0.75, 0.25, 1], Rounded(modifier.Sweep(-1, 1, 3)));
		Assert.Equal([-0.75, 0.25, 1], Rounded(modifier.Sweep(-1, 1, 3)));
		Assert.Equal(0.35, modifier.Step(Inputs(), 4).Output, 6);

		Assert.Equal(0.1, modifier.Step(Inputs(null, ("reset", 1)), 4).Output, 6);
		Assert.Equal([-1, 0, 1], Rounded(modifier.Sweep(-1, 1, 3)));
	}

	[Fact]
	public void OtherSettings_KeepTheState()
	{
		using var modifier = SimulatedModifier.Open(Prepare(MouseAssist()), CustomTypes.All);
		modifier.Step(Inputs(0.1, ("mouseDelta", 0.25)), 4);

		Assert.Equal(SimulatedState.Kept, modifier.Set(Prepare(MouseAssist(""", "stickCurve": { "kind": "ref", "curve": "soft" } """))));
		Assert.Equal(0.3, modifier.Step(Inputs(), 4).Output, 6);

		// One more modifier with a state inside. That of the old one is still kept.
		Assert.Equal(SimulatedState.Kept, modifier.Set(Prepare(MouseAssist(""", "stickCurve": { "kind": "ref", "curve": "smooth" } """))));
		Assert.Equal(0.35, modifier.Step(Inputs(), 4).Output, 6);
		Assert.Equal(SimulatedState.Partly, modifier.Set(Prepare(MouseAssist())));

		// Refused settings change nothing.
		Assert.Throws<ProfileException>(() => modifier.Set(Prepare(MouseAssist(""", "limit": 5"""))));
		Assert.Equal(0.35, modifier.Step(Inputs(), 4).Output, 6);

		Assert.Equal(SimulatedState.Lost, modifier.Set(Prepare("""{ "kind": "curve" }""")));
		Assert.Equal(SimulatedState.None, modifier.Set(Prepare(MouseAssist())));
		Assert.Equal(0.1, modifier.Step(Inputs(), 4).Output, 6);
	}

	[Fact]
	public void Time_OnlyPassesWithSteps()
	{
		using var modifier = SimulatedModifier.Open(Prepare("""{ "kind": "ref", "curve": "smooth" }"""), CustomTypes.All);
		Assert.True(modifier.IsContinuous);
		// Each point is a first frame.
		Assert.Equal([-1, 0, 1], Rounded(modifier.Sweep(-1, 1, 3)));

		modifier.Step(Inputs(0), 4);
		Assert.Equal(1 - Math.Exp(-1), modifier.Step(Inputs(1), 100).Output, 6);
		// What the next frame could reach, again after 100 ms.
		var next = modifier.Sweep(-1, 1, 3);
		Assert.Equal(modifier.Step(Inputs(1), 100).Output, next[2], 6);
	}

	[Theory]
	[InlineData("", false)]
	[InlineData(""", "leverSmoothingMs": 50 """, true)]
	public void ASmoothedLever_GoesOnByItself(string setting, bool isContinuous)
	{
		var blend = $$"""{ "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve" }, "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } } ]{{setting}} }""";
		using var modifier = SimulatedModifier.Open(Prepare(blend));
		Assert.Equal(isContinuous, modifier.IsContinuous);
	}

	[Fact]
	public void TheLeverOfABlend_CanBeMoved()
	{
		using var modifier = SimulatedModifier.Open(Prepare("""{ "kind": "ref", "curve": "blend" }"""));
		Assert.Equal(0.5, modifier.Step(Inputs(0.5, ("factors[0].source", 0)), 4).Output, 6);
		var step = modifier.Step(Inputs(0, ("factors.0", 1)), 4);
		Assert.Equal((0, 1), (step.Output, step.Blend));
		Assert.Equal(0.1, modifier.Step(Inputs(0.5), 4).Output, 6);
		Assert.Equal([-0.2, 0, 0.2], Rounded(modifier.Sweep(-1, 1, 3)));
	}

	[Theory]
	[InlineData("nope")]
	[InlineData("limit")]
	[InlineData("mouseDelta.axis")]
	[InlineData("stickCurve")]
	public void AnUnknownInput_IsRefusedBeforeAnythingMoves(string name)
	{
		using var modifier = SimulatedModifier.Open(Prepare(MouseAssist(""", "limit": 1, "stickCurve": { "kind": "ref", "curve": "soft" } """)), CustomTypes.All);
		var exception = Assert.Throws<ProfileException>(() => modifier.Step(Inputs(1, ("mouseDelta", 0.5), (name, 1)), 4));
		Assert.Equal("input.unknown", exception.Problems[0].Code);
		Assert.Equal(0, modifier.Step(Inputs(), 4).Output, 6);
	}

	[Fact]
	public void TwoOfThem_ShareNothing()
	{
		var prepared = Prepare(MouseAssist());
		using var first = SimulatedModifier.Open(prepared, CustomTypes.All);
		using var second = SimulatedModifier.Open(prepared, CustomTypes.All);
		first.Step(Inputs(0, ("mouseDelta", 0.5)), 4);
		Assert.Equal(0, second.Step(Inputs(), 4).Output, 6);
	}
}
