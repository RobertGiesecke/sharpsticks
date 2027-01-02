using SharpSticks.InputSynthesis.Calls;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A whole profile in one call, as the tests of an extension do it.</summary>
public sealed class BuildProfileTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();

	public void Dispose() => _Fakes.Dispose();

	private static string Macro(string id, int button, string steps) =>
		$$"""{ "kind": "macro", "id": "{{id}}", "layer": "main", "source": { "kind": "button", "device": "stick", "button": {{button}} }, "onPress": [{{steps}}] }""";

	[Fact]
	public void EverythingIsMadeUp()
	{
		// The stick of the profile is found by its name, wherever it is in the list.
		_Fakes.AddInputDevice("Throttle").AddAxis(Axis.X).AddButtons(1).Build();
		var stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddButtons(3).Build();
		var output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(16).Build();
		var json = Json(string.Join(",", ButtonRoute, AxisRoute(extra: """, "modifier": { "kind": "custom", "type": "globals.steps", "values": { "count": 2 } }"""),
				Macro("calls", 2, """{ "kind": "playSound", "file": "gear.wav" }, { "kind": "say", "text": "Gear down" }, { "kind": "startProgram", "program": "tool.exe" }, { "kind": "stopProfile" }"""),
				Macro("key", 3, """{ "kind": "pressKey", "key": "A" }, { "kind": "waitHeld" }, { "kind": "releaseKey", "key": "A" }""")))
			.Replace("\"curves\"", """ "defaults": [{ "type": "macroTimes", "values": { "heldMs": 50 } }], "curves" """, StringComparison.Ordinal)
			.Replace("\"buttonCount\": 16,", "\"buttonCount\": 16, \"atStart\": { \"y\": -1 },", StringComparison.Ordinal);
		using var running = _Fakes.BuildProfile(Load(json), CustomTypes.All);

		running.ProcessFrame(FromMilliseconds(10));
		Assert.Equal(-1.0, output.GetAxisValue(Axis.Y), 3);

		stick.SetAxisValue(Axis.X, 0.6);
		stick.PressButton(1);
		stick.PressButton(2);
		stick.PressButton(3);
		running.ProcessFrame(FromMilliseconds(10));
		Assert.Equal(0.5, output.GetAxisValue(Axis.X), 3);
		Assert.True(output.GetButtonState(1));
		Assert.Equal([typeof(PlaySoundCall), typeof(SpeakCall), typeof(StartProgramCall), typeof(StopProfileCall)], _Fakes.MacroHost.Started.Select(static call => call.GetType()));

		// As long as the profile says, and not as long as usual.
		running.ProcessFrame(FromMilliseconds(40));
		Assert.Equal([new(FakeInputSynthesizer.EventKind.KeyDown, NamedKey.A)], _Fakes.InputSynthesizer.Events);
		running.ProcessFrame(FromMilliseconds(20));
		Assert.Equal(FakeInputSynthesizer.EventKind.KeyUp, _Fakes.InputSynthesizer.Events[^1].Kind);
	}

	[Fact]
	public void ADeviceThatIsNotThere_IsNamed()
	{
		_Fakes.AddOutputDevice().AddButtons(16).Build();
		Assert.Contains("""AddInputDevice("Stick")""", Assert.Throws<InvalidOperationException>(() => _Fakes.BuildProfile(Load(Json(ButtonRoute)))).Message, StringComparison.Ordinal);
	}
}
