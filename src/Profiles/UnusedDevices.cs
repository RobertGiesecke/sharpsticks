namespace SharpSticks.Profiles;

/// <summary>
/// The devices of a profile that no route reads. The runtime doesn't open them, so whoever shows live values does, and
/// this keeps them in step with what is plugged in: one that appears later is opened, and one that comes back is opened
/// again. It only looks after a hint, and then a moment later, as <see cref="ListenPlugs{T}"/> does.
/// </summary>
/// <remarks>Only for one thread at a time, except for <see cref="Hint"/>.</remarks>
internal sealed class UnusedDevices : IDisposable
{
	private sealed class Entry
	{
		public required JoystickDevice Device { get; init; }

		/// <summary>It was pulled out. What was opened stays dead, also when the device is back.</summary>
		public bool IsGone { get; set; }
	}

	private readonly Dictionary<int, Entry> _Open;
	private int _IsHinted;
	private long? _LookAt;
	private int _Tries;

	/// <param name="connected">Those that are open already. They are closed at the end.</param>
	public UnusedDevices(ImmutableArray<JoystickDevice> connected) =>
		_Open = connected.ToDictionary(static device => device.DeviceId, static device => new Entry { Device = device });

	/// <summary>The ids of all of them, connected or not.</summary>
	public ImmutableArray<int> Ids { get; init; } = [];

	/// <summary>Lists what is connected, with the ids that the profile has for it.</summary>
	public Func<ImmutableArray<AvailableInputDevice>> List { get; init; } = static () => [];

	/// <summary>Opens the connected devices that are wanted.</summary>
	public Func<Func<InputDeviceIdentity, bool>, ImmutableArray<JoystickDevice>> Open { get; init; } = static _ => [];

	/// <summary>Called with each hint, on the thread that gives it.</summary>
	public Action? Hinted { get; set; }

	public ImmutableArray<JoystickDevice> Devices => [.._Open.OrderBy(static entry => entry.Key).Select(static entry => entry.Value.Device)];

	/// <summary>Whether <see cref="Update"/> has something to do, now or soon.</summary>
	public bool IsDue => _LookAt is not null || Volatile.Read(ref _IsHinted) == 1;

	/// <summary>Something may have been plugged in or pulled out. From any thread.</summary>
	public void Hint()
	{
		if (Ids.IsEmpty)
		{
			return;
		}

		Volatile.Write(ref _IsHinted, 1);
		Hinted?.Invoke();
	}

	/// <summary>Looks at what is connected, if it is time for that.</summary>
	/// <returns>Whether <see cref="Devices"/> are others now.</returns>
	public bool Update(ITimeSource time)
	{
		var now = time.GetTimestamp();
		var settle = (long)(ListenPlugs<JoystickDevice>.Settle.TotalSeconds * time.Frequency);
		if (Interlocked.Exchange(ref _IsHinted, 0) == 1)
		{
			(_LookAt, _Tries) = (now + settle, ListenPlugs<JoystickDevice>.OpenAttempts);
		}

		if (_LookAt is not { } at || now < at)
		{
			return false;
		}

		_LookAt = null;
		var hasChanged = false;
		bool isComplete;
		try
		{
			isComplete = Look(ref hasChanged);
		}
		catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
		{
			isComplete = false;
		}

		// One that is listed and can't be opened yet may be a moment later.
		if (!isComplete && --_Tries > 0)
		{
			_LookAt = now + settle;
		}

		return hasChanged;
	}

	private bool Look(ref bool hasChanged)
	{
		var listed = List();
		foreach (var entry in _Open.Values)
		{
			entry.IsGone |= !listed.Any(device => IsSame(device, entry.Device));
		}

		AvailableInputDevice[] missing =
		[
			..listed.Where(device => Ids.Contains(device.DeviceId) && (!_Open.TryGetValue(device.DeviceId, out var known) || IsDead(known))
			                         // One that is open keeps its id, whatever the list says.
			                         && !_Open.Values.Any(other => !IsDead(other) && IsSame(device, other.Device))),
		];
		if (missing.Length == 0)
		{
			return true;
		}

		var opened = 0;
		foreach (var device in Open(identity => missing.Any(wanted => (wanted.ProductGuid, wanted.InstanceGuid) == (identity.ProductGuid, identity.InstanceGuid))))
		{
			// Between the list and here, it can have become another one.
			if (!missing.Any(wanted => wanted.DeviceId == device.DeviceId && IsSame(wanted, device)) || _Open.TryGetValue(device.DeviceId, out var old) && !IsDead(old))
			{
				device.Dispose();
				continue;
			}

			old?.Device.Dispose();
			_Open[device.DeviceId] = new() { Device = device };
			opened++;
			hasChanged = true;
		}

		return opened >= missing.Length;
	}

	private static bool IsDead(Entry entry) => entry.IsGone || !entry.Device.TryReadState(out _, out _);

	private static bool IsSame(AvailableInputDevice listed, JoystickDevice device) =>
		(listed.ProductGuid, listed.InstanceGuid) == (device.ProductGuid, device.InstanceGuid);

	public void Dispose()
	{
		foreach (var entry in _Open.Values)
		{
			entry.Device.Dispose();
		}
	}
}