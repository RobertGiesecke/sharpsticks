using Collections.Pooled;

namespace SharpSticks.Testing;

/// <summary>A device on a <see cref="FakePlugBoard"/>, whether it is plugged in or not.</summary>
public sealed class FakePlug
{
	internal FakePlug(string name, Guid productGuid, Guid instanceGuid)
	{
		(Name, ProductGuid, InstanceGuid) = (name, productGuid, instanceGuid);
	}

	public string Name { get; }
	public Guid ProductGuid { get; }
	public Guid InstanceGuid { get; }

	/// <summary>The instance id that it had with an earlier way to make them. See <see cref="InputDeviceIdentity.FormerInstanceGuid"/>.</summary>
	public Guid FormerInstanceGuid { get; init; }

	/// <summary>The id that the system gives it, as for a device that a profile has declared. Null: its place in the system's order.</summary>
	public int? DeviceId { get; set; }

	internal List<FakeJoystickDevice> Opened { get; } = [];

	/// <summary>The device as it was opened last. Set its axes and buttons here.</summary>
	public FakeJoystickDevice Device => Opened.Count > 0 ? Opened[^1] : throw new InvalidOperationException($"Nobody has opened '{Name}'.");

	/// <summary>How often it was opened.</summary>
	public int Opens => Opened.Count;

	/// <summary>What it reports to whoever opens it next.</summary>
	public Dictionary<Axis, double> Axes { get; } = [];

	/// <summary>The buttons that are down for whoever opens it next.</summary>
	public HashSet<int> Buttons { get; } = [];
}

/// <summary>
/// The USB ports of a test: devices are plugged in and pulled out, in any order, and a factory lists and opens
/// what is there. Every open gives a new <see cref="FakeJoystickDevice"/>, as a real system does.
/// </summary>
public sealed class FakePlugBoard : IJoystickDeviceFactory<FakeJoystickDevice>, IDisposable
{
	private readonly Lock _Gate = new();
	private readonly List<FakePlug> _Present = [];
	private readonly List<FakePlug> _All = [];
	private readonly List<Watcher> _Watchers = [];

	/// <summary>While false, devices are listed but can't be opened, as on Linux before the permissions are set.</summary>
	public bool CanOpen { get; set; } = true;

	/// <summary>
	/// So many times from now on, nothing can be opened although it is listed. For whoever tries only a few times: with
	/// <see cref="CanOpen"/>, the test would have to be in time.
	/// </summary>
	public int RefusedOpens { get; set; }

	/// <summary>How many watchers are listening.</summary>
	public int Watchers
	{
		get
		{
			lock (_Gate)
			{
				return _Watchers.Count;
			}
		}
	}

	/// <summary>How often the devices were listed.</summary>
	public int Listings { get; private set; }

	/// <param name="name">Its product name.</param>
	/// <param name="productGuid">Devices of the same model share it.</param>
	/// <param name="instanceGuid">Null: one of its own.</param>
	/// <param name="first">It comes first in the system's order, in front of what is there.</param>
	/// <param name="announce">False: the watchers hear nothing yet, as when more devices follow in the same moment.</param>
	/// <param name="formerInstanceGuid">See <see cref="FakePlug.FormerInstanceGuid"/>.</param>
	public FakePlug Add(string name, Guid productGuid, Guid? instanceGuid = null, bool first = false, bool announce = true, Guid formerInstanceGuid = default)
	{
		var plug = new FakePlug(name, productGuid, instanceGuid ?? Guid.CreateVersion7()) { FormerInstanceGuid = formerInstanceGuid };
		lock (_Gate)
		{
			_All.Add(plug);
		}

		PlugIn(plug, first, announce);
		return plug;
	}

	/// <summary>Plugs it in, as the last device in the system's order or the first one, and says so to the watchers.</summary>
	public void PlugIn(FakePlug plug, bool first = false, bool announce = true)
	{
		lock (_Gate)
		{
			_Present.Remove(plug);
			_Present.Insert(first ? 0 : _Present.Count, plug);
		}

		if (announce)
		{
			Announce();
		}
	}

	/// <summary>Pulls it out: whoever has it open can't read it anymore. Says so to the watchers.</summary>
	/// <param name="plug">The device.</param>
	/// <param name="failReads">False: the open devices go on reporting their last state, and only the watcher and the list tell.</param>
	public void Unplug(FakePlug plug, bool failReads = true)
	{
		lock (_Gate)
		{
			_Present.Remove(plug);
			if (failReads)
			{
				foreach (var device in plug.Opened)
				{
					if (!device.IsDisposed)
					{
						device.ReadError = $"'{plug.Name}' is gone.";
					}
				}
			}
		}

		Announce();
	}

	/// <summary>What a watcher says after a plug. Tests can also say it for nothing.</summary>
	public void Announce()
	{
		Watcher[] watchers;
		lock (_Gate)
		{
			watchers = [.._Watchers];
		}

		foreach (var watcher in watchers)
		{
			watcher.Raise();
		}
	}

	public ImmutableArray<AvailableInputDevice> EnumerateAvailableInputs()
	{
		lock (_Gate)
		{
			Listings++;
			return [.._Present.Select(static (plug, index) => new AvailableInputDevice(plug.DeviceId ?? index, plug.Name, plug.ProductGuid, [Axis.X, Axis.Slider1], 8) { InstanceGuid = plug.InstanceGuid, FormerInstanceGuid = plug.FormerInstanceGuid })];
		}
	}

	public PooledList<FakeJoystickDevice> EnumerateConnectedInputDevices() => OpenInputDevices(static _ => true);

	public PooledList<FakeJoystickDevice> OpenInputDevices(Func<InputDeviceIdentity, bool> isWanted)
	{
		var devices = new PooledList<FakeJoystickDevice>();
		lock (_Gate)
		{
			if (!CanOpen)
			{
				return devices;
			}

			if (RefusedOpens > 0)
			{
				RefusedOpens--;
				return devices;
			}

			for (var index = 0; index < _Present.Count; index++)
			{
				var plug = _Present[index];
				if (!isWanted(new() { ProductName = plug.Name, ProductGuid = plug.ProductGuid, InstanceGuid = plug.InstanceGuid, FormerInstanceGuid = plug.FormerInstanceGuid }))
				{
					continue;
				}

				// Without an id of its own it is the place in the system's order, which is what changes with every plug.
				var device = new FakeJoystickDevice(plug.DeviceId ?? index, plug.Name, [Axis.X, Axis.Slider1], 8, instanceGuid: plug.InstanceGuid, productGuid: plug.ProductGuid) { FormerInstanceGuid = plug.FormerInstanceGuid };
				foreach (var (axis, value) in plug.Axes)
				{
					device.SetAxisValue(axis, value);
				}

				foreach (var button in plug.Buttons)
				{
					device.PressButton(button);
				}

				plug.Opened.Add(device);
				devices.Add(device);
			}
		}

		return devices;
	}

	public IDeviceWatcher WatchDevices()
	{
		var watcher = new Watcher(this);
		lock (_Gate)
		{
			_Watchers.Add(watcher);
		}

		return watcher;
	}

	public void Dispose()
	{
		lock (_Gate)
		{
			foreach (var device in _All.SelectMany(static plug => plug.Opened))
			{
				device.Dispose();
			}
		}
	}

	private sealed class Watcher(FakePlugBoard board) : IDeviceWatcher
	{
		public event Action? DevicesMayHaveChanged;
		public void Raise() => DevicesMayHaveChanged?.Invoke();

		public void Dispose()
		{
			lock (board._Gate)
			{
				board._Watchers.Remove(this);
			}
		}
	}
}
