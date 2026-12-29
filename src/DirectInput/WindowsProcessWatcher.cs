namespace SharpSticks.DirectInput;

/// <summary>
/// Tracks the foreground process and the running processes for <see cref="ProcessCondition"/>s.
/// One background thread for the whole process: a WinEvent hook reports foreground changes as
/// they happen, and a once-a-second refresh catches processes starting and exiting. Each
/// condition's state is recomputed under one lock and its <c>Changed</c> event set when it flips.
/// </summary>
internal sealed unsafe partial class WindowsProcessWatcher
{
	private const uint EventSystemForeground = 0x0003;
	private const uint WinEventOutOfContext = 0x0000;
	private const uint QsAllInput = 0x04FF;
	private const uint MwmoInputAvailable = 0x0004;
	private const uint WaitTimeout = 0x00000102;
	private const uint PmRemove = 0x0001;
	private const uint Th32CsSnapProcess = 0x00000002;
	private const uint ProcessQueryLimitedInformation = 0x1000;
	private const int RefreshMilliseconds = 1000;
	private const int RefreshMillisecondsWithoutHook = 250;

	public static readonly WindowsProcessWatcher Instance = new();

	private readonly Lock _Lock = new();
	private readonly List<Condition> _Conditions = [];
	private readonly char[] _ImagePath = new char[1024];
	private Thread? _Thread;

	/// <param name="processCondition">What to watch for.</param>
	/// <param name="changed">Set for every change. Without one, the condition has its own.</param>
	public IRuntimeCondition Open(ProcessCondition processCondition, EventWaitHandle? changed = null)
	{
		var condition = new Condition(this, processCondition, changed);
		lock (_Lock)
		{
			_Conditions.Add(condition);
			// The first frame already sees the current state.
			RefreshLocked();
			if (_Thread is null)
			{
				_Thread = new(Run) { IsBackground = true, Name = "SharpSticks process watcher" };
				_Thread.Start();
			}
		}

		return condition;
	}

	private void Remove(Condition condition)
	{
		lock (_Lock)
		{
			_Conditions.Remove(condition);
		}
	}

	private void Refresh()
	{
		lock (_Lock)
		{
			RefreshLocked();
		}
	}

	private void RefreshLocked()
	{
		if (_Conditions.Count == 0)
		{
			return;
		}

		var foreground = GetForegroundExecutable();
		var anyRunning = false;
		foreach (var condition in _Conditions)
		{
			// A program in front runs, whatever the list of processes says a moment later.
			condition.Found = !foreground.IsEmpty && condition.Source.Matches(foreground);
			anyRunning |= condition.Source.Kind == ProcessConditionKind.Running;
		}

		if (anyRunning)
		{
			MarkRunning();
		}

		// What a program in front implies comes first. So nobody sees one in front that doesn't run.
		foreach (var condition in _Conditions)
		{
			if (condition.Found == (condition.Source.Kind == ProcessConditionKind.Running))
			{
				condition.Update(condition.Found);
			}
		}

		foreach (var condition in _Conditions)
		{
			condition.Update(condition.Found);
		}
	}

	private void MarkRunning()
	{
		var snapshot = CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);
		if (snapshot == -1)
		{
			// Keep the last known state rather than reporting every process as gone.
			foreach (var condition in _Conditions)
			{
				if (condition.Source.Kind == ProcessConditionKind.Running)
				{
					condition.Found |= condition.IsActive;
				}
			}

			return;
		}

		try
		{
			var entry = new ProcessEntry32W { Size = (uint)sizeof(ProcessEntry32W) };
			for (var more = Process32FirstW(snapshot, &entry); more; more = Process32NextW(snapshot, &entry))
			{
				var exe = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(entry.ExeFile);
				foreach (var condition in _Conditions)
				{
					if (condition.Source.Kind == ProcessConditionKind.Running && !condition.Found
					                                                          && condition.Source.Matches(exe))
					{
						condition.Found = true;
					}
				}
			}
		}
		finally
		{
			DirectInputNative.CloseHandle(snapshot);
		}
	}

	/// <summary>The file names of all processes, each once, in the order of the alphabet.</summary>
	public static IReadOnlyList<string> RunningPrograms()
	{
		var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
		var snapshot = CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);
		if (snapshot == -1)
		{
			return [];
		}

		try
		{
			var entry = new ProcessEntry32W { Size = (uint)sizeof(ProcessEntry32W) };
			for (var more = Process32FirstW(snapshot, &entry); more; more = Process32NextW(snapshot, &entry))
			{
				var exe = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(entry.ExeFile);
				// The first two entries of every list are the system itself.
				if (entry.ProcessId > 4 && !exe.IsEmpty)
				{
					names.Add(exe.ToString());
				}
			}
		}
		finally
		{
			DirectInputNative.CloseHandle(snapshot);
		}

		return [..names];
	}

	private ReadOnlySpan<char> GetForegroundExecutable()
	{
		var window = GetForegroundWindow();
		if (window == 0)
		{
			return default;
		}

		uint processId;
		GetWindowThreadProcessId(window, &processId);
		if (processId == 0)
		{
			return default;
		}

		var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
		if (process == 0)
		{
			return default;
		}

		try
		{
			var length = (uint)_ImagePath.Length;
			fixed (char* path = _ImagePath)
			{
				if (!QueryFullProcessImageNameW(process, 0, path, &length))
				{
					return default;
				}
			}

			return Path.GetFileName(_ImagePath.AsSpan(0, (int)length));
		}
		finally
		{
			DirectInputNative.CloseHandle(process);
		}
	}

	private void Run()
	{
		var hook = SetWinEventHook(EventSystemForeground, EventSystemForeground, 0, &OnWinEvent, 0, 0,
			WinEventOutOfContext);
		var timeout = hook == 0 ? RefreshMillisecondsWithoutHook : RefreshMilliseconds;
		Msg message;
		while (true)
		{
			var result = MsgWaitForMultipleObjectsEx(0, null, (uint)timeout, QsAllInput, MwmoInputAvailable);
			// Out-of-context WinEvent callbacks are delivered while the queue is pumped.
			while (PeekMessageW(&message, 0, 0, 0, PmRemove))
			{
				TranslateMessage(&message);
				DispatchMessageW(&message);
			}

			if (result == WaitTimeout)
			{
				Refresh();
			}
		}
	}

	[UnmanagedCallersOnly]
	private static void OnWinEvent(nint hook, uint eventType, nint window, int objectId, int childId,
		uint eventThread, uint eventTime)
	{
		try
		{
			Instance.Refresh();
		}
		catch
		{
			// Never let an exception cross into user32; the next timed refresh retries.
		}
	}

	private sealed class Condition(WindowsProcessWatcher owner, ProcessCondition source, EventWaitHandle? shared) : IRuntimeCondition
	{
		private readonly EventWaitHandle _Changed = shared ?? new AutoResetEvent(false);
		private volatile bool _IsActive;

		public ProcessCondition Source { get; } = source;

		/// <summary>Scratch for <see cref="RefreshLocked"/>; only touched under the lock.</summary>
		public bool Found { get; set; }

		public bool IsActive => _IsActive;

		public WaitHandle Changed => _Changed;

		public void Update(bool active)
		{
			if (_IsActive == active)
			{
				return;
			}

			_IsActive = active;
			_Changed.Set();
		}

		public void Dispose()
		{
			owner.Remove(this);
			if (shared is null)
			{
				_Changed.Dispose();
			}
		}
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct ProcessEntry32W
	{
		public uint Size;
		public uint Usage;
		public uint ProcessId;
		public nuint DefaultHeapId;
		public uint ModuleId;
		public uint Threads;
		public uint ParentProcessId;
		public int PriorityClassBase;
		public uint Flags;
		public fixed char ExeFile[260];
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct Msg
	{
		public nint Window;
		public uint Message;
		public nuint WParam;
		public nint LParam;
		public uint Time;
		public int X;
		public int Y;
		public uint Private;
	}

	[LibraryImport("user32.dll")]
	private static partial nint SetWinEventHook(uint eventMin, uint eventMax, nint module,
		delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> callback, uint processId, uint threadId,
		uint flags);

	[LibraryImport("user32.dll")]
	private static partial uint MsgWaitForMultipleObjectsEx(uint count, nint* handles, uint milliseconds,
		uint wakeMask, uint flags);

	[LibraryImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool PeekMessageW(Msg* message, nint window, uint filterMin, uint filterMax,
		uint remove);

	[LibraryImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool TranslateMessage(Msg* message);

	[LibraryImport("user32.dll")]
	private static partial nint DispatchMessageW(Msg* message);

	[LibraryImport("user32.dll")]
	private static partial nint GetForegroundWindow();

	[LibraryImport("user32.dll")]
	private static partial uint GetWindowThreadProcessId(nint window, uint* processId);

	[LibraryImport("kernel32.dll")]
	private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit,
		uint processId);

	[LibraryImport("kernel32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool QueryFullProcessImageNameW(nint process, uint flags, char* path, uint* length);

	[LibraryImport("kernel32.dll")]
	private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

	[LibraryImport("kernel32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool Process32FirstW(nint snapshot, ProcessEntry32W* entry);

	[LibraryImport("kernel32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool Process32NextW(nint snapshot, ProcessEntry32W* entry);
}