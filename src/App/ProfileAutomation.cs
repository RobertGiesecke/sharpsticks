namespace SharpSticks.App;

/// <summary>
/// Decides which profile runs (library design, section 6c "Who decides"): programs start and stop profiles, a profile
/// whose program is not in front is paused and keeps its process, a profile picked by hand wins until it is stopped
/// or "Automatic" is chosen, and of two that want to run at the same moment the user says once which one goes first.
/// It only decides. <see cref="IProfileRuns"/> does the work, and <see cref="IProgramWatch"/> knows the programs.
/// </summary>
/// <remarks>
/// Only one profile has a process. One that is paused loses it when another profile runs, and with it its mode.
/// //TODO: keep several paused processes, with outputs that are released and claimed again (library design, "Profiles
/// in separate processes"). What a game reads from a released vJoy slot has to be tried with a real game first.
/// </remarks>
/// <param name="read">The profiles as they are now.</param>
/// <param name="runs">Starts, pauses and stops them.</param>
/// <param name="programs">Which programs run and which is in front.</param>
/// <param name="settings">Keeps the orders.</param>
/// <param name="clock">For the moment that focus may be gone before a profile pauses.</param>
internal sealed class ProfileAutomation(Func<ImmutableArray<ProfileEntry>> read, IProfileRuns runs, IProgramWatch programs,
	IAppSettings settings, TimeProvider? clock = null) : IProfilePrograms, IProfileStatus, IDisposable
{
	private readonly TimeProvider _Clock = clock ?? TimeProvider.System;
	private readonly Lock _Gate = new();
	private readonly SemaphoreSlim _Turn = new(1, 1);

	private ImmutableArray<ProfileEntry> _Profiles = [];
	private ImmutableDictionary<string, ProfileRunStatus> _Statuses = ImmutableDictionary.Create<string, ProfileRunStatus>(StringComparer.OrdinalIgnoreCase);
	private ImmutableArray<string> _Asking = [];

	/// <summary>The profile that was started by hand. Null: programs decide.</summary>
	private string? _Manual;

	/// <summary>Stopped by hand while their program runs. They stay stopped until it has ended, or until "Automatic".</summary>
	private readonly HashSet<string> _Stopped = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>Why a profile didn't start. It isn't tried again before its file has changed.</summary>
	private readonly Dictionary<string, string> _Blocked = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>The profile that each editor in front shows.</summary>
	private readonly Dictionary<object, string> _Editors = [];

	/// <summary>Orders that were given for this time only, and the profiles that wanted to run then.</summary>
	private ImmutableArray<ProfileOrder> _Once = [];

	private string _OnceFor = string.Empty;

	/// <summary>When the running profile pauses, unless its program is back in front before.</summary>
	private DateTimeOffset? _PauseAt;

	private ITimer? _PauseTimer;
	private string _Asked = string.Empty;
	private bool _IsStarted;
	private bool _IsDisposed;

	/// <summary>Focus often leaves for a moment, for example when a notification opens. Going on doesn't wait.</summary>
	public TimeSpan PauseDelay { get; init; } = TimeSpan.FromMilliseconds(200);

	/// <summary>Tells the user something while no window of the app may be visible, such as that a choice is needed.</summary>
	public Action<string>? Say { get; init; }

	/// <summary>Whether the user can say in the editor which profile goes first. Otherwise they pick one in the menu each time.</summary>
	public bool HasEditor { get; init; } = true;

	/// <summary>A status, <see cref="Asking"/>, <see cref="Orders"/> or <see cref="IsAutomatic"/> has changed. Raised on any thread.</summary>
	public event Action? Changed;

	/// <summary>Begins to follow the programs. Until then nothing starts by itself.</summary>
	public void Start()
	{
		lock (_Gate)
		{
			if (_IsStarted)
			{
				return;
			}

			_IsStarted = true;
		}

		programs.Changed += Look;
		runs.Changed += OnRuns;
		runs.Failed += OnFailed;
		settings.Changed += OnSettings;
		Refresh();
	}

	public void Dispose()
	{
		lock (_Gate)
		{
			_IsDisposed = true;
			_PauseTimer?.Dispose();
		}

		programs.Changed -= Look;
		runs.Changed -= OnRuns;
		runs.Failed -= OnFailed;
		settings.Changed -= OnSettings;
	}

	/// <summary>Whoever shows what runs hears of every start and stop, also of one that changes no decision.</summary>
	private void OnRuns()
	{
		Look();
		Changed?.Invoke();
	}

	private void OnSettings()
	{
		Look();
		Changed?.Invoke();
	}

	// ---- What the user does ----------------------------------------------------------------------

	/// <summary>Starts a profile by hand. It runs until it is stopped, another one is picked, or <see cref="Automatic"/>.</summary>
	public Task RunByHandAsync(string profileId)
	{
		lock (_Gate)
		{
			_Manual = profileId;
			_Stopped.Remove(profileId);
			_Blocked.Remove(profileId);
		}

		return RefreshAsync();
	}

	/// <summary>
	/// Stops what runs. Programs decide again afterwards, but the profile that was stopped stays so until its program
	/// has ended once: otherwise it would be back at once.
	/// </summary>
	public Task StopByHandAsync()
	{
		lock (_Gate)
		{
			if ((_Manual ?? runs.Running?.Id) is { } stopped)
			{
				_Stopped.Add(stopped);
			}

			_Manual = null;
		}

		return RefreshAsync();
	}

	public void Automatic()
	{
		lock (_Gate)
		{
			_Manual = null;
			_Stopped.Clear();
		}

		Look();
	}

	/// <summary>The profile's file has changed: it may run now, and it may name other programs.</summary>
	public void FileChanged(string? profileId)
	{
		lock (_Gate)
		{
			if (profileId is null)
			{
				_Blocked.Clear();
			}
			else
			{
				_Blocked.Remove(profileId);
			}
		}

		Refresh();
	}

	public void EditorFocus(object editor, string? profileId)
	{
		lock (_Gate)
		{
			if (profileId is null ? !_Editors.Remove(editor) : _Editors.TryGetValue(editor, out var old) && old == profileId)
			{
				return;
			}

			if (profileId is not null)
			{
				_Editors[editor] = profileId;
			}
		}

		Look();
	}

	public void SetOrder(string first, string second, bool remember)
	{
		if (StringComparer.OrdinalIgnoreCase.Equals(first, second))
		{
			return;
		}

		var order = new ProfileOrder { First = first, Second = second };
		if (remember)
		{
			settings.Change(document => document with { Order = [..(document.Order ?? []).Where(old => !old.IsFor(first, second)), order] });
		}
		else
		{
			lock (_Gate)
			{
				_Once = [.._Once.Where(old => !old.IsFor(first, second)), order];
				_OnceFor = string.Join('\n', _Asking);
			}

			Look();
		}
	}

	public void ForgetOrder(string one, string other)
	{
		lock (_Gate)
		{
			_Once = [.._Once.Where(old => !old.IsFor(one, other))];
		}

		settings.Change(document => document with { Order = [..(document.Order ?? []).Where(old => !old.IsFor(one, other))] });
		Look();
	}

	// ---- What the editor and the tray show ------------------------------------------------------

	public bool FocusKnown => programs.FocusKnown;

	public bool IsAutomatic
	{
		get
		{
			lock (_Gate)
			{
				return _Manual is null;
			}
		}
	}

	public ProfileRunStatus StatusOf(string profileId) => _Statuses.GetValueOrDefault(profileId, ProfileRunStatus.Stopped);

	public ImmutableArray<string> Asking => _Asking;

	public ImmutableArray<ProfileOrder> Orders => (settings.Read().Order ?? []);

	public ImmutableArray<ListedProgram> Programs()
	{
		var running = programs.Running();
		var named = _Profiles.SelectMany(static profile => profile.Activation?.Programs ?? [])
			.Where(name => !running.Any(program => ProgramNames.AreEqual(program, name)))
			.DistinctBy(ProgramNames.Key, StringComparer.OrdinalIgnoreCase);
		return [..running.Select(static name => new ListedProgram(name, true)), ..named.Select(static name => new ListedProgram(name, false))];
	}

	// ---- Deciding ------------------------------------------------------------------------------

	/// <summary>Reads the profiles again, and follows the programs they name.</summary>
	public void Refresh() => _ = RefreshAsync();

	private Task RefreshAsync()
	{
		ImmutableArray<ProfileEntry> profiles;
		try
		{
			profiles = [..read().Where(static profile => profile is { IsReadable: true, Id: not null, HasTwin: false })];
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// The folder can't be read right now. What is known stays.
			return LookAsync();
		}

		lock (_Gate)
		{
			_Profiles = profiles;
		}

		programs.Watch([..profiles.SelectMany(static profile => profile.Activation?.Programs ?? [])]);
		return LookAsync();
	}

	private void Look() => _ = LookAsync();

	/// <summary>Decides anew and makes it so. One at a time: starting a profile takes a moment.</summary>
	internal async Task LookAsync()
	{
		await _Turn.WaitAsync().ConfigureAwait(false);
		var hasChanged = false;
		string? toSay = null;
		try
		{
			Decision decision;
			lock (_Gate)
			{
				if (_IsDisposed || !_IsStarted)
				{
					return;
				}

				decision = Decide();
			}

			await ApplyAsync(decision).ConfigureAwait(false);
			lock (_Gate)
			{
				// What it has become, not what was wanted: a profile that didn't start is blocked by now.
				var statuses = decision.Statuses;
				foreach (var (id, reason) in _Blocked)
				{
					if (statuses.ContainsKey(id))
					{
						statuses = statuses.SetItem(id, new() { State = ProfileRunState.Blocked, Reason = reason });
					}
				}

				hasChanged = !statuses.SequenceEqual(_Statuses) || !decision.Asking.SequenceEqual(_Asking);
				_Statuses = statuses;
				_Asking = decision.Asking;
				var asked = decision.Run is null ? string.Join('\n', decision.Asking) : string.Empty;
				if (asked.Length > 0 && asked != _Asked)
				{
					var names = decision.Asking.Select(id => _Profiles.FirstOrDefault(profile => StringComparer.OrdinalIgnoreCase.Equals(profile.Id, id))?.Name ?? id);
					toSay = $"{string.Join(" and ", names)} want to run now. {(HasEditor ? "Open the SharpSticks editor and choose which one goes first." : "Pick one in the menu of SharpSticks.")}";
				}

				_Asked = asked;
			}
		}
		finally
		{
			_Turn.Release();
		}

		if (toSay is not null)
		{
			Say?.Invoke(toSay);
		}

		if (hasChanged)
		{
			Changed?.Invoke();
		}
	}

	private async Task ApplyAsync(Decision decision)
	{
		var running = runs.Running;
		if (decision.Run is not { } run)
		{
			if (running is not null)
			{
				await runs.StopAsync().ConfigureAwait(false);
			}
		}
		else if (running?.Path != run.Path)
		{
			await runs.SwitchToAsync(run, decision.Steering).ConfigureAwait(false);
		}
		else if (runs.Steering != decision.Steering)
		{
			runs.Steer(decision.Steering);
		}
	}

	private void OnFailed(ProfileEntry entry, string message)
	{
		lock (_Gate)
		{
			if (entry.Id is { } id)
			{
				_Blocked[id] = message;
				if (StringComparer.OrdinalIgnoreCase.Equals(_Manual, id))
				{
					_Manual = null;
				}
			}
		}

		Look();
	}

	private sealed record Decision(ProfileEntry? Run, RunSteering Steering, ImmutableDictionary<string, ProfileRunStatus> Statuses,
		ImmutableArray<string> Asking);

	/// <param name="RunsFor">The program of the profile that runs, the one in front if there is one.</param>
	/// <param name="IsInFront">It would run now: its program is in front, or it doesn't pause, or its editor is in front.</param>
	/// <param name="IsEditorOnly">Only its editor is in front.</param>
	private sealed record Candidate(ProfileEntry Entry, string RunsFor, bool IsInFront, bool IsEditorOnly)
	{
		public string Id => Entry.Id!;
	}

	/// <summary>Under the gate.</summary>
	private Decision Decide()
	{
		var statuses = ImmutableDictionary.CreateBuilder<string, ProfileRunStatus>(StringComparer.OrdinalIgnoreCase);
		var current = runs.Running;
		if (_Manual is { } manualId)
		{
			if (_Profiles.FirstOrDefault(profile => StringComparer.OrdinalIgnoreCase.Equals(profile.Id, manualId)) is { } manual)
			{
				_PauseAt = null;
				foreach (var profile in _Profiles)
				{
					var program = (profile.Activation?.Programs ?? []).FirstOrDefault(programs.IsRunning);
					statuses[profile.Id!] = profile == manual ? new() { State = ProfileRunState.Running }
						: profile.Activation is not { HasPrograms: true } activation ? ProfileRunStatus.Stopped
						: program is not null ? new() { State = ProfileRunState.Queued, Program = program, Behind = manual.Id }
						: new() { State = ProfileRunState.Waiting, Program = activation.Programs!.Value[0] };
				}

				return new(manual, default, statuses.ToImmutable(), []);
			}

			// It is gone.
			_Manual = null;
		}

		var candidates = new List<Candidate>();
		var focusKnown = programs.FocusKnown;
		foreach (var profile in _Profiles)
		{
			var id = profile.Id!;
			if (profile.Activation is not { HasPrograms: true } activation)
			{
				statuses[id] = ProfileRunStatus.Stopped;
				continue;
			}

			var names = activation.Programs!.Value;
			if (names.FirstOrDefault(programs.IsRunning) is not { } up)
			{
				_Stopped.Remove(id);
				statuses[id] = new() { State = ProfileRunState.Waiting, Program = names[0] };
				continue;
			}

			if (_Stopped.Contains(id))
			{
				statuses[id] = ProfileRunStatus.Stopped with { Program = up };
				continue;
			}

			if (_Blocked.TryGetValue(id, out var reason))
			{
				statuses[id] = new() { State = ProfileRunState.Blocked, Program = up, Reason = reason };
				continue;
			}

			var focused = names.FirstOrDefault(programs.IsFocused);
			var byProgram = !activation.Pauses || !focusKnown || focused is not null;
			var byEditor = !byProgram && activation.RunWhileEditorFocused != false && _Editors.ContainsValue(id);
			candidates.Add(new(profile, focused ?? up, byProgram || byEditor, byEditor));
		}

		var inFront = candidates.Where(static candidate => candidate.IsInFront).ToList();
		var key = string.Join('\n', inFront.Select(static candidate => candidate.Id));
		if (key != _OnceFor)
		{
			_Once = [];
			_OnceFor = string.Empty;
		}

		var orders = (settings.Read().Order ?? []).AddRange(_Once);
		var winner = Winner(inFront, orders);
		ImmutableArray<string> asking = winner is null && inFront.Count > 1 ? [..inFront.Select(static candidate => candidate.Id)] : [];

		// Until there is an answer, a profile that is already running continues.
		winner ??= inFront.FirstOrDefault(candidate => candidate.Entry.Path == current?.Path && !runs.Steering.IsPaused);
		var steering = new RunSteering(false, winner?.IsEditorOnly == true);
		var run = winner;
		if (run is null && asking.IsEmpty)
		{
			// Nothing is in front. One of them keeps its process, so that it goes on at once and in the mode it was in.
			var waiting = candidates.Where(static candidate => !candidate.IsInFront).ToList();
			run = waiting.FirstOrDefault(candidate => candidate.Entry.Path == current?.Path) ?? Winner(waiting, orders);
			steering = new(true, false);
			if (run is not null && run.Entry.Path == current?.Path && !runs.Steering.IsPaused)
			{
				var now = _Clock.GetUtcNow();
				_PauseAt ??= now + PauseDelay;
				if (now < _PauseAt)
				{
					steering = runs.Steering;
					LookAt(_PauseAt.Value - now);
				}
			}
			else
			{
				_PauseAt = null;
			}
		}
		else
		{
			_PauseAt = null;
		}

		foreach (var candidate in candidates)
		{
			statuses[candidate.Id] = candidate == run
				? new()
				{
					State = steering.IsPaused ? ProfileRunState.Paused : ProfileRunState.Running, Program = candidate.RunsFor,
					IsEditorOnly = steering.HoldsInputBack,
				}
				: candidate.IsInFront ? new() { State = ProfileRunState.Queued, Program = candidate.RunsFor, Behind = run?.Id }
				: new() { State = ProfileRunState.Paused, Program = candidate.RunsFor };
		}

		return new(run?.Entry, steering, statuses.ToImmutable(), asking);
	}

	/// <summary>The one that goes before each of the others. Null if there is none: no order yet, or the orders form a circle.</summary>
	private static Candidate? Winner(List<Candidate> candidates, ImmutableArray<ProfileOrder> orders) => candidates.Count switch
	{
		0 => null,
		1 => candidates[0],
		_ => candidates.FirstOrDefault(first => candidates.All(other => other == first
			|| orders.Any(order => StringComparer.OrdinalIgnoreCase.Equals(order.First, first.Id) && StringComparer.OrdinalIgnoreCase.Equals(order.Second, other.Id)))),
	};

	/// <summary>Under the gate.</summary>
	private void LookAt(TimeSpan later)
	{
		_PauseTimer?.Dispose();
		_PauseTimer = _Clock.CreateTimer(_ => Look(), null, later, Timeout.InfiniteTimeSpan);
	}
}

/// <summary>Starting and stopping from the editor, which goes through <see cref="ProfileAutomation"/>: a start by hand wins over programs.</summary>
/// <param name="automation">Decides what runs.</param>
/// <param name="restartIfRunning">An Apply: the profile starts again with its new content, if it is the one that runs.</param>
internal sealed class AutomationControl(ProfileAutomation automation, Func<string, bool> restartIfRunning) : IProfileControl
{
	public bool RestartIfRunning(string profileId) => restartIfRunning(profileId);
	public void Run(string profileId) => _ = automation.RunByHandAsync(profileId);
	public void Stop() => _ = automation.StopByHandAsync();
}
