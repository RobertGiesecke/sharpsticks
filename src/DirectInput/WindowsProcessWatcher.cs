using System.Runtime.InteropServices;
using SharpSticks.InputAbstractions;

namespace SharpSticks.DirectInput;

/// <summary>
/// Tracks the foreground process and the running processes for <see cref="ProcessCondition"/>s.
/// One background thread for the whole process: a WinEvent hook reports foreground changes as
/// they happen. A process that runs is waited for, and only for one that doesn't run, or that can't be
/// waited for, all processes are listed from time to time: that takes milliseconds. Each
/// condition's state is recomputed under one lock and its <c>Changed</c> event set when it flips.
/// </summary>
internal sealed unsafe partial class WindowsProcessWatcher
{
	private const uint EventSystemForeground = 0x0003;
	private const uint WinEventOutOfContext = 0x0000;
	private const uint QsAllInput = 0x04FF;
	private const uint MwmoInputAvailable = 0x0004;
	private const uint WaitObject0 = 0;
	private const uint WaitFailed = 0xFFFFFFFF;
	private const uint Infinite = 0xFFFFFFFF;
	private const uint ProcessSynchronize = 0x00100000;
	private const uint PmRemove = 0x0001;
	private const uint Th32CsSnapProcess = 0x00000002;
	private const uint ProcessQueryLimitedInformation = 0x1000;
	private const int RefreshMilliseconds = 1000;
	private const int RefreshMillisecondsWithoutHook = 250;

	/// <summary>How often to look for a program that doesn't run. As soon as its window is in front, it is known anyway.</summary>
	private const int ListMilliseconds = 3000;

	/// <summary>The same for one that runs and can't be waited for.</summary>
	private const int ListMillisecondsWithoutHandle = 1000;

	/// <summary>One less than what Windows allows, which needs one for the messages itself.</summary>
	private const int MostHandles = 63;

	public static readonly WindowsProcessWatcher Instance = new();

	private readonly Lock _Lock = new();
	private readonly List<Condition> _Conditions = [];
	private readonly char[] _ImagePath = new char[1024];

	/// <summary>Not needed anymore. Only the thread closes them, because it may be waiting for them.</summary>
	private readonly List<nint> _Retired = [];

	/// <summary>Tells the thread that there is something else to wait for.</summary>
	private readonly AutoResetEvent _Wake = new(false);

	private Thread? _Thread;
	private long _ListedAt;

	/// <param name="processCondition">What to watch for.</param>
	/// <param name="changed">Set for every change. Without one, the condition has its own.</param>
	public IRuntimeCondition Open(ProcessCondition processCondition, EventWaitHandle? changed = null)
	{
		var condition = new Condition(this, processCondition, changed);
		lock (_Lock)
		{
			_Conditions.Add(condition);
			// The first frame already sees the current state.
			RefreshLocked(mustList: processCondition.Kind == ProcessConditionKind.Running);
			if (_Thread is null)
			{
				_Thread = new(Run) { IsBackground = true, Name = "SharpSticks process watcher" };
				_Thread.Start();
			}
		}

		_Wake.Set();

		return condition;
	}

	private void Remove(Condition condition)
	{
		lock (_Lock)
		{
			_Conditions.Remove(condition);
			Retire(condition);
		}

		_Wake.Set();
	}

	private void Retire(Condition condition)
	{
		if (condition.Process != 0)
		{
			_Retired.Add(condition.Process);
			condition.Process = 0;
		}
	}

	private void Refresh()
	{
		lock (_Lock)
		{
			RefreshLocked(mustList: false);
		}
	}

	/// <param name="mustList">Look at all processes now, also if that was done a moment ago.</param>
	private void RefreshLocked(bool mustList)
	{
		if (_Conditions.Count == 0)
		{
			return;
		}

		var foreground = GetForegroundExecutable(out var inFront);
		var isListed = true;
		foreach (var condition in _Conditions)
		{
			if (condition.Process != 0)
			{
				if (WaitForSingleObject(condition.Process, 0) != WaitObject0)
				{
					condition.Found = true;
					continue;
				}

				// There can be a second one of it.
				Retire(condition);
				mustList = true;
			}

			// A program in front runs, whatever the list of processes says a moment later.
			condition.Found = !foreground.IsEmpty && condition.Source.Matches(foreground);
			if (condition.Source.Kind == ProcessConditionKind.Running)
			{
				if (condition.Found)
				{
					condition.Process = OpenProcess(ProcessSynchronize, false, inFront);
				}

				isListed &= condition.Process != 0;
			}
		}

		if (!isListed)
		{
			if (mustList || UntilList() <= 0)
			{
				_ListedAt = Environment.TickCount64;
				MarkRunning();
			}
			else
			{
				// Until then, the last list is right.
				foreach (var condition in _Conditions)
				{
					condition.Found |= condition.Source.Kind == ProcessConditionKind.Running && condition.IsActive;
				}
			}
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

	/// <summary>The milliseconds until all processes are listed again. Null if every program that is asked for is being waited for.</summary>
	private long? UntilList()
	{
		long? interval = null;
		foreach (var condition in _Conditions)
		{
			if (condition.Source.Kind == ProcessConditionKind.Running && condition.Process == 0)
			{
				interval = Math.Min(interval ?? ListMilliseconds, condition.IsActive ? ListMillisecondsWithoutHandle : ListMilliseconds);
			}
		}

		return interval - (Environment.TickCount64 - _ListedAt);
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
					if (condition.Source.Kind == ProcessConditionKind.Running && !condition.Found && IsNamed(condition.Source, exe, entry.ProcessId))
					{
						condition.Found = true;
						// 0 for one that belongs to somebody with more rights, such as the guard of a game.
						condition.Process = OpenProcess(ProcessSynchronize, false, entry.ProcessId);
					}
				}
			}
		}
		finally
		{
			CloseHandle(snapshot);
		}
	}

	/// <param name="condition">What is looked for.</param>
	/// <param name="exe">Its file name. The list of processes has no more.</param>
	/// <param name="processId">Asked for the whole path, but only if the file name is right.</param>
	private bool IsNamed(ProcessCondition condition, ReadOnlySpan<char> exe, uint processId)
	{
		if (!condition.HasFolder)
		{
			return condition.Matches(exe);
		}

		var name = condition.ProcessName.AsSpan();
		name = name[(name.LastIndexOfAny('/', '\\') + 1)..];
		return TrimExe(name).Equals(TrimExe(exe), StringComparison.OrdinalIgnoreCase) && condition.Matches(GetExecutable(processId));

		static ReadOnlySpan<char> TrimExe(ReadOnlySpan<char> name) =>
			name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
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
			CloseHandle(snapshot);
		}

		return [..names];
	}

	private ReadOnlySpan<char> GetForegroundExecutable(out uint id)
	{
		id = 0;
		var window = GetForegroundWindow();
		if (window == 0)
		{
			return default;
		}

		uint processId;
		GetWindowThreadProcessId(window, &processId);
		if (processId == 0 || GetExecutable(processId) is not { IsEmpty: false } path)
		{
			return default;
		}

		id = processId;
		return path;
	}

	/// <summary>The whole path of the file a process runs. Empty if Windows doesn't say it. Only valid until the next call.</summary>
	private ReadOnlySpan<char> GetExecutable(uint processId)
	{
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

			return _ImagePath.AsSpan(0, (int)length);
		}
		finally
		{
			CloseHandle(process);
		}
	}

	private void Run()
	{
		var hook = SetWinEventHook(EventSystemForeground, EventSystemForeground, 0, &OnWinEvent, 0, 0,
			WinEventOutOfContext);
		var handles = stackalloc nint[MostHandles];
		handles[0] = _Wake.SafeWaitHandle.DangerousGetHandle();
		Msg message;
		while (true)
		{
			var (count, timeout) = Prepare(handles, hook != 0);
			var result = MsgWaitForMultipleObjectsEx(count, handles, timeout, QsAllInput, MwmoInputAvailable);
			// Out-of-context WinEvent callbacks are delivered while the queue is pumped.
			while (PeekMessageW(&message, 0, 0, 0, PmRemove))
			{
				TranslateMessage(&message);
				DispatchMessageW(&message);
			}

			if (result == WaitFailed)
			{
				// Should never happen, and must not become a loop without a pause.
				Thread.Sleep(RefreshMilliseconds);
			}

			// What a message says has been dealt with.
			if (result != WaitObject0 + count)
			{
				Refresh();
			}
		}
	}

	/// <summary>Closes what the thread has waited for, and says what to wait for now.</summary>
	/// <param name="handles">The first one stays. The processes come behind it.</param>
	/// <param name="hearsForeground">Windows says when another window comes to the front.</param>
	private (uint Count, uint Timeout) Prepare(nint* handles, bool hearsForeground)
	{
		lock (_Lock)
		{
			foreach (var process in _Retired)
			{
				CloseHandle(process);
			}

			_Retired.Clear();
			var count = 1;
			var timeout = long.MaxValue;
			foreach (var condition in _Conditions)
			{
				if (condition.Process == 0)
				{
					// The rest of it is in the list, which has its own time.
					timeout = Math.Min(timeout, hearsForeground ? condition.Source.Kind == ProcessConditionKind.Focused ? RefreshMilliseconds : long.MaxValue : RefreshMillisecondsWithoutHook);
				}
				else if (count < MostHandles)
				{
					handles[count++] = condition.Process;
				}
				else
				{
					timeout = Math.Min(timeout, RefreshMilliseconds);
				}
			}

			timeout = Math.Min(timeout, UntilList() ?? long.MaxValue);
			return ((uint)count, timeout == long.MaxValue ? Infinite : (uint)Math.Max(timeout, 0));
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

		/// <summary>A program of this name that runs, to wait for its end. 0 without one, and if it can't be waited for. Only touched under the lock.</summary>
		public nint Process { get; set; }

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
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool CloseHandle(nint handle);

	[LibraryImport("kernel32.dll")]
	private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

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