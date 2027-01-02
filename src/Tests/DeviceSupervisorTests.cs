namespace SharpSticks.Tests;

/// <summary>Which device goes to which id when devices come and go (library design, section 6b).</summary>
public sealed class DeviceSupervisorTests : IDisposable
{
	private static readonly Guid Stick = new("11111111-0000-0000-0000-504944564944");
	private static readonly Guid Throttle = new("22222222-0000-0000-0000-504944564944");

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakePlugBoard _Board = new();
	private readonly FakeOutputDevice _Output;
	private readonly List<DeviceEvent> _Events = [];
	private readonly List<IDisposable> _Owned = [];
	private IFakesOutputRuntimeContext? _Runtime;

	public DeviceSupervisorTests()
	{
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
	}

	public void Dispose()
	{
		for (var index = _Owned.Count - 1; index >= 0; index--)
		{
			_Owned[index].Dispose();
		}

		_Board.Dispose();
		_Fakes.Dispose();
	}

	/// <summary>A runtime that sends the X axis of every device on the board to an axis of its own, and button 1 to a button.</summary>
	private DeviceSupervisor<FakeJoystickDevice, FakeOutputDevice> Start(DeviceSupervisorOptions? options = null, bool watch = true)
	{
		using var devices = _Board.EnumerateConnectedInputDevices();
		Axis[] targets = [Axis.X, Axis.Y, Axis.Z];
		_Runtime = _Fakes.BuildRuntime(new()
		{
			Name = "test",
			ConnectedDevices = [..devices],
			Routes =
			[
				..devices.Select((device, index) => (IConfigurableRoute)device.BindAxis(Axis.X).RouteTo(_Output.BindAxis(targets[index]))),
				..devices.Select((device, index) => (IConfigurableRoute)device.BindButton(1).RouteTo(_Output.BindButton(index + 1))),
			],
		});
		_Owned.Add(_Runtime);
		var supervisor = new DeviceSupervisor<FakeJoystickDevice, FakeOutputDevice>(
			_Runtime, _Board, watch ? _Board.WatchDevices() : null, options ?? new() { Settle = FromMilliseconds(1) });
		supervisor.Changed += change =>
		{
			lock (_Events)
			{
				_Events.Add(change);
			}
		};
		_Owned.Add(supervisor);
		return supervisor;
	}

	private DeviceEvent[] Events
	{
		get
		{
			lock (_Events)
			{
				return [.._Events];
			}
		}
	}

	private string Said => string.Join(' ', Events.Select(static change =>
		$"{change.Kind}:{string.Join('+', change.Slots)}{(change.Match is { } match ? $":{match}" : "")}"));

	/// <summary>Runs frames until it is so. The supervisor works on its own thread.</summary>
	private void Until(Func<bool> isTrue, string what)
	{
		var end = Environment.TickCount64 + 5000;
		while (true)
		{
			_Runtime!.ProcessWithDefaultFrameTime();
			if (isTrue())
			{
				return;
			}

			Assert.True(Environment.TickCount64 < end, $"Not within five seconds: {what}. Said: {Said}");
			Thread.Sleep(2);
		}
	}

	/// <summary>Gives the supervisor time to do what it should not do.</summary>
	private void Settle()
	{
		for (var frame = 0; frame < 40; frame++)
		{
			_Runtime!.ProcessWithDefaultFrameTime();
			Thread.Sleep(2);
		}
	}

	[Fact]
	public void One_of_three_is_pulled_out_and_comes_back_in_another_order()
	{
		var left = _Board.Add("Stick", Stick);
		var throttle = _Board.Add("Throttle", Throttle);
		var pedals = _Board.Add("Pedals", Guid.Empty);
		using var supervisor = Start();
		throttle.Device.SetAxisValue(Axis.X, 0.5);
		pedals.Device.SetAxisValue(Axis.X, -0.5);
		left.Device.SetAxisValue(Axis.X, 0.9);

		_Board.Unplug(left);
		Until(() => Said == "Lost:0", "the stick is said to be lost");

		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 3);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Y), 3);
		Assert.Equal(-0.5, _Output.GetAxisValue(Axis.Z), 3);
		Assert.Equal([0], supervisor.Missing);
		Assert.Equal("Stick", Events[0].ProductName);

		// It comes back behind the others: the system counts it as the third now.
		left.Axes[Axis.X] = 0.3;
		_Board.PlugIn(left);
		Until(() => Said == "Lost:0 Reconnected:0:Exact", "the stick is said to be back");

		Assert.Equal(0.3, _Output.GetAxisValue(Axis.X), 3);
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.Y), 3);
		Assert.Equal(-0.5, _Output.GetAxisValue(Axis.Z), 3);
		Assert.Empty(supervisor.Missing);
		// The others were not opened again.
		Assert.Equal((2, 1, 1), (left.Opens, throttle.Opens, pedals.Opens));
	}

	[Fact]
	public void The_other_one_of_a_product_takes_the_place_if_it_is_the_only_one_that_can_be_meant()
	{
		var old = _Board.Add("Stick", Stick);
		_Board.Add("Throttle", Throttle);
		using var supervisor = Start();
		_Board.Unplug(old);
		Until(() => Said == "Lost:0", "lost");

		// A replacement of the same model, in front of the throttle.
		var replacement = _Board.Add("Stick", Stick, first: true);
		Until(() => Said == "Lost:0 Reconnected:0:Product", "back by product");

		replacement.Device.SetAxisValue(Axis.X, 0.4);
		_Runtime!.ProcessWithDefaultFrameTime();
		Assert.Equal(0.4, _Output.GetAxisValue(Axis.X), 3);

		// From now on the id means the replacement: the old one doesn't push it out.
		_Board.PlugIn(old);
		Settle();
		Assert.Equal("Lost:0 Reconnected:0:Product", Said);
		Assert.Equal(1, old.Opens);
	}

	[Fact]
	public void Of_two_identical_sticks_the_one_that_stays_keeps_its_place_and_the_other_comes_back_to_its_own()
	{
		var left = _Board.Add("Stick", Stick);
		var right = _Board.Add("Stick", Stick);
		using var supervisor = Start();
		right.Device.SetAxisValue(Axis.X, 0.6);

		_Board.Unplug(left);
		Until(() => Said == "Lost:0", "lost");
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.Y), 3);

		left.Axes[Axis.X] = -0.2;
		_Board.PlugIn(left);
		Until(() => Said == "Lost:0 Reconnected:0:Exact", "back");

		Assert.Equal(-0.2, _Output.GetAxisValue(Axis.X), 3);
		Assert.Equal(0.6, _Output.GetAxisValue(Axis.Y), 3);
		Assert.Equal(1, right.Opens);
	}

	[Fact]
	public void Two_missing_sticks_and_one_that_is_neither_are_not_guessed()
	{
		var left = _Board.Add("Stick", Stick);
		var right = _Board.Add("Stick", Stick);
		using var supervisor = Start();
		_Board.Unplug(left);
		_Board.Unplug(right);
		Until(() => Said is "Lost:0 Lost:1" or "Lost:1 Lost:0", "both lost");
		var lost = Said;

		var third = _Board.Add("Stick", Stick);
		Until(() => Events.Length == 3, "the question");

		var question = Events[2];
		Assert.Equal(DeviceEventKind.NeedsChoice, question.Kind);
		Assert.Equal([0, 1], question.Slots);
		Assert.Equal([third.InstanceGuid], question.Candidates.Select(static device => device.InstanceGuid));
		Assert.Equal(0, third.Opens);

		// Asked once, however often the system mentions devices.
		_Board.Announce();
		_Board.Announce();
		Settle();
		Assert.Equal(3, Events.Length);

		// The answer binds it, and the other id goes on waiting.
		third.Axes[Axis.X] = 0.7;
		supervisor.Assign(1, third.InstanceGuid);
		Until(() => Said == $"{lost} NeedsChoice:0+1 Reconnected:1:Chosen", "the chosen one is back");
		Assert.Equal(0.7, _Output.GetAxisValue(Axis.Y), 3);
		Assert.Equal([0], supervisor.Missing);

		// Its own device still comes back to the id that is left.
		_Board.PlugIn(left);
		Until(() => Said.EndsWith(" Reconnected:0:Exact", StringComparison.Ordinal), "the left one is back");
	}

	[Fact]
	public void One_missing_stick_and_two_new_ones_are_not_guessed()
	{
		var old = _Board.Add("Stick", Stick);
		using var supervisor = Start();
		_Board.Unplug(old);
		Until(() => Said == "Lost:0", "lost");

		var first = _Board.Add("Stick", Stick, announce: false);
		var second = _Board.Add("Stick", Stick);
		Until(() => Events.Length == 2 && Events[1].Candidates.Length == 2, "the question with both");

		Assert.Equal(DeviceEventKind.NeedsChoice, Events[^1].Kind);
		Assert.Equal((0, 0), (first.Opens, second.Opens));

		supervisor.Assign(0, second.InstanceGuid);
		Until(() => Said.EndsWith(" Reconnected:0:Chosen", StringComparison.Ordinal), "chosen");
		Assert.Equal((0, 1), (first.Opens, second.Opens));
	}

	[Fact]
	public void A_device_that_is_connected_is_never_given_to_another_id()
	{
		var left = _Board.Add("Stick", Stick);
		var right = _Board.Add("Stick", Stick);
		using var supervisor = Start();
		_Board.Unplug(left);
		Until(() => Said == "Lost:0", "lost");

		// The user points at the stick that is in use for the other id.
		supervisor.Assign(0, right.InstanceGuid);
		Settle();

		Assert.Equal("Lost:0", Said);
		Assert.Equal(1, right.Opens);
		Assert.Equal([0], supervisor.Missing);
	}

	[Fact]
	public void Buttons_held_when_it_comes_back_wait_for_their_next_press()
	{
		var stick = _Board.Add("Stick", Stick);
		using var supervisor = Start();
		_Board.Unplug(stick);
		Until(() => Said == "Lost:0", "lost");

		stick.Buttons.Add(1);
		_Board.PlugIn(stick);
		Until(() => Said == "Lost:0 Reconnected:0:Exact", "back");
		Assert.False(_Output.GetButtonState(1));

		stick.Device.ReleaseButton(1);
		_Runtime!.ProcessWithDefaultFrameTime();
		stick.Device.PressButton(1);
		_Runtime!.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(1));
	}

	[Fact]
	public void A_device_that_only_the_system_reports_as_gone_is_taken_away()
	{
		var stick = _Board.Add("Stick", Stick);
		using var supervisor = Start();
		stick.Device.SetAxisValue(Axis.X, 0.8);
		stick.Device.PressButton(1);
		_Runtime!.ProcessWithDefaultFrameTime();
		var held = stick.Device;

		// DirectInput goes on answering for a while: only the notification tells.
		_Board.Unplug(stick, failReads: false);
		Until(() => Said == "Lost:0", "lost");
		Until(() => held.IsDisposed, "closed");

		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 3);
		Assert.False(_Output.GetButtonState(1));
	}

	[Fact]
	public void A_device_that_fails_without_a_word_from_the_system_is_opened_again()
	{
		var stick = _Board.Add("Stick", Stick);
		using var supervisor = Start(watch: false);
		var first = stick.Device;

		// The read fails although the device is still listed.
		first.ReadError = "The handle is dead.";
		stick.Axes[Axis.X] = 0.25;
		Until(() => Said == "Lost:0 Reconnected:0:Exact", "lost and back");

		Until(() => first.IsDisposed, "closed");
		Assert.Equal(2, stick.Opens);
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X), 3);
	}

	[Fact]
	public void A_device_that_can_not_be_opened_yet_is_tried_again()
	{
		var stick = _Board.Add("Stick", Stick);
		using var supervisor = Start(new() { Settle = FromMilliseconds(20), OpenAttempts = 50 });
		_Board.Unplug(stick);
		Until(() => Said == "Lost:0", "lost");

		// Listed, but the permissions aren't there yet. No further word from the system follows.
		_Board.CanOpen = false;
		_Board.PlugIn(stick);
		var listings = _Board.Listings;
		Until(() => _Board.Listings >= listings + 3, "it looks again");
		Assert.Equal("Lost:0", Said);

		_Board.CanOpen = true;
		Until(() => Said == "Lost:0 Reconnected:0:Exact", "back");
	}

	[Fact]
	public void It_looks_only_after_the_devices_have_had_time_to_settle()
	{
		var clock = new ManualTimers();
		var stick = _Board.Add("Stick", Stick);
		using var supervisor = Start(new() { Time = clock });
		var listings = _Board.Listings;

		_Board.Unplug(stick, failReads: false);
		_Board.Announce();
		_Board.Announce();
		Wait(() => clock.Waiting == 1);
		clock.Pass(FromMilliseconds(290));
		Thread.Sleep(30);
		Assert.Equal(listings, _Board.Listings);
		Assert.Equal("", Said);

		clock.Pass(FromMilliseconds(10));
		Until(() => Said == "Lost:0", "lost");
		// One look for the three hints.
		Assert.Equal(listings + 1, _Board.Listings);
	}

	[Fact]
	public void A_device_that_was_missing_from_the_start_is_bound_when_it_appears()
	{
		var stick = _Board.Add("Stick", Stick);
		var throttle = _Board.Add("Throttle", Throttle);
		using var all = _Board.EnumerateConnectedInputDevices();
		var (stickDevice, throttleDevice) = (all[0], all[1]);
		_Board.Unplug(throttle);
		throttleDevice.Dispose();
		_Runtime = _Fakes.BuildRuntime(new()
		{
			Name = "test",
			ConnectedDevices = [stickDevice],
			MissingDevices = MissingDevices.Unavailable,
			Routes = [stickDevice.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)), throttleDevice.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y))],
		});
		_Owned.Add(_Runtime);
		var supervisor = new DeviceSupervisor<FakeJoystickDevice, FakeOutputDevice>(_Runtime, _Board, _Board.WatchDevices(), new()
		{
			Settle = FromMilliseconds(1),
			Identities = new Dictionary<int, InputDeviceIdentity>
			{
				[1] = new() { ProductName = "Throttle", ProductGuid = Throttle, InstanceGuid = throttle.InstanceGuid },
			},
		});
		supervisor.Changed += change =>
		{
			lock (_Events)
			{
				_Events.Add(change);
			}
		};
		_Owned.Add(supervisor);
		Assert.Equal([1], supervisor.Missing);

		throttle.Axes[Axis.X] = 0.45;
		_Board.PlugIn(throttle, first: true);
		Until(() => Said == "Reconnected:1:Exact", "it is there");

		Assert.Equal(0.45, _Output.GetAxisValue(Axis.Y), 3);
	}

	[Fact]
	public void A_device_is_bound_by_the_instance_id_that_it_had_formerly()
	{
		var stick = _Board.Add("Stick", Stick);
		using var all = _Board.EnumerateConnectedInputDevices();
		var stickDevice = all[0];
		// What the profile was saved with: an id that the throttle had when the backend made them another way.
		var saved = Guid.NewGuid();
		var missing = new FakeJoystickDevice(1, "Throttle", [Axis.X, Axis.Slider1], 8, instanceGuid: saved, productGuid: Throttle);
		_Runtime = _Fakes.BuildRuntime(new()
		{
			Name = "test",
			ConnectedDevices = [stickDevice],
			MissingDevices = MissingDevices.Unavailable,
			Routes = [stickDevice.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)), missing.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Y))],
		});
		missing.Dispose();
		_Owned.Add(_Runtime);
		var supervisor = new DeviceSupervisor<FakeJoystickDevice, FakeOutputDevice>(_Runtime, _Board, _Board.WatchDevices(), new()
		{
			Settle = FromMilliseconds(1),
			Identities = new Dictionary<int, InputDeviceIdentity> { [1] = new() { ProductName = "Throttle", ProductGuid = Throttle, InstanceGuid = saved } },
		});
		supervisor.Changed += change =>
		{
			lock (_Events)
			{
				_Events.Add(change);
			}
		};
		_Owned.Add(supervisor);

		// Two of the product come: without the former id nobody could tell which one it is.
		_Board.Add("Throttle", Throttle, announce: false);
		var mine = _Board.Add("Throttle", Throttle, announce: false, formerInstanceGuid: saved);
		mine.Axes[Axis.X] = 0.45;
		_Board.Announce();
		Until(() => Said == "Reconnected:1:Exact", "it is there");

		Assert.Equal(1, mine.Opens);
		Assert.Equal(0.45, _Output.GetAxisValue(Axis.Y), 3);
	}

	/// <summary>A runtime that waits for devices of which it only knows the names, with the ids from 1.</summary>
	private DeviceSupervisor<FakeJoystickDevice, FakeOutputDevice> StartWaitingFor(params string[] names)
	{
		Axis[] targets = [Axis.X, Axis.Y, Axis.Z];
		var missing = names.Select(static (name, index) => new FakeJoystickDevice(index + 1, name, [Axis.X, Axis.Slider1], 8)).ToArray();
		_Runtime = _Fakes.BuildRuntime(new()
		{
			Name = "test",
			ConnectedDevices = [],
			MissingDevices = MissingDevices.Unavailable,
			Routes = [..missing.Select((device, index) => (IConfigurableRoute)device.BindAxis(Axis.X).RouteTo(_Output.BindAxis(targets[index])))],
		});
		_Owned.Add(_Runtime);
		var supervisor = new DeviceSupervisor<FakeJoystickDevice, FakeOutputDevice>(_Runtime, _Board, _Board.WatchDevices(), new()
		{
			Settle = FromMilliseconds(1),
			Identities = missing.ToDictionary(static device => device.DeviceId, static device => new InputDeviceIdentity { ProductName = device.Name, ProductGuid = Guid.Empty }),
		});
		supervisor.Changed += change =>
		{
			lock (_Events)
			{
				_Events.Add(change);
			}
		};
		_Owned.Add(supervisor);
		return supervisor;
	}

	[Fact]
	public void A_device_that_only_has_a_name_is_bound_when_the_only_one_with_it_appears()
	{
		StartWaitingFor("Stick");
		_Board.Add("Throttle", Throttle);
		var stick = _Board.Add("Stick", Stick);
		stick.Axes[Axis.X] = 0.45;
		Until(() => Said == "Reconnected:1:Product", "it is there");
		Assert.Equal(0.45, _Output.GetAxisValue(Axis.X), 3);

		// It stays with it when another one with the name comes.
		var second = _Board.Add("Stick", Stick);
		Settle();
		Assert.Equal(("Reconnected:1:Product", 0), (Said, second.Opens));
	}

	[Fact]
	public void Two_devices_with_the_name_are_a_question_until_one_of_them_is_gone()
	{
		var supervisor = StartWaitingFor("Stick");
		var first = _Board.Add("Stick", Stick, announce: false);
		var second = _Board.Add("Stick", Throttle);
		Until(() => Said == "NeedsChoice:1", "the question");
		Assert.Equal([first.InstanceGuid, second.InstanceGuid], Events[0].Candidates.Select(static device => device.InstanceGuid));
		_Board.Announce();
		Settle();
		Assert.Equal(("NeedsChoice:1", 0, 0), (Said, first.Opens, second.Opens));
		Assert.Equal([1], supervisor.Missing);

		_Board.Unplug(first);
		Until(() => Said == "NeedsChoice:1 Reconnected:1:Product", "the other one is meant");
		Assert.Equal(1, second.Opens);
	}

	[Fact]
	public void Two_ids_with_the_same_name_do_not_share_one_device()
	{
		StartWaitingFor("Stick", "Stick");
		var stick = _Board.Add("Stick", Stick);
		Until(() => Said == "NeedsChoice:1+2", "the question");
		Assert.Equal(0, stick.Opens);
	}

	[Fact]
	public void The_input_side_of_a_virtual_output_device_is_left_alone()
	{
		var stick = _Board.Add("Stick", Stick);
		using var supervisor = Start(new() { Settle = FromMilliseconds(1), IsIgnored = static device => device.ProductName == "Virtual" });
		_Board.Unplug(stick);
		Until(() => Said == "Lost:0", "lost");

		// What the profile itself has created appears, and it even claims to be the stick.
		var own = _Board.Add("Virtual", Stick, stick.InstanceGuid);
		Settle();

		Assert.Equal("Lost:0", Said);
		Assert.Equal(0, own.Opens);
	}

	[Fact]
	public void The_virtual_stick_of_another_program_comes_back_to_who_reads_it()
	{
		var other = _Board.Add("vJoy Device", VirtualOutputProducts.VJoyProductGuid);
		using var supervisor = Start();
		_Board.Unplug(other);
		Until(() => Said == "Lost:0", "lost");
		_Board.Add("vJoy Device", VirtualOutputProducts.VJoyProductGuid, other.InstanceGuid);
		Until(() => Said.Contains("Reconnected:0", StringComparison.Ordinal), "back");
	}

	[Fact]
	public void It_stops_listening_when_it_is_disposed()
	{
		var stick = _Board.Add("Stick", Stick);
		var supervisor = Start();
		Assert.Equal(1, _Board.Watchers);

		supervisor.Dispose();
		_Owned.Remove(supervisor);
		_Board.Unplug(stick);
		Settle();

		Assert.Equal(0, _Board.Watchers);
		Assert.Equal("", Said);
		supervisor.Rescan();
	}

	private static void Wait(Func<bool> isTrue)
	{
		var end = Environment.TickCount64 + 5000;
		while (!isTrue())
		{
			Assert.True(Environment.TickCount64 < end, "It didn't happen within five seconds.");
			Thread.Sleep(2);
		}
	}
}
