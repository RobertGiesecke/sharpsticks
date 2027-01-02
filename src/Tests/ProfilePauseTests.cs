using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What a profile says about pausing, and what the program that runs it does with it.</summary>
public sealed class ProfilePauseTests
{
	private static string[] Problems(string json) =>
		[..ProfileValidator.Validate(Load(json)).Select(static problem => $"{problem.Code} @ {problem.Path}")];

	private static string WithOutput(string json, string whilePaused) =>
		json.Replace("\"deviceId\": 1,", $"\"deviceId\": 1, \"whilePaused\": {{ {whilePaused} }},");

	private static string WithActivation(string json, string activation) =>
		json.Replace("\"id\": \"test\",", $"\"id\": \"test\", \"activation\": {{ {activation} }},");

	[Fact]
	public void Programs_AreNoProblem() =>
		Assert.Empty(Problems(WithActivation(Json(ButtonRoute), """ "programs": ["Game.exe", "other"], "whenUnfocused": "keepRunning" """)));

	[Fact]
	public void Programs_AreFileNames_AndListedOnce() =>
		Assert.Equal(["program.name @ activation.programs[1]", "program.duplicate @ activation.programs[2]"],
			Problems(WithActivation(Json(ButtonRoute), """ "programs": ["Game.exe", "C:\\Games\\Game.exe", "game"] """)));

	[Fact]
	public void Programs_CanHaveAFolder_ButNotAWholePath()
	{
		Assert.Empty(Problems(WithActivation(Json(ButtonRoute), """ "programs": ["bin/Game.exe", "other\\Game.exe"] """)));
		Assert.Equal(["program.duplicate @ activation.programs[1]", "program.name @ activation.programs[2]"],
			Problems(WithActivation(Json(ButtonRoute), """ "programs": ["bin/Game.exe", "BIN\\game", "bin//Game.exe"] """)));
	}

	[Theory]
	[InlineData("bin/game.exe", @"C:\Games\Bin\Game.exe", true)]
	[InlineData(@"bin\game", "/home/me/bin/game", true)]
	[InlineData("bin/game.exe", @"C:\Games\cabin\Game.exe", false)]
	[InlineData("bin/game.exe", @"C:\Games\Game.exe", false)]
	[InlineData("bin/game.exe", "Game.exe", false)]
	[InlineData("game.exe", @"C:\Games\Bin\Game.exe", true)]
	[InlineData("game.exe", @"C:\Games\Bin\OtherGame.exe", false)]
	public void AProgram_WithAFolder_IsOnlyTheOneThere(string asked, string executable, bool fits)
	{
		Assert.Equal(fits, ProcessEvents.For(asked).Running.Matches(executable));
		Assert.Equal(fits, ProgramNames.IsMeant(asked, executable));
	}

	[Fact]
	public void Activation_KnowsItsPrograms()
	{
		var activation = ProfileJson.Parse(WithActivation(Json(ButtonRoute), """ "programs": ["Game.exe"] """)).Activation!;
		Assert.True(activation.Names("game"));
		Assert.True(activation.Names("GAME.EXE"));
		Assert.False(activation.Names("game2.exe"));
		Assert.True(activation.Pauses);
		Assert.False((activation with { WhenUnfocused = UnfocusedBehavior.KeepRunning }).Pauses);
		Assert.False(new ActivationDto().Pauses);
	}

	[Fact]
	public void WhilePaused_IsChecked() =>
		Assert.Equal(
			[
				"value.missing @ outputs.vjoy.whilePaused.rx", "value.unexpected @ outputs.vjoy.whilePaused.x.value",
				"value.range @ outputs.vjoy.whilePaused.y.value", "axis.unknown @ outputs.vjoy.whilePaused.zz",
			],
			Problems(WithOutput(Json(ButtonRoute),
				"""
				"z": { "output": "keep" }, "x": { "output": "min", "value": 0.5 }, "y": { "output": "value", "value": 2 },
				"rx": { "output": "value" }, "zz": { "output": "center" }
				""")));

	[Fact]
	public void WhilePaused_RoundTrips()
	{
		var json = WithOutput(Json(ButtonRoute), """ "z": { "output": "value", "value": -0.25 } """);
		var again = ProfileJson.Parse(ProfileJson.Write(ProfileJson.Parse(json)));
		var paused = Assert.Single(again.Outputs!["vjoy"].WhilePaused!);
		Assert.Equal("z", paused.Key);
		Assert.Equal(new PausedAxisDto { Output = BlockedAxisBehavior.Value, Value = -0.25 }, paused.Value);
	}

	[Fact]
	public void PausedProfile_KeepsAThrottle_AndGoesOnWithTheSwitch()
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Z).AddButtons(16).Build();
		using var pause = new PauseSwitch();
		var profile = Load(WithOutput(Json(string.Join(",", ButtonRoute, AxisRoute(), AxisRoute("throttle", source: "z", target: "z"))),
			""" "z": { "output": "keep" } """));
		using var runtime = ProfileRuntime.Build(profile, fakes.InputDeviceFactory, fakes.OutputDeviceFactory,
			options: new() { Pause = pause });
		using var stop = new CancellationTokenSource();
		var running = Task.Run(() => runtime.Run(stop.Token));
		try
		{
			stick.SetAxisValue(Axis.X, 0.5);
			stick.SetAxisValue(Axis.Z, 0.7);
			stick.PressButton(1);
			WaitFor(() => output.GetButtonState(1) && output.GetAxisValue(Axis.Z) > 0.69 && output.GetAxisValue(Axis.X) > 0.49);

			pause.IsOn = true;
			WaitFor(() => !output.GetButtonState(1) && output.GetAxisValue(Axis.X) == 0);
			Assert.Equal(0.7, output.GetAxisValue(Axis.Z), 6);

			pause.IsOn = false;
			WaitFor(() => output.GetButtonState(1) && output.GetAxisValue(Axis.X) > 0.49);
		}
		finally
		{
			stop.Cancel();
			running.Wait(TimeSpan.FromSeconds(5));
		}
	}

	[Fact]
	public void HeldBackInputs_ReachNothing_AndAreDownWhenTheyAreLetThrough()
	{
		var inner = new FakeInputSynthesizer();
		var tracker = new HeldBackInput(inner);
		tracker.KeyDown(NamedKey.A);
		tracker.MouseButtonDown(OutputMouseButton.Left);
		tracker.Flush();

		tracker.HoldBack = true;
		tracker.Flush();
		Assert.Equal(
			[FakeInputSynthesizer.EventKind.KeyDown, FakeInputSynthesizer.EventKind.MouseButtonDown, FakeInputSynthesizer.EventKind.KeyUp, FakeInputSynthesizer.EventKind.MouseButtonUp],
			inner.Events.Select(static e => e.Kind));

		var before = inner.Events.Count;
		tracker.KeyUp(NamedKey.A);
		tracker.KeyDown(NamedKey.B);
		tracker.MoveMouseRelative(3, 4);
		tracker.Scroll(1, 0);
		tracker.Flush();
		Assert.Equal(before, inner.Events.Count);

		tracker.HoldBack = false;
		tracker.Flush();
		var back = inner.Events.Skip(before).ToArray();
		Assert.Equal([FakeInputSynthesizer.EventKind.KeyDown, FakeInputSynthesizer.EventKind.MouseButtonDown], back.Select(static e => e.Kind));
		Assert.Equal((Key)NamedKey.B, back[0].Key);
	}

	[Fact]
	public void HeldBackInputs_NeedNoRelease()
	{
		var inner = new FakeInputSynthesizer();
		var gate = new HeldBackInput(inner) { HoldBack = true };
		var held = new SharpSticks.InputSynthesis.HeldInputSynthesizer(gate);
		gate.Flush();
		held.KeyDown(NamedKey.A);
		held.ReleaseAll();
		Assert.Empty(inner.Events);
	}

	/// <summary>The first key and the first mouse button of a profile go down in the middle of a frame.</summary>
	[Fact]
	public void HeldBackInputs_AllocateNothing()
	{
		// Whatever the first use of these types costs is not what is asked here.
		PressAndRelease(Profile());

		var held = Profile();
		var before = AllocatedBytes.Start();
		PressAndRelease(held);
		Assert.Equal(0, AllocatedBytes.Since(before));
		return;

		// As a profile makes it.
		static IInputSynthesizer Profile() => new SharpSticks.InputSynthesis.HeldInputSynthesizer(new HeldBackInput(new NoInputSynthesizer()));

		static void PressAndRelease(IInputSynthesizer held)
		{
			held.KeyDown(NamedKey.A);
			held.KeyDown(NamedKey.B);
			held.MouseButtonDown(OutputMouseButton.Left);
			held.Flush();
			held.KeyUp(NamedKey.A);
			held.KeyUp(NamedKey.B);
			held.MouseButtonUp(OutputMouseButton.Left);
			held.Flush();
		}
	}

	/// <summary>The fake one keeps a list of its events.</summary>
	private sealed class NoInputSynthesizer : IInputSynthesizer
	{
		public void KeyDown(Key key) { }
		public void KeyUp(Key key) { }
		public void MouseButtonDown(OutputMouseButton button) { }
		public void MouseButtonUp(OutputMouseButton button) { }
		public void MoveMouseRelative(int dx, int dy) { }
		public void MoveMouseAbsolute(double x, double y) { }
		public void Scroll(int vertical, int horizontal, MouseScrollUnit unit = MouseScrollUnit.Notch) { }
		public void Flush() { }
	}

	private static void WaitFor(Func<bool> condition)
	{
		var until = DateTime.UtcNow.AddSeconds(10);
		while (!condition())
		{
			Assert.True(DateTime.UtcNow < until, "It didn't happen in time.");
			Thread.Sleep(5);
		}
	}
}
