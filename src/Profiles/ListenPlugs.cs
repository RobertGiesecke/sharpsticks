namespace SharpSticks.Profiles;

/// <summary>
/// The devices of a listener, kept in step with what is plugged in: one that arrives is opened and listened to, one
/// that leaves is closed and drops out. It only looks after the system's watcher has said that something may have
/// changed, and then a moment later, as the supervisor of a running profile does: devices appear in several
/// steps, and Linux sets the permissions of a new one after it is there.
/// </summary>
/// <remarks>Not thread safe, except that the watcher may speak at any time. Two devices of one product without an instance of their own count as one.</remarks>
public sealed class ListenPlugs<T> : IDisposable
	where T : JoystickDevice
{
	/// <summary>How long to wait after a hint before looking.</summary>
	public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(300);

	/// <summary>How often to look again, that long apart, while a device that is there can't be opened yet.</summary>
	public const int OpenAttempts = 4;

	private readonly IJoystickDeviceFactory<T> _Factory;
	private readonly TimeSpan _Settle;
	private readonly List<T> _Open = [];
	private IDeviceWatcher? _Watcher;
	private int _IsHinted;
	private TimeSpan? _LookAt;
	private int _Tries;

	/// <param name="factory">Lists and opens the devices.</param>
	/// <param name="settle">Not set: <see cref="Settle"/>.</param>
	public ListenPlugs(IJoystickDeviceFactory<T> factory, TimeSpan? settle = null) => (_Factory, _Settle) = (factory, settle ?? Settle);

	/// <summary>What is never opened. Null for none.</summary>
	public IgnoredHardware? Ignored { get; init; }

	/// <summary>What is open now.</summary>
	public IReadOnlyList<T> Devices => _Open;

	/// <summary>Opens everything that is connected and not ignored, and begins to watch. A system that can't tell when devices change keeps these.</summary>
	public IReadOnlyList<T> Open()
	{
		// First, so that nothing that is plugged in while the devices are opened is missed.
		_Watcher = _Factory.WatchDevices();
		if (_Watcher is not null)
		{
			_Watcher.DevicesMayHaveChanged += Hint;
		}

		if (Ignored is null)
		{
			using var devices = _Factory.EnumerateConnectedInputDevices();
			_Open.AddRange(devices);
		}
		else
		{
			var there = Listed();
			using var devices = _Factory.OpenInputDevices(identity => IsListed(there, identity));
			_Open.AddRange(devices);
		}

		return _Open;
	}

	private ImmutableArray<AvailableInputDevice> Listed()
	{
		var there = _Factory.EnumerateAvailableInputs();
		return Ignored?.Without(there, static device => new()
		{
			ProductName = device.ProductName, ProductGuid = device.ProductGuid, InstanceGuid = device.InstanceGuid, FormerInstanceGuid = device.FormerInstanceGuid,
		}) ?? there;
	}

	private static bool IsListed(ImmutableArray<AvailableInputDevice> there, InputDeviceIdentity identity) =>
		there.Any(listed => (listed.ProductGuid, listed.InstanceGuid) == (identity.ProductGuid, identity.InstanceGuid));

	private void Hint() => Volatile.Write(ref _IsHinted, 1);

	/// <summary>Gives the loop the devices that have arrived, and takes away those that have left.</summary>
	/// <param name="loop">What listens to them.</param>
	/// <param name="now">The clock of the loop.</param>
	/// <returns>Whether the loop has other devices now.</returns>
	public bool Update(ListenLoop loop, TimeSpan now)
	{
		if (Interlocked.Exchange(ref _IsHinted, 0) == 1)
		{
			(_LookAt, _Tries) = (now + _Settle, OpenAttempts);
		}

		if (_LookAt is not { } at || now < at)
		{
			return false;
		}

		_LookAt = null;
		var there = Listed();
		var hasChanged = false;
		for (var index = _Open.Count - 1; index >= 0; index--)
		{
			var device = _Open[index];
			if (!there.Any(listed => (listed.ProductGuid, listed.InstanceGuid) == (device.ProductGuid, device.InstanceGuid)))
			{
				_Open.RemoveAt(index);
				hasChanged |= loop.Remove(device) is not null;
				device.Dispose();
			}
		}

		var missing = there.Count(listed => !IsOpen(listed.ProductGuid, listed.InstanceGuid));
		if (missing > 0)
		{
			using var opened = _Factory.OpenInputDevices(identity => !IsOpen(identity.ProductGuid, identity.InstanceGuid) && (Ignored is null || IsListed(there, identity)));
			foreach (var device in opened)
			{
				_Open.Add(device);
				loop.Add(device);
				hasChanged = true;
			}

			// One that is listed and can't be opened yet may be a moment later.
			if (opened.Count < missing && --_Tries > 0)
			{
				_LookAt = now + _Settle;
			}
		}

		return hasChanged;
	}

	private bool IsOpen(Guid product, Guid instance) => _Open.Any(device => (device.ProductGuid, device.InstanceGuid) == (product, instance));

	public void Dispose()
	{
		if (_Watcher is { } watcher)
		{
			watcher.DevicesMayHaveChanged -= Hint;
			watcher.Dispose();
			_Watcher = null;
		}

		foreach (var device in _Open)
		{
			device.Dispose();
		}

		_Open.Clear();
	}
}
