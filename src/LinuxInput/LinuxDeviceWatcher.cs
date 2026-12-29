namespace SharpSticks.LinuxInput;

/// <summary>
/// Hears from the kernel when an entry of <c>/dev/input</c> appears, goes or gets other permissions (inotify). The
/// last one matters: udev opens a new device to the user a moment after it has appeared.
/// </summary>
internal sealed class LinuxDeviceWatcher : IDeviceWatcher
{
	private const string InputDir = "/dev/input";
	private const uint InAttrib = 0x004;
	private const uint InCreate = 0x100;
	private const uint InDelete = 0x200;
	private const short PollIn = 0x001;

	private readonly int _Fd;
	private readonly Thread _Thread;
	private volatile bool _IsStopping;

	public event Action? DevicesMayHaveChanged;

	private LinuxDeviceWatcher(int fd)
	{
		_Fd = fd;
		_Thread = new(Run) { IsBackground = true, Name = "SharpSticks device watcher" };
		_Thread.Start();
	}

	/// <summary>Null if the kernel refuses, which leaves a failed read as the only sign of a lost device.</summary>
	public static LinuxDeviceWatcher? TryStart()
	{
		try
		{
			var fd = LinuxLibc.InotifyInit1(OpenFlags.NonBlock | OpenFlags.CloseOnExec);
			if (fd < 0)
			{
				return null;
			}

			if (LinuxLibc.InotifyAddWatch(fd, InputDir, InCreate | InDelete | InAttrib) < 0)
			{
				LinuxLibc.Close(fd);
				return null;
			}

			return new(fd);
		}
		catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
		{
			return null;
		}
	}

	private void Run()
	{
		// What happened to which entry doesn't matter: whoever listens looks for itself.
		Span<byte> events = stackalloc byte[4096];
		while (!_IsStopping)
		{
			var poll = new LinuxPollFd { Fd = _Fd, Events = PollIn };
			if (LinuxLibc.Poll(ref poll, 1, 250) <= 0)
			{
				continue;
			}

			var hasRead = false;
			while (LinuxLibc.Read(_Fd, ref MemoryMarshal.GetReference(events), (nuint)events.Length) > 0)
			{
				hasRead = true;
			}

			if (!hasRead)
			{
				// Readable and nothing to read: the descriptor is broken. Without this the loop would spin.
				return;
			}

			try
			{
				DevicesMayHaveChanged?.Invoke();
			}
			catch (Exception)
			{
				// A listener's fault must not end the watching.
			}
		}
	}

	public void Dispose()
	{
		if (_IsStopping)
		{
			return;
		}

		_IsStopping = true;
		if (Thread.CurrentThread != _Thread)
		{
			_Thread.Join(TimeSpan.FromSeconds(2));
		}

		LinuxLibc.Close(_Fd);
	}
}
