namespace SharpSticks.LinuxInput;

/// <summary>
/// Follows the running processes and the window in front for <see cref="ProcessCondition"/>s, as the watcher on
/// Windows does. One background thread for the whole process asks again and again: the window often, the list of
/// processes once a second. Each condition sets its event when it changes.
/// </summary>
/// <param name="processes">/proc.</param>
/// <param name="focus">Null where the session doesn't say which window is in front.</param>
/// <param name="poll">How often the window is asked for. Null for tests, which call <see cref="Refresh"/> themselves.</param>
internal sealed class LinuxProcessWatcher(IProcessFiles processes, IFocusedWindow? focus, TimeSpan? poll)
{
	/// <summary>The list of processes is read with every tenth look at the window.</summary>
	private const int LooksPerList = 10;

	//TODO: wait for the X server's PropertyNotify of the root window instead of asking ten times a second.
	private static readonly Lazy<LinuxProcessWatcher> _Instance =
		new(static () => new(new ProcFolder("/proc"), LinuxSession.OpenFocusedWindow(), TimeSpan.FromMilliseconds(100)));

	public static LinuxProcessWatcher Instance => _Instance.Value;

	private readonly Lock _Lock = new();
	private readonly List<Condition> _Conditions = [];
	private readonly List<int> _ProcessIds = [];
	private Thread? _Thread;

	public bool FocusKnown => focus is not null;

	/// <param name="processCondition">What to watch for.</param>
	/// <param name="changed">Set for every change. Without one, the condition has its own.</param>
	public IRuntimeCondition Open(ProcessCondition processCondition, EventWaitHandle? changed = null)
	{
		// Where the session doesn't tell which window is in front, as with Wayland, "in front" holds while the program
		// runs: the profile works and can't pause. Who shows the profile says so (FocusKnown).
		var condition = new Condition(this, focus is null ? processCondition with { Kind = ProcessConditionKind.Running } : processCondition, changed);
		lock (_Lock)
		{
			_Conditions.Add(condition);
			// The first frame already sees the current state.
			RefreshLocked(readsList: true);
			if (_Thread is null && poll is not null)
			{
				_Thread = new(Run) { IsBackground = true, Name = "SharpSticks process watcher" };
				_Thread.Start();
			}
		}

		return condition;
	}

	/// <summary>Looks at everything again.</summary>
	internal void Refresh(bool readsList = true)
	{
		lock (_Lock)
		{
			RefreshLocked(readsList);
		}
	}

	/// <summary>The names of all programs, each once, in the order of the alphabet.</summary>
	public IReadOnlyList<string> RunningPrograms()
	{
		var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
		var processIds = new List<int>();
		processes.FillProcessIds(processIds);
		foreach (var processId in processIds)
		{
			if (processes.TryRead(processId, out var facts) && ProcessNames.Shown(facts) is { IsEmpty: false } name)
			{
				names.Add(name.ToString());
			}
		}

		return [..names];
	}

	private void Remove(Condition condition)
	{
		lock (_Lock)
		{
			_Conditions.Remove(condition);
		}
	}

	private void Run()
	{
		for (var look = 1;; look++)
		{
			Thread.Sleep(poll!.Value);
			try
			{
				Refresh(readsList: look % LooksPerList == 0);
			}
			catch
			{
				// The next look tries again. Nothing here may end the process.
			}
		}
	}

	private void RefreshLocked(bool readsList)
	{
		if (_Conditions.Count == 0)
		{
			return;
		}

		var frontFacts = default(ProcessFacts);
		var hasFront = focus?.ProcessId() is { } front && processes.TryRead(front, out frontFacts);
		var anyRunning = false;
		foreach (var condition in _Conditions)
		{
			// A program in front runs, also before the list is read again.
			condition.Found = hasFront && ProcessNames.Matches(frontFacts, condition.Source);
			if (condition.Source.Kind == ProcessConditionKind.Running)
			{
				// Until then, it runs if it did.
				condition.Found |= !readsList && condition.IsActive;
				anyRunning = true;
			}
		}

		if (anyRunning && readsList)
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
		_ProcessIds.Clear();
		processes.FillProcessIds(_ProcessIds);
		if (_ProcessIds.Count == 0)
		{
			// No list: keep the last known state rather than reporting every process as gone.
			foreach (var condition in _Conditions)
			{
				condition.Found |= condition.Source.Kind == ProcessConditionKind.Running && condition.IsActive;
			}

			return;
		}

		foreach (var processId in _ProcessIds)
		{
			if (!processes.TryRead(processId, out var facts))
			{
				continue;
			}

			foreach (var condition in _Conditions)
			{
				if (condition.Source.Kind == ProcessConditionKind.Running && !condition.Found && ProcessNames.Matches(facts, condition.Source))
				{
					condition.Found = true;
				}
			}
		}
	}

	private sealed class Condition(LinuxProcessWatcher owner, ProcessCondition source, EventWaitHandle? shared) : IRuntimeCondition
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
}
