using System.Text.Json;

namespace SharpSticks.App;

/// <summary>
/// Which programs run and which one is in front, for <see cref="ProfileAutomation"/>. Tests have one that they set
/// by hand: no real program is ever started for a check.
/// </summary>
internal interface IProgramWatch : IDisposable
{
	/// <summary>False where the system doesn't say which window is in front.</summary>
	bool FocusKnown { get; }

	/// <summary>Something that <see cref="IsRunning"/> or <see cref="IsFocused"/> says may have changed. Raised on any thread.</summary>
	event Action? Changed;

	/// <summary>The programs to follow from now on, as the profiles name them.</summary>
	void Watch(IReadOnlyCollection<string> programs);

	/// <summary>Only known for a program that is followed.</summary>
	bool IsRunning(string program);

	/// <inheritdoc cref="IsRunning"/>
	bool IsFocused(string program);

	/// <summary>The file names of all programs that run now, for a picker.</summary>
	ImmutableArray<string> Running();
}

/// <summary>
/// The system's own conditions, the same ones that a profile uses for a program as a button: one mechanism watches
/// the programs for both.
/// </summary>
/// <param name="host">Null where the system has none: then no program ever counts as running.</param>
internal sealed class HostProgramWatch(IHostInputFactory? host) : IProgramWatch
{
	/// <summary>How often the conditions are looked at if there are more than one wait can take.</summary>
	private static readonly TimeSpan _Poll = TimeSpan.FromMilliseconds(50);

	/// <summary>A wait takes 64 handles, and one is for <see cref="_Rewatch"/>.</summary>
	private const int MaxHandles = 63;

	private readonly Lock _Gate = new();
	private readonly Dictionary<string, Followed> _Followed = new(StringComparer.OrdinalIgnoreCase);
	private readonly AutoResetEvent _Rewatch = new(false);
	private readonly AutoResetEvent _AnyChanged = new(false);
	private Thread? _Thread;
	private volatile bool _IsDisposed;
	private bool? _FocusKnown;

	private sealed record Followed(IRuntimeCondition? Running, IRuntimeCondition? Focused);

	public event Action? Changed;

	public bool FocusKnown
	{
		get
		{
			lock (_Gate)
			{
				return _FocusKnown ??= Probe();
			}
		}
	}

	/// <summary>
	/// The system says whether it can tell. Opening a condition for a name that no program has shows whether it has such
	/// conditions at all.
	/// </summary>
	private bool Probe()
	{
		if (host is not { KnowsWindowInFront: true })
		{
			return false;
		}

		using var condition = Open(new() { ProcessName = "sharpsticks-focus-probe", Kind = ProcessConditionKind.Focused });
		return condition is not null;
	}

	private IRuntimeCondition? Open(ProcessCondition condition)
	{
		try
		{
			// All of them signal one event, as in a runtime: a wait takes only 64 handles.
			return host?.OpenProcessCondition(condition, _AnyChanged);
		}
		catch (NotSupportedException)
		{
			return null;
		}
	}

	public void Watch(IReadOnlyCollection<string> programs)
	{
		lock (_Gate)
		{
			if (_IsDisposed)
			{
				return;
			}

			var wanted = programs.Select(ProgramNames.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
			foreach (var gone in _Followed.Keys.Where(name => !wanted.Contains(name)).ToArray())
			{
				_Followed.Remove(gone, out var followed);
				followed!.Running?.Dispose();
				followed.Focused?.Dispose();
			}

			// Where the system can't tell, its condition for "in front" holds while the program runs. Here nothing is in front then.
			var focusKnown = _FocusKnown ??= Probe();
			foreach (var name in wanted)
			{
				if (!_Followed.ContainsKey(name))
				{
					_Followed.Add(name, new(
						Open(new() { ProcessName = name, Kind = ProcessConditionKind.Running }),
						focusKnown ? Open(new() { ProcessName = name, Kind = ProcessConditionKind.Focused }) : null));
				}
			}

			if (_Thread is null && _Followed.Count > 0)
			{
				_Thread = new(Run) { IsBackground = true, Name = "SharpSticks programs" };
				_Thread.Start();
			}
		}

		_Rewatch.Set();
	}

	public bool IsRunning(string program)
	{
		lock (_Gate)
		{
			return _Followed.GetValueOrDefault(ProgramNames.Key(program))?.Running?.IsActive == true;
		}
	}

	public bool IsFocused(string program)
	{
		lock (_Gate)
		{
			return _Followed.GetValueOrDefault(ProgramNames.Key(program))?.Focused?.IsActive == true;
		}
	}

	public ImmutableArray<string> Running() => [..host?.RunningPrograms() ?? []];

	private void Run()
	{
		while (!_IsDisposed)
		{
			WaitHandle[] handles;
			bool isComplete;
			lock (_Gate)
			{
				// Conditions may share a handle, which then counts once.
				var changed = _Followed.Values.SelectMany(static followed => new[] { followed.Running?.Changed, followed.Focused?.Changed })
					.OfType<WaitHandle>().Distinct().ToArray();
				var hasAll = _Followed.Values.All(static followed => (followed.Running is null || followed.Running.Changed is not null)
				                                                    && (followed.Focused is null || followed.Focused.Changed is not null));
				isComplete = hasAll && changed.Length <= MaxHandles;
				handles = isComplete ? [..changed, _Rewatch] : [_Rewatch];
			}

			int woken;
			try
			{
				woken = WaitHandle.WaitAny(handles, isComplete ? Timeout.InfiniteTimeSpan : _Poll);
			}
			catch (ObjectDisposedException)
			{
				// A program is not followed anymore. The next round has the handles that are left.
				continue;
			}

			if (!_IsDisposed && woken != handles.Length - 1)
			{
				Changed?.Invoke();
			}
		}
	}

	public void Dispose()
	{
		lock (_Gate)
		{
			_IsDisposed = true;
			foreach (var followed in _Followed.Values)
			{
				followed.Running?.Dispose();
				followed.Focused?.Dispose();
			}

			_Followed.Clear();
		}

		_Rewatch.Set();
	}
}

/// <summary>
/// Programs that only a file says are running, to look at the page and to check it: SHARPSTICKS_PROGRAMS_FILE names a
/// JSON file such as <c>{ "running": ["bin/Game.exe"], "focused": "Game.exe", "focusKnown": true }</c>, which is read
/// again whenever it changes. With <c>"pausedByButton": true</c>, the button that pauses the running profile is on.
/// </summary>
internal sealed class SimulatedPrograms : IProgramWatch
{
	private static readonly TimeSpan _Poll = TimeSpan.FromMilliseconds(100);

	private readonly string _Path;
	private readonly Timer _Timer;
	private readonly Lock _Gate = new();
	private string? _Text;
	private ImmutableArray<string> _Running = [];
	private string? _Focused;
	private bool _FocusKnown = true;
	private volatile bool _IsPausedByButton;

	public bool IsPausedByButton => _IsPausedByButton;

	public static SimulatedPrograms? FromEnvironment() =>
		Environment.GetEnvironmentVariable("SHARPSTICKS_PROGRAMS_FILE") is { Length: > 0 } path ? new(path) : null;

	private SimulatedPrograms(string path)
	{
		_Path = path;
		Read();
		_Timer = new(_ => Read(), null, _Poll, _Poll);
	}

	public event Action? Changed;

	public bool FocusKnown
	{
		get
		{
			lock (_Gate)
			{
				return _FocusKnown;
			}
		}
	}

	public void Watch(IReadOnlyCollection<string> programs)
	{
	}

	public bool IsRunning(string program)
	{
		lock (_Gate)
		{
			// One in front runs, also if the file forgets to say so.
			return _Focused is { } focused && ProgramNames.IsMeant(program, focused) || _Running.Any(running => ProgramNames.IsMeant(program, running));
		}
	}

	public bool IsFocused(string program)
	{
		lock (_Gate)
		{
			return _Focused is { } focused && ProgramNames.IsMeant(program, focused);
		}
	}

	public ImmutableArray<string> Running()
	{
		lock (_Gate)
		{
			return [.._Running.Select(static path => path[(path.LastIndexOfAny(['/', '\\']) + 1)..])];
		}
	}

	private void Read()
	{
		string text;
		try
		{
			text = File.Exists(_Path) ? File.ReadAllText(_Path) : string.Empty;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// It is being written. The next round reads it.
			return;
		}

		lock (_Gate)
		{
			if (text == _Text)
			{
				return;
			}

			try
			{
				using var document = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
				var root = document.RootElement;
				_Running = root.TryGetProperty("running", out var running)
					? [..running.EnumerateArray().Select(static program => program.GetString()!)]
					: [];
				_Focused = root.TryGetProperty("focused", out var focused) ? focused.GetString() : null;
				_FocusKnown = !root.TryGetProperty("focusKnown", out var known) || known.GetBoolean();
				_IsPausedByButton = root.TryGetProperty("pausedByButton", out var paused) && paused.GetBoolean();
				_Text = text;
			}
			catch (Exception exception) when (exception is JsonException or InvalidOperationException)
			{
				// Half written.
				return;
			}
		}

		Changed?.Invoke();
	}

	public void Dispose() => _Timer.Dispose();
}
