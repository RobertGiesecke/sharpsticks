using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A profile goes on only because its editor is in front. Nothing that it presses may reach the page.</summary>
public sealed class ProfileHeldBackStartTests
{
	private const string ToKey =
		"""
		{ "kind": "button", "id": "key", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 2 },
		  "target": { "kind": "key", "key": "A" } }
		""";

	/// <summary>The button is down already in the first frame, and the profile was told to hold its keys back before that.</summary>
	/// <param name="startsPaused">Otherwise it is a process that starts for its editor.</param>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void TheFirstFrame_SendsNoKey(bool startsPaused)
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
		var keys = new FakeInputSynthesizer();
		using var outputs = new FakeOutputDeviceFactory(keys);
		outputs.Register(new(1, buttonCount: 16));
		using var pause = new PauseSwitch { IsOn = startsPaused };
		using var runtime = ProfileRuntime.Build(Load(Json(ToKey)), fakes.InputDeviceFactory, outputs, options: new() { Pause = pause });
		stick.PressButton(2);
		if (startsPaused)
		{
			using var stop = new CancellationTokenSource();
			var running = Task.Run(() => runtime.Run(stop.Token), TestContext.Current.CancellationToken);
			Assert.True(SpinWait.SpinUntil(() => keys.FlushCount > 0, Patience.Limit), "It didn't pause.");
			var flushes = keys.FlushCount;
			runtime.HoldsInputBack = true;
			pause.IsOn = false;
			Assert.True(SpinWait.SpinUntil(() => keys.FlushCount > flushes, Patience.Limit));
			stop.Cancel();
			Assert.True(running.Wait(Patience.Limit, TestContext.Current.CancellationToken));
		}
		else
		{
			runtime.HoldsInputBack = true;
			runtime.ProcessFrame();
		}

		Assert.Empty(keys.Events);
	}
}
