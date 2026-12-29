namespace SharpSticks.Tests;

public sealed class HostInputTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public HostInputTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddButtons(2).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(4).Build();
	}

	private FakeMouse FakeMouse => _Fakes.HostInput.Mouse;
	private FakeKeyboard FakeKeyboard => _Fakes.HostInput.Keyboard;

	public void Dispose() => _Fakes.Dispose();

	[Fact]
	public void Joystick_only_profile_opens_no_host_input()
	{
		using var runtime = Build([], _Stick.BindButton(1).RouteTo(_Output.BindButton(1)));

		Assert.Equal(0, _Fakes.HostInput.MouseOpenCount);
		Assert.Equal(0, _Fakes.HostInput.KeyboardOpenCount);
		Assert.Equal(0, _Fakes.HostInput.ConditionOpenCount);
	}

	[Fact]
	public void Key_drives_a_button_route()
	{
		using var runtime = Build([],
			Keyboard.Key(NamedKey.Keypad0).RouteTo(_Output.BindButton(1)),
			Keyboard.Key(NamedKey.A).RouteTo(_Output.BindButton(2)));

		FakeKeyboard.Press(NamedKey.Keypad0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(2));

		FakeKeyboard.Release(NamedKey.Keypad0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));
		Assert.Equal(1, _Fakes.HostInput.KeyboardOpenCount);
	}

	[Fact]
	public void Key_holds_a_layer()
	{
		var shifted = new Layer("shifted");
		using var runtime = Build([shifted],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(shifted),
			Keyboard.Key(NamedKey.LeftShift).UseLayer(shifted));

		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(2));

		FakeKeyboard.Press(NamedKey.LeftShift);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));
		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void Consumer_page_keys_are_rejected_at_build()
	{
		var error = Assert.Throws<NotSupportedException>(() =>
			Build([], Keyboard.Key(NamedKey.MediaPlayPause).RouteTo(_Output.BindButton(1))));
		Assert.Contains("keyboard page", error.Message);
	}

	[Fact]
	public void Mouse_button_drives_a_button_route()
	{
		using var runtime = Build([], Mouse.Right.RouteTo(_Output.BindButton(3)));

		FakeMouse.Press(NamedMouseButton.Right);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(3));

		FakeMouse.Release(NamedMouseButton.Right);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(3));
	}

	[Fact]
	public void Virtual_stick_integrates_clamps_holds_and_recenters()
	{
		using var runtime = Build([],
			Mouse.X.AsVirtualStick(recenter: Mouse.Middle).RouteTo(_Output.BindAxis(Axis.X)));
		runtime.ProcessWithDefaultFrameTime();

		FakeMouse.Move(250, 0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X), 1e-9);

		// No movement: the position holds.
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X), 1e-9);

		FakeMouse.Move(5000, 0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.X), 1e-9);

		// Clamped, so coming back starts from the edge rather than from 5.25.
		FakeMouse.Move(-500, 0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X), 1e-9);

		FakeMouse.Press(NamedMouseButton.Middle);
		FakeMouse.Move(300, 0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 1e-9);

		FakeMouse.Release(NamedMouseButton.Middle);
		FakeMouse.Move(-100, 0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(-0.1, _Output.GetAxisValue(Axis.X), 1e-9);
	}

	[Fact]
	public void First_frame_takes_the_baseline()
	{
		FakeMouse.Move(400, 0);
		using var runtime = Build([], Mouse.X.RouteTo(_Output.BindAxis(Axis.X)));

		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 1e-9);
	}

	[Fact]
	public void Delta_mode_reports_per_frame_movement()
	{
		using var runtime = Build([],
			Mouse.Y.AsDelta(countsPerUnit: 100).Inverted().RouteTo(_Output.BindAxis(Axis.Y)));
		runtime.ProcessWithDefaultFrameTime();

		FakeMouse.Move(0, 30);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(-0.3, _Output.GetAxisValue(Axis.Y), 1e-9);

		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Y), 1e-9);
	}

	[Fact]
	public void Unreadable_mouse_holds_the_output_and_keeps_the_stick_position()
	{
		using var runtime = Build([], Mouse.X.RouteTo(_Output.BindAxis(Axis.X)));
		runtime.ProcessWithDefaultFrameTime();
		FakeMouse.Move(600, 0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), 1e-9);

		// Like an unavailable joystick: the route is skipped, the output holds.
		FakeMouse.FailWith = "unplugged";
		FakeMouse.Move(100, 0);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), 1e-9);

		// The movement while unreadable arrives with the next good read.
		FakeMouse.FailWith = null;
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), 1e-9);
	}

	[Fact]
	public void Mouse_and_keyboard_share_one_device_each()
	{
		using var runtime = Build([],
			Mouse.X.RouteTo(_Output.BindAxis(Axis.X)),
			Mouse.Y.AsDelta().RouteTo(_Output.BindAxis(Axis.Y)),
			Mouse.Left.RouteTo(_Output.BindButton(1)),
			Keyboard.Key(NamedKey.A).RouteTo(_Output.BindButton(2)),
			Keyboard.Key(NamedKey.B).RouteTo(_Output.BindButton(3)));

		Assert.Equal(1, _Fakes.HostInput.MouseOpenCount);
		Assert.Equal(1, _Fakes.HostInput.KeyboardOpenCount);
	}

	[Fact]
	public void Focused_process_holds_a_layer()
	{
		var game = ProcessEvents.For("Infinity Battlescape.exe");
		var flight = new Layer("flight");
		using var runtime = Build([flight],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)).In(flight),
			game.Focused.UseLayer(flight));

		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));

		_Fakes.HostInput.SetProcess("infinity battlescape", running: true, focused: true);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));

		_Fakes.HostInput.SetProcess("explorer.exe", running: true, focused: true);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));
	}

	[Fact]
	public void Where_the_system_does_not_say_which_window_is_in_front_a_focused_process_is_one_that_runs()
	{
		_Fakes.HostInput.KnowsWindowInFront = false;
		var flight = new Layer("flight");
		using var runtime = Build([flight],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)).In(flight),
			ProcessEvents.For("Game.exe").Focused.UseLayer(flight));

		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));

		// Another window is in front, which nobody can tell here.
		_Fakes.HostInput.SetProcess("Game.exe", running: true);
		_Fakes.HostInput.SetProcess("explorer.exe", running: true, focused: true);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));

		_Fakes.HostInput.SetProcess("Game.exe", running: false);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));
	}

	[Fact]
	public void Running_condition_fires_press_and_release_macros()
	{
		var game = ProcessEvents.For("Game");
		using var runtime = Build([],
			game.Running.ComplexRoute(new()
			{
				OnPress = [Macros.Press(_Output.BindButton(1))],
				OnRelease = [Macros.Release(_Output.BindButton(1)), Macros.Press(_Output.BindButton(2))],
			}));

		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));

		_Fakes.HostInput.SetProcess("Game.exe", running: true);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));

		_Fakes.HostInput.SetProcess("Game.exe", running: false);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));
		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void Condition_that_already_holds_reads_pressed_on_the_first_frame()
	{
		_Fakes.HostInput.SetProcess("Game", running: true);
		using var runtime = Build([], ProcessEvents.For("game.exe").Running.RouteTo(_Output.BindButton(4)));

		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(4));
	}

	[Fact]
	public void Host_sources_without_host_input_fail_at_build()
	{
		_Fakes.HostInput.Supported = false;

		Assert.Throws<NotSupportedException>(() => Build([], Mouse.X.RouteTo(_Output.BindAxis(Axis.X))));
		Assert.Throws<NotSupportedException>(() =>
			Build([], Keyboard.Key(NamedKey.A).RouteTo(_Output.BindButton(1))));
		Assert.Throws<NotSupportedException>(() =>
			Build([], ProcessEvents.For("x").Running.RouteTo(_Output.BindButton(1))));
	}

	private IFakesOutputRuntimeContext Build(ImmutableArray<Layer> layers, params IConfigurableRoute[] routes) =>
		_Fakes.BuildRuntime(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			Layers = layers,
			Routes = [.. routes],
		});
}