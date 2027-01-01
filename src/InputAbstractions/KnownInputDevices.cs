namespace SharpSticks.InputAbstractions;

/// <summary>The list of the connected devices, kept until something changes, as far as somebody says when that is.</summary>
/// <param name="source">Who lists them.</param>
/// <param name="changed">Called when a device may have been plugged in or pulled out, once <see cref="Watch"/> was called.</param>
internal sealed class KnownInputDevices(IJoystickDeviceFactory source, Action changed) : IDisposable
{
	private readonly Lock _Gate = new();
	private IDeviceWatcher? _Watcher;
	private bool _HasLookedForWatcher;
	private bool _IsDisposed;
	private ImmutableArray<AvailableInputDevice> _Known;
	private long _ChangedAt;
	private int _Changes;

	/// <summary>A device that was just plugged in isn't always in the first list after it. Until then, nothing is kept.</summary>
	public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(2);

	public IJoystickDeviceFactory Source => source;

	public ImmutableArray<AvailableInputDevice> Connected()
	{
		Watch();
		int changes;
		lock (_Gate)
		{
			if (!_Known.IsDefault)
			{
				return _Known;
			}

			changes = _Changes;
		}

		// Not under the gate: it can take a while, and a change has to be heard during it.
		var found = source.EnumerateAvailableInputs();
		lock (_Gate)
		{
			if (_Watcher is not null && changes == _Changes && Environment.TickCount64 - _ChangedAt >= (long)Settle.TotalMilliseconds)
			{
				_Known = found;
			}
		}

		return found;
	}

	public void Watch()
	{
		lock (_Gate)
		{
			if (_HasLookedForWatcher || _IsDisposed)
			{
				return;
			}

			_HasLookedForWatcher = true;
			// Nobody knows whether something was plugged in just before.
			_ChangedAt = Environment.TickCount64;
			if (source.WatchDevices() is { } watcher)
			{
				_Watcher = watcher;
				watcher.DevicesMayHaveChanged += OnChanged;
			}
		}
	}

	private void OnChanged()
	{
		lock (_Gate)
		{
			(_Known, _ChangedAt) = (default, Environment.TickCount64);
			_Changes++;
		}

		changed();
	}

	public void Dispose()
	{
		IDeviceWatcher? watcher;
		lock (_Gate)
		{
			(watcher, _Watcher, _Known, _IsDisposed) = (_Watcher, null, default, true);
		}

		// Not under the gate: it waits for its own thread, which may want it.
		watcher?.Dispose();
	}
}
