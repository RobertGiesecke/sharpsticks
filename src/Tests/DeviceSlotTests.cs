namespace SharpSticks.Tests;

/// <summary>Devices that are lost and come back while a runtime runs (library design, section 6b).</summary>
public sealed class DeviceSlotTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Left;
	private readonly FakeJoystickDevice _Right;
	private readonly FakeOutputDevice _Output;
	private readonly List<(int Slot, InputDeviceStatus Status)> _Statuses = [];

	public DeviceSlotTests()
	{
		_Left = _Fakes.AddInputDevice("Left").AddAxis(Axis.X).AddAxis(Axis.Slider1).AddButtons(8).Build();
		_Right = _Fakes.AddInputDevice("Right").AddAxis(Axis.X).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private IFakesOutputRuntimeContext Build(RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options)
	{
		var runtime = _Fakes.BuildRuntime(options);
		runtime.DeviceStatusChanged += (slot, status) => _Statuses.Add((slot, status));
		return runtime;
	}

	private IFakesOutputRuntimeContext Build(params IConfigurableRoute[] routes) =>
		Build(new RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> { Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [..routes] });

	/// <summary>A device like the one that was lost, as an enumeration after plugging it in again gives it.</summary>
	private FakeJoystickDevice Again(FakeJoystickDevice lost, int deviceId = 40) =>
		_Fakes.AddInputDevice(lost.Name, deviceId).AddAxis(Axis.X).AddAxis(Axis.Slider1).AddButtons(8).Build();

	[Fact]
	public void A_lost_device_reads_as_if_everything_on_it_was_let_go()
	{
		using var runtime = Build(
			_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Left.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Right.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y)),
			_Right.BindButton(1).RouteTo(_Output.BindButton(2)));
		_Left.SetAxisValue(Axis.X, 0.7);
		_Left.PressButton(1);
		_Right.SetAxisValue(Axis.X, -0.4);
		_Right.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), 3);
		Assert.True(_Output.GetButtonState(1));

		runtime.SetDevice(_Left.DeviceId, null);
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 3);
		Assert.False(_Output.GetButtonState(1));
		// The other device goes on.
		Assert.Equal(-0.4, _Output.GetAxisValue(Axis.Y), 3);
		Assert.True(_Output.GetButtonState(2));
		// Not by the frame, which has no time for it.
		Until(() => _Left.IsDisposed);
		Assert.False(runtime.HasDevice(_Left.DeviceId));
		Assert.True(runtime.HasDevice(_Right.DeviceId));
		Assert.Equal([(_Left.DeviceId, InputDeviceStatus.Missing)], _Statuses);
	}

	[Fact]
	public void A_lost_axis_goes_to_its_neutral_position_through_the_route()
	{
		using var runtime = Build(
			// A lever that rests at the start of its travel, read from 0 to 1, and one that is read the other way round.
			_Left.BindAxis(Axis.Slider1).FallbackTo(AxisDefault.Min).RouteTo(_Output.BindAxis(Axis.X)),
			(_Left.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned, Invert = true }).RouteTo(_Output.BindAxis(Axis.Y)),
			_Left.BindAxis(Axis.X).FallbackTo(0.5).RouteTo(_Output.BindAxis(Axis.Z), scale: 0.5, offset: 0.1));
		_Left.SetAxisValue(Axis.Slider1, 0.3);
		runtime.ProcessWithDefaultFrameTime();

		runtime.SetDevice(_Left.DeviceId, null);
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal(-1.0, _Output.GetAxisValue(Axis.X), 3);
		// A slider without a word about it rests at its start, which reads as 1 when it is inverted.
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.Y), 3);
		Assert.Equal(0.35, _Output.GetAxisValue(Axis.Z), 3);
	}

	[Theory]
	[InlineData(AxisMode.Signed, false, 0.0, null, Axis.X, 0.0)]
	[InlineData(AxisMode.Signed, false, 0.0, null, Axis.Slider2, -1.0)]
	[InlineData(AxisMode.Unsigned, false, 0.0, null, Axis.Slider1, 0.0)]
	[InlineData(AxisMode.Unsigned, false, 0.0, null, Axis.Rz, 0.5)]
	[InlineData(AxisMode.Unsigned, true, 0.0, -1.0, Axis.X, 1.0)]
	[InlineData(AxisMode.Signed, true, 0.0, 0.6, Axis.X, -0.6)]
	[InlineData(AxisMode.Signed, false, 0.2, 0.6, Axis.X, 0.5)]
	[InlineData(AxisMode.Signed, false, 0.2, 0.1, Axis.X, 0.0)]
	[InlineData(AxisMode.Unsigned, false, 0.5, 1.0, Axis.X, 1.0)]
	public void The_neutral_value_is_the_neutral_position_as_the_binding_reads_it(
		AxisMode mode, bool invert, double deadzone, double? neutral, Axis axis, double expected)
	{
		var binding = new AxisBinding(1, axis, mode, invert, deadzone) { Neutral = neutral };

		Assert.Equal(expected, binding.NeutralValue, 6);
	}

	[Fact]
	public void A_neutral_position_outside_the_travel_is_refused()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => _Left.BindAxis(Axis.X).FallbackTo(1.5));
	}

	[Fact]
	public void Losing_a_device_releases_what_it_held_and_ends_its_layer_hold()
	{
		var precise = new Layer("precise");
		using var runtime = Build(new RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			Layers = [precise],
			Routes =
			[
				_Left.BindButton(2).UseLayer(precise),
				_Right.BindButton(1).RouteTo(_Output.BindButton(1)),
				_Right.BindButton(1).RouteTo(_Output.BindButton(2)).In(precise),
				new ButtonMacroRoute
				{
					Binding = _Left.BindButton(3),
					OnPress = [Macros.Press(_Output.BindButton(5))],
					OnRelease = [Macros.Release(_Output.BindButton(5)), Macros.Press(_Output.BindButton(6))],
				},
			],
		});
		runtime.ProcessWithDefaultFrameTime();
		_Left.PressButton(2);
		_Left.PressButton(3);
		_Right.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
		Assert.True(_Output.GetButtonState(5));

		runtime.SetDevice(_Left.DeviceId, null);
		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessWithDefaultFrameTime();

		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(2));
		Assert.False(_Output.GetButtonState(5));
		// The macro has seen the release.
		Assert.True(_Output.GetButtonState(6));
	}

	[Fact]
	public void A_lost_device_makes_an_inverted_hold_active()
	{
		var relaxed = new Layer("relaxed");
		using var runtime = Build(new RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			Layers = [relaxed],
			Routes =
			[
				_Left.BindButton(2).UseLayer(relaxed, inverted: true),
				_Right.BindButton(1).RouteTo(_Output.BindButton(1)),
				_Right.BindButton(1).RouteTo(_Output.BindButton(2)).In(relaxed),
			],
		});
		_Left.PressButton(2);
		_Right.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));

		runtime.SetDevice(_Left.DeviceId, null);
		runtime.ProcessWithDefaultFrameTime();

		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void With_lost_devices_unavailable_an_axis_keeps_its_last_output_and_an_inverted_hold_stays_off()
	{
		var relaxed = new Layer("relaxed");
		using var runtime = Build(new RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			LostDevices = LostDevices.Unavailable,
			Layers = [relaxed],
			Routes =
			[
				_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
				_Left.BindButton(2).UseLayer(relaxed, inverted: true),
				_Right.BindButton(1).RouteTo(_Output.BindButton(1)),
				_Right.BindButton(1).RouteTo(_Output.BindButton(2)).In(relaxed),
			],
		});
		_Left.SetAxisValue(Axis.X, 0.7);
		_Left.PressButton(2);
		_Right.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();

		runtime.SetDevice(_Left.DeviceId, null);
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), 3);
		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(2));
	}

	[Fact]
	public void A_device_that_comes_back_is_read_again_whatever_its_own_id_is_now()
	{
		using var runtime = Build(
			_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Right.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y)));
		runtime.ProcessWithDefaultFrameTime();
		runtime.SetDevice(_Left.DeviceId, null);
		runtime.ProcessWithDefaultFrameTime();

		// The enumeration gave it the id that the right stick has in the profile.
		var back = Again(_Left, deviceId: _Right.DeviceId + 20);
		back.SetAxisValue(Axis.X, -0.25);
		_Right.SetAxisValue(Axis.X, 0.9);
		runtime.SetDevice(_Left.DeviceId, back);
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal(-0.25, _Output.GetAxisValue(Axis.X), 3);
		Assert.Equal(0.9, _Output.GetAxisValue(Axis.Y), 3);
		Assert.Equal([(_Left.DeviceId, InputDeviceStatus.Missing), (_Left.DeviceId, InputDeviceStatus.Connected)], _Statuses);
	}

	[Fact]
	public void Buttons_held_when_a_device_comes_back_count_from_their_next_press()
	{
		var other = new Layer("other");
		using var runtime = Build(new RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			Layers = [other],
			Routes =
			[
				_Left.BindButton(1).CycleLayers(other),
				new ButtonMacroRoute { Binding = _Left.BindButton(2), OnPress = [Macros.Press(_Output.BindButton(6))] },
				_Left.BindButton(3).RouteTo(_Output.BindButton(3)),
				_Right.BindButton(1).RouteTo(_Output.BindButton(1)),
				_Right.BindButton(1).RouteTo(_Output.BindButton(2)).In(other),
			],
		});
		_Right.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		runtime.SetDevice(_Left.DeviceId, null);
		runtime.ProcessWithDefaultFrameTime();

		var back = Again(_Left);
		back.PressButton(1);
		back.PressButton(2);
		back.PressButton(3);
		runtime.SetDevice(_Left.DeviceId, back);
		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessWithDefaultFrameTime();

		// Neither the layer cycle nor the macro has fired, and the plain route waits too.
		Assert.True(_Output.GetButtonState(1));
		Assert.False(_Output.GetButtonState(2));
		Assert.False(_Output.GetButtonState(6));
		Assert.False(_Output.GetButtonState(3));

		back.ReleaseButton(2);
		back.ReleaseButton(3);
		runtime.ProcessWithDefaultFrameTime();
		back.PressButton(2);
		back.PressButton(3);
		runtime.ProcessWithDefaultFrameTime();

		Assert.True(_Output.GetButtonState(6));
		Assert.True(_Output.GetButtonState(3));
		// Button 1 was never let go, so it still doesn't count.
		Assert.True(_Output.GetButtonState(1));

		back.ReleaseButton(1);
		runtime.ProcessWithDefaultFrameTime();
		back.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void The_layer_and_the_other_devices_carry_on_across_a_lost_device()
	{
		var other = new Layer("other");
		using var runtime = Build(new RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			Layers = [other],
			Routes =
			[
				_Right.BindButton(2).CycleLayers(other),
				_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
				_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X), scale: 0.5).In(other),
			],
		});
		runtime.ProcessWithDefaultFrameTime();
		_Right.PressButton(2);
		runtime.ProcessWithDefaultFrameTime();
		_Right.ReleaseButton(2);

		runtime.SetDevice(_Left.DeviceId, null);
		runtime.ProcessWithDefaultFrameTime();
		var back = Again(_Left);
		back.SetAxisValue(Axis.X, 0.8);
		runtime.SetDevice(_Left.DeviceId, back);
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 3);
	}

	[Fact]
	public void A_device_that_is_missing_at_the_start_fails_the_build_unless_asked_otherwise()
	{
		var options = new RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>
		{
			Name = "test",
			ConnectedDevices = [_Right],
			Routes = [_Left.BindAxis(Axis.X).FallbackTo(-0.5).RouteTo(_Output.BindAxis(Axis.X)), _Right.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y))],
		};

		Assert.Throws<InvalidOperationException>(() => _Fakes.BuildRuntime(options));

		// The failed build has closed the device, as it always did.
		var right = _Fakes.AddInputDevice("Right", 2).AddAxis(Axis.X).AddButtons(8).Build();
		using var runtime = Build(options with { ConnectedDevices = [right], MissingDevices = MissingDevices.Unavailable });
		right.SetAxisValue(Axis.X, 0.3);
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal([right.DeviceId, _Left.DeviceId], runtime.DeviceSlotIds);
		Assert.False(runtime.HasDevice(_Left.DeviceId));
		Assert.Equal(-0.5, _Output.GetAxisValue(Axis.X), 3);
		Assert.Equal(0.3, _Output.GetAxisValue(Axis.Y), 3);

		var late = Again(_Left);
		late.SetAxisValue(Axis.X, 0.6);
		runtime.SetDevice(_Left.DeviceId, late);
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal(0.6, _Output.GetAxisValue(Axis.X), 3);
		Assert.Equal([(_Left.DeviceId, InputDeviceStatus.Connected)], _Statuses);
	}

	[Fact]
	public void A_device_that_can_no_longer_be_read_counts_as_let_go_and_is_reported_once()
	{
		using var runtime = Build(
			_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Left.BindButton(1).RouteTo(_Output.BindButton(1)));
		_Left.SetAxisValue(Axis.X, 0.7);
		_Left.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();

		_Left.ReadError = "gone";
		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 3);
		Assert.False(_Output.GetButtonState(1));
		Assert.Equal([(_Left.DeviceId, InputDeviceStatus.ReadFailed)], _Statuses);

		// It can be read again: the axis is back at once, the button that is still down waits for its next press.
		_Left.ReadError = null;
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), 3);
		Assert.False(_Output.GetButtonState(1));
		Assert.Equal((_Left.DeviceId, InputDeviceStatus.Connected), _Statuses[^1]);
	}

	[Fact]
	public void A_missing_device_is_not_read()
	{
		using var runtime = Build(_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)), _Right.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y)));
		runtime.ProcessWithDefaultFrameTime();
		runtime.SetDevice(_Left.DeviceId, null);
		runtime.ProcessWithDefaultFrameTime();
		var (left, right) = (_Left.Reads, _Right.Reads);

		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal(left, _Left.Reads);
		Assert.Equal(right + 2, _Right.Reads);
	}

	[Fact]
	public void Setting_a_device_runs_a_frame_at_once_and_the_loop_waits_for_the_new_device()
	{
		using var runtime = Build(_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)), _Left.BindButton(1).RouteTo(_Output.BindButton(1)));
		_Left.SetAxisValue(Axis.X, 0.7);
		_Left.PressButton(1);
		using var stop = new CancellationTokenSource();
		var running = Task.Run(() => runtime.Run(stop.Token));
		try
		{
			Until(() => _Output.GetButtonState(1));

			// Nothing moves on any device, and still the outputs follow.
			runtime.SetDevice(_Left.DeviceId, null);
			// A frame sets the buttons before the axes, so each is waited for.
			Until(() => !_Output.GetButtonState(1));
			Until(() => Math.Abs(_Output.GetAxisValue(Axis.X)) < 0.001);

			var back = Again(_Left);
			runtime.SetDevice(_Left.DeviceId, back);
			Until(() => _Statuses.Contains((_Left.DeviceId, InputDeviceStatus.Connected)));

			// Only the new device says that it has something.
			back.SetAxisValue(Axis.X, -0.5);
			Until(() => Math.Abs(_Output.GetAxisValue(Axis.X) + 0.5) < 0.001);
		}
		finally
		{
			stop.Cancel();
			running.Wait(FromSeconds(5));
		}
	}

	[Fact]
	public void A_device_that_is_set_after_the_runtime_has_ended_is_closed()
	{
		var runtime = Build(_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)));
		var waiting = Again(_Left, 41);
		runtime.SetDevice(_Left.DeviceId, waiting);
		runtime.Dispose();
		var late = Again(_Left, 42);
		runtime.SetDevice(_Left.DeviceId, late);

		Assert.True(waiting.IsDisposed);
		Assert.True(late.IsDisposed);
	}

	[Fact]
	public void A_hat_that_is_pushed_when_its_device_comes_back_counts_from_its_next_push()
	{
		var hatted = _Fakes.AddInputDevice("Hatted", 7).AddButtons(2).AddHats(2).Build();
		using var runtime = Build(
			hatted.BindHat(1, HatDirection.Up).RouteTo(_Output.BindButton(1)),
			hatted.BindHat(1, HatDirection.Right).RouteTo(_Output.BindButton(2)),
			hatted.BindHat(2, HatDirection.Down).RouteTo(_Output.BindButton(3)));
		runtime.SetDevice(hatted.DeviceId, null);
		runtime.ProcessWithDefaultFrameTime();

		var back = _Fakes.AddInputDevice("Hatted", 47).AddButtons(2).AddHats(2).Build();
		back.SetHat(1, HatDirection.Up);
		runtime.SetDevice(hatted.DeviceId, back);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(1));

		// Moved on without letting go: still the push from before.
		back.SetHat(1, HatDirection.Right);
		back.SetHat(2, HatDirection.Down);
		runtime.ProcessWithDefaultFrameTime();
		Assert.False(_Output.GetButtonState(2));
		// The other hat was at rest and works at once.
		Assert.True(_Output.GetButtonState(3));

		back.SetHat(1, null);
		runtime.ProcessWithDefaultFrameTime();
		back.SetHat(1, HatDirection.Up);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
	}

	[Fact]
	public void A_lost_device_stays_lost_over_a_pause()
	{
		using var runtime = Build(
			_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Left.BindButton(1).Inverted().RouteTo(_Output.BindButton(1)),
			_Right.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y)),
			_Right.BindButton(1).RouteTo(_Output.BindButton(2)));
		_Left.SetAxisValue(Axis.X, 0.7);
		_Right.SetAxisValue(Axis.X, -0.4);
		_Right.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		runtime.SetDevice(_Left.DeviceId, null);
		runtime.ProcessWithDefaultFrameTime();

		runtime.Pause();
		Assert.False(_Output.GetButtonState(2));
		runtime.Resume();

		Assert.False(runtime.HasDevice(_Left.DeviceId));
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 3);
		// Not on because the button of a lost device reads released.
		Assert.False(_Output.GetButtonState(1));
		Assert.Equal(-0.4, _Output.GetAxisValue(Axis.Y), 3);
		Assert.True(_Output.GetButtonState(2));
	}

	[Fact]
	public void A_device_that_comes_back_during_a_pause_is_read_when_it_goes_on()
	{
		using var runtime = Build(
			_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			new ButtonMacroRoute { Binding = _Left.BindButton(2), OnPress = [Macros.Press(_Output.BindButton(6))] });
		runtime.ProcessWithDefaultFrameTime();
		runtime.SetDevice(_Left.DeviceId, null);
		runtime.ProcessWithDefaultFrameTime();
		runtime.Pause();

		var back = Again(_Left);
		back.SetAxisValue(Axis.X, 0.3);
		back.PressButton(2);
		runtime.SetDevice(_Left.DeviceId, back);
		runtime.Resume();
		runtime.ProcessWithDefaultFrameTime();

		Assert.True(runtime.HasDevice(_Left.DeviceId));
		Assert.Equal(0.3, _Output.GetAxisValue(Axis.X), 3);
		// Held when it came back: no press.
		Assert.False(_Output.GetButtonState(6));
	}

	[Fact]
	public void A_lost_device_stays_lost_when_the_next_state_takes_over()
	{
		IConfigurableRoute[] routes =
		[
			_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Left.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Left.BindAxis(Axis.X).InZone(-0.2, 0.2).RouteTo(_Output.BindButton(3)),
			_Right.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y)),
			_Right.BindButton(1).RouteTo(_Output.BindButton(2)),
		];
		IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> State(ImmutableArray<FakeJoystickDevice> connected) =>
			Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
			{
				Name = "test", ConnectedDevices = connected, MissingDevices = MissingDevices.Unavailable, DeviceOwnership = DeviceOwnership.Caller,
				OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput, Routes = [..routes],
			});

		var old = State([_Left, _Right]);
		_Left.SetAxisValue(Axis.X, 0.7);
		_Left.PressButton(1);
		_Right.SetAxisValue(Axis.X, -0.4);
		_Right.PressButton(1);
		old.ProcessFrame();
		Assert.True(_Output.GetButtonState(1));
		old.SetDevice(_Left.DeviceId, null);
		old.ProcessFrame();

		// As an Apply inside the process does it: the next state is built on the devices that are there.
		var next = State([_Right]);
		((IHandoverRuntime)next).TakeOverFrom((IHandoverRuntime)old);
		old.Dispose();

		Assert.False(next.HasDevice(_Left.DeviceId));
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 3);
		Assert.False(_Output.GetButtonState(1));
		// In neutral only because it is lost: that is in no zone.
		Assert.False(_Output.GetButtonState(3));
		Assert.Equal(-0.4, _Output.GetAxisValue(Axis.Y), 3);
		Assert.True(_Output.GetButtonState(2));

		var back = Again(_Left);
		back.SetAxisValue(Axis.X, 0.5);
		next.SetDevice(_Left.DeviceId, back);
		_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(4));
		next.ProcessFrame();
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X), 3);

		next.Dispose();
		// The one that came while it ran is its own. The one it was built with belongs to whoever built it.
		Assert.True(back.IsDisposed);
		Assert.False(_Right.IsDisposed);
	}

	[Fact]
	public void What_routes_read_on_a_device_that_is_missing_from_the_start_is_among_the_controls()
	{
		using var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = [_Right], MissingDevices = MissingDevices.Unavailable,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
			Routes =
			[
				_Left.BindAxis(Axis.Slider1).RouteTo(_Output.BindAxis(Axis.X)),
				_Left.BindButton(3).RouteTo(_Output.BindButton(1)),
				_Left.BindButton(3).RouteTo(_Output.BindButton(2)),
				_Right.BindButton(1).RouteTo(_Output.BindButton(3)),
			],
		});

		var controls = ((ITraceableRuntime)runtime).Controls;

		// Everything of the one that is there first, as always.
		Assert.Equal(JoystickControls.Of(_Right), controls.Take(JoystickControls.Of(_Right).Length));
		Assert.Equal(
			[new(RuntimeControlKind.Axis, _Left.DeviceId, (int)Axis.Slider1), new(RuntimeControlKind.Button, _Left.DeviceId, 3)],
			controls.Where(control => control.DeviceId == _Left.DeviceId));
	}

	[Fact]
	public void An_id_that_no_route_reads_is_refused()
	{
		using var runtime = Build(_Left.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)));

		Assert.Throws<ArgumentOutOfRangeException>(() => runtime.SetDevice(99, null));
	}

	private static void Until(Func<bool> isTrue)
	{
		var end = Environment.TickCount64 + 5000;
		while (!isTrue())
		{
			Assert.True(Environment.TickCount64 < end, "It didn't happen within five seconds.");
			Thread.Sleep(2);
		}
	}
}
