namespace SharpSticks.App;

/// <summary>
/// Decides which profile runs (library design, section 6c "Who decides"): programs start and stop profiles, a profile
/// whose program is not in front is paused and keeps its process, a profile picked by hand wins until it is stopped
/// or "Automatic" is chosen, and of two that want to run at the same moment the user says once which one goes first.
/// It only decides. <see cref="IProfileRuns"/> does the work, and <see cref="IProgramWatch"/> knows the programs.
/// </summary>
/// <remarks>
/// One profile runs. Others are paused and keep their processes, as long as a program of theirs is running and nobody has
/// stopped them. There is no limit: a paused process does nothing. One that never ran isn't started only to be paused, except
/// when nothing else has a process.
/// </remarks>
/// <param name="read">The profiles as they are now.</param>
/// <param name="runs">Starts, pauses and stops them.</param>
/// <param name="programs">Which programs run and which is in front.</param>
/// <param name="settings">Keeps the orders.</param>
/// <param name="clock">For the moment that focus may be gone before a profile pauses.</param>
internal sealed partial class ProfileAutomation(Func<ImmutableArray<ProfileEntry>> read, IProfileRuns runs, IProgramWatch programs,
	IAppSettings settings, TimeProvider? clock = null) : IProfilePrograms, IProfileStatus, IDisposable
{
	private readonly TimeProvider _Clock = clock ?? TimeProvider.System;
	private readonly Lock _Gate = new();
	private readonly SemaphoreSlim _Turn = new(1, 1);

	/// <summary>For the others that keep something in the same file.</summary>
	public IAppSettings Settings => settings;

	private ImmutableArray<ProfileEntry> _Profiles = [];
	private ImmutableDictionary<string, ProfileRunStatus> _Statuses = ImmutableDictionary.Create<string, ProfileRunStatus>(StringComparer.OrdinalIgnoreCase);
	private ImmutableArray<string> _Asking = [];

	/// <summary>The profile that was started by hand. Null: programs decide.</summary>
	private string? _Manual;

	/// <summary>
	/// The one that was started by hand before that. It runs on while the program of the new one is built, and stays if there is none.
	/// </summary>
	private string? _Replaced;

	/// <summary>Stopped by hand while their program runs. They stay stopped until it has ended, or until "Automatic".</summary>
	private readonly HashSet<string> _Stopped = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// The profile for when no program fits was stopped by hand. It stays so until a program of a profile has run, until "Automatic",
	/// or until it is chosen anew.
	/// </summary>
	private bool _IsFallbackStopped;

	/// <summary>Why a profile didn't start. It isn't tried again before its file has changed.</summary>
	private readonly Dictionary<string, string> _Blocked = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>Those that didn't start because this PC doesn't allow virtual sticks. As soon as it does, they can, with the same file.</summary>
	private readonly HashSet<string> _NeedSticks = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// Why a paused profile doesn't go on: another program has one of its output devices. While its own program is in front, it is
	/// tried again, so that it goes on by itself once the device is free.
	/// </summary>
	private readonly Dictionary<string, Obstacle> _Obstacles = new(StringComparer.OrdinalIgnoreCase);

	/// <param name="Reason">What the process said.</param>
	/// <param name="RetryAt">Null: when its own program is in front, because it was only its editor.</param>
	/// <param name="Tries">How often it was asked for.</param>
	private readonly record struct Obstacle(string Reason, DateTimeOffset? RetryAt, int Tries);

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

	/// <summary>How long a paused profile waits before it asks again for an output device that another program has.</summary>
	public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(3);

	/// <summary>
	/// The longest time that it waits. Without a process of its own, each try starts one, so the time doubles from one to the next.
	/// </summary>
	public TimeSpan LongestRetryDelay { get; init; } = TimeSpan.FromSeconds(30);

	/// <summary>Tells the user something while no window of the app may be visible, such as that a choice is needed.</summary>
	public Action<string>? Say { get; init; }

	/// <summary>Whether this PC allows virtual sticks by now. Only asked after a profile didn't start without them.</summary>
	public Func<bool> CanMakeSticks { get; init; } = static () => true;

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
		runs.StateLost += OnStateLost;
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
		runs.StateLost -= OnStateLost;
		settings.Changed -= OnSettings;
	}

	/// <summary>Whoever shows what runs hears of every start and stop, also of one that changes no decision.</summary>
	private void OnRuns()
	{
		Look();
		Changed?.Invoke();
	}

	private void OnStateLost(ProfileEntry entry, string message) => Say?.Invoke(message);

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
			if (_Manual is null)
			{
				// Programs have decided since then.
				_Replaced = null;
			}

			// Of two picked one after the other, the first may never have run.
			if (_Manual is { } before && StringComparer.OrdinalIgnoreCase.Equals(before, runs.Running?.Id))
			{
				_Replaced = before;
			}

			if (StringComparer.OrdinalIgnoreCase.Equals(_Replaced, profileId))
			{
				_Replaced = null;
			}

			_Manual = profileId;
			_IsFallbackStopped &= !IsFallback(profileId);
			_Stopped.Remove(profileId);
			_Blocked.Remove(profileId);
			_Obstacles.Remove(profileId);
		}

		return RefreshAsync();
	}

	/// <summary>
	/// Stops a profile. Programs decide again afterwards, and a paused one may go on, but the profile that was stopped stays so
	/// until its program has ended once: otherwise it would be back at once.
	/// </summary>
	/// <param name="profileId">Null: the one that runs, or the one that ran last if all are paused.</param>
	public Task StopByHandAsync(string? profileId = null)
	{
		lock (_Gate)
		{
			if ((profileId ?? _Manual ?? runs.Running?.Id ?? runs.Paused.FirstOrDefault()?.Id) is { } stopped)
			{
				_Stopped.Add(stopped);
				_IsFallbackStopped |= IsFallback(stopped);
				if (StringComparer.OrdinalIgnoreCase.Equals(_Replaced, stopped))
				{
					_Replaced = null;
				}

				if (StringComparer.OrdinalIgnoreCase.Equals(_Manual, stopped))
				{
					//TODO: if its program is still being built, the profile that was started by hand before it still runs, and is stopped too.
					// OnFailed lets that one go on.
					_Manual = null;
					_Replaced = null;
				}
			}
		}

		return RefreshAsync();
	}

	/// <summary>Stops every profile, and also those that would start now because their program is running.</summary>
	public Task StopAllByHandAsync()
	{
		lock (_Gate)
		{
			_Stopped.UnionWith(_Profiles.Where(profile => (profile.Activation?.Programs ?? []).Any(programs.IsRunning)).Select(static profile => profile.Id!));
			_IsFallbackStopped = true;
			_Manual = null;
			_Replaced = null;
		}

		return RefreshAsync();
	}

	public void Automatic()
	{
		lock (_Gate)
		{
			_Manual = null;
			_Replaced = null;
			_Stopped.Clear();
			_IsFallbackStopped = false;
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

	public string? WhenNoProgramFits => settings.Read().WhenNoProgramFits;

	public void SetWhenNoProgramFits(string? profileId)
	{
		lock (_Gate)
		{
			_IsFallbackStopped = false;
		}

		settings.Change(document => document with { WhenNoProgramFits = profileId });
	}

	private bool IsFallback(string profileId) => StringComparer.OrdinalIgnoreCase.Equals(WhenNoProgramFits, profileId);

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

	/// <summary>
	/// The profile that tries again by itself, and why it couldn't run the last time. <see cref="StatusOf"/> only says so while its
	/// program is in focus, and not once the user goes from there to the tray. Null as soon as it goes on, is stopped, or another one runs.
	/// </summary>
	internal VainTry? TriedInVain { get; private set; }

	/// <param name="Id">The profile.</param>
	/// <param name="Status">Its status at that time.</param>
	internal sealed record VainTry(string Id, ProfileRunStatus Status);

	public ImmutableArray<string> Asking => _Asking;

	public ImmutableArray<ProfileOrder> Orders => (settings.Read().Order ?? []);

	public ImmutableArray<ListedProgram> Programs()
	{
		var running = programs.Running();
		var named = _Profiles.SelectMany(static profile => profile.Activation?.Programs ?? [])
			.Where(name => !running.Any(program => ProgramNames.AreEqual(program, name)))
			.DistinctBy(ProgramNames.Key, StringComparer.OrdinalIgnoreCase);
		return [..running.Select(static name => new ListedProgram(name, true)), ..named.Select(name => new ListedProgram(name, programs.IsRunning(name)))];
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

	internal void Look() => _ = LookAsync();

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

				if (_NeedSticks.Count > 0 && CanMakeSticks())
				{
					foreach (var id in _NeedSticks)
					{
						_Blocked.Remove(id);
					}

					_NeedSticks.Clear();
				}

				decision = Decide();
			}

			(toSay, var isBuilding) = await ApplyAsync(decision).ConfigureAwait(false);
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

				if (decision is { Run.Id: { } runId, Steering.IsPaused: false } && _Obstacles.TryGetValue(runId, out var obstacle))
				{
					statuses = statuses.SetItem(runId, new() { State = ProfileRunState.Blocked, Program = statuses[runId].Program, Reason = obstacle.Reason, TriesAgain = true });
				}

				if (isBuilding)
				{
					// It isn't there yet, so whatever runs now doesn't make room for it.
					var next = decision.Run!.Id!;
					statuses = statuses.SetItem(next, new() { State = ProfileRunState.Queued, Program = statuses[next].Program });
					if (runs.Running?.Id is { } now && now != next && statuses.TryGetValue(now, out var status))
					{
						statuses = statuses.SetItem(now, new() { State = runs.Steering.IsPaused ? ProfileRunState.Paused : ProfileRunState.Running, Program = status.Program });
					}
				}

				foreach (var profile in _Profiles)
				{
					if (statuses.GetValueOrDefault(profile.Id!) is { State: ProfileRunState.Blocked } blocked)
					{
						// The reason can be another one since, such as a file that can't be built.
						statuses = statuses.SetItem(profile.Id!, runs.ObstacleOf(profile) is { } parts && parts.ToText() == blocked.Reason
							? ProfileSupervisor.InParts(blocked, parts)
							: ProfileSupervisor.ForHeader(blocked with { TakenOutputs = runs.TakenOutputsOf(profile) }));
					}
					else if (statuses.GetValueOrDefault(profile.Id!) is { State: ProfileRunState.Paused } paused)
					{
						var details = runs.DetailsOf(profile);
						statuses = statuses.SetItem(profile.Id!, paused with
						{
							LentTo = details.LentTo, LentOutputs = details.LentOutputs, StartsOver = details.StartsOver, Mode = details.Mode,
						});
					}
				}

				if (decision is { Run: { Id: { } pausing } run, Steering.IsPaused: false } && runs.IsPausedByButton && run.IsSameAs(runs.Running) && statuses[pausing] is { State: ProfileRunState.Running } runsNow)
				{
					statuses = statuses.SetItem(pausing, runsNow with { IsPausedByButton = true });
				}

				if (decision.Run?.Id is { } tried && statuses[tried] is { TriesAgain: true } why)
				{
					TriedInVain = new(tried, why);
				}
				else if (TriedInVain is { } last && (decision is { Run: not null, Steering.IsPaused: false } || !_Obstacles.ContainsKey(last.Id)
					|| statuses.GetValueOrDefault(last.Id) is not { State: ProfileRunState.Paused, Behind: null }))
				{
					TriedInVain = null;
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

	/// <returns>What the user is told, or null. And whether the profile that is to run has no program yet: then this is asked again.</returns>
	private async Task<(string? ToSay, bool IsBuilding)> ApplyAsync(Decision decision)
	{
		// First, so that nobody has to be asked for something that is free by then.
		foreach (var paused in runs.Paused.Where(paused => !IsKept(paused) && !paused.IsSameAs(decision.Run)))
		{
			await runs.StopAsync(paused).ConfigureAwait(false);
		}

		var running = runs.Running;
		if (decision.Run is not { } run || decision.Waits)
		{
			await LeaveAsync().ConfigureAwait(false);
			return default;
		}

		if (running?.Path == run.Path)
		{
			if (runs.Steering != decision.Steering)
			{
				runs.Steer(decision.Steering);
			}

			return default;
		}

		if (!runs.IsReady(run))
		{
			// Not awaited: until it is ready, the others can be paused and stopped. One whose program is in front runs on.
			if (running?.Id is not { } left || !(decision.InFront.Contains(left) || StringComparer.OrdinalIgnoreCase.Equals(_Replaced, left)))
			{
				await LeaveAsync().ConfigureAwait(false);
			}

			return (null, true);
		}

		lock (_Gate)
		{
			// Its build may have failed since this was decided, and the user has been told.
			if (_IsDisposed || _Blocked.ContainsKey(run.Id!))
			{
				return default;
			}
		}

		string? reason = null;
		if (running is null || IsKept(running))
		{
			reason = await runs.PauseAndSwitchToAsync(run, decision.Steering).ConfigureAwait(false);
		}
		else
		{
			reason = await runs.SwitchToAsync(run, decision.Steering).ConfigureAwait(false);
		}

		lock (_Gate)
		{
			if (!StringComparer.OrdinalIgnoreCase.Equals(_Replaced, runs.Running?.Id))
			{
				_Replaced = null;
			}
		}

		return (NoteObstacle(run, decision, reason), false);

		// Nothing takes the place of the one that runs.
		async Task LeaveAsync()
		{
			if (running is null)
			{
				return;
			}

			if (!IsKept(running))
			{
				await runs.StopAsync().ConfigureAwait(false);
			}
			else if (!runs.Steering.IsPaused)
			{
				runs.Steer(new(IsPaused: true, HoldsInputBack: false));
			}
		}

		bool IsKept(ProfileEntry entry) => entry.Id is { } id && decision.Kept.Contains(id);
	}

	/// <summary>A paused profile went on, or it can't.</summary>
	/// <returns>What the user is told, the first time.</returns>
	private string? NoteObstacle(ProfileEntry run, Decision decision, string? reason)
	{
		var id = run.Id!;
		lock (_Gate)
		{
			if (reason is null)
			{
				_Obstacles.Remove(id);
				return null;
			}

			var isNew = !_Obstacles.TryGetValue(id, out var before);
			var delay = runs.HasProcess(run) ? RetryDelay : RetryDelay * Math.Min(1 << Math.Min(before.Tries, 10), LongestRetryDelay / RetryDelay);
			_Obstacles[id] = new(reason, decision.Steering.HoldsInputBack ? null : _Clock.GetUtcNow() + delay, before.Tries + 1);
			if (StringComparer.OrdinalIgnoreCase.Equals(_Manual, id))
			{
				// As for one that doesn't start. It goes on when its program is in front.
				_Manual = null;
			}

			Look();
			return !isNew ? null
				: runs.TakenOutputsOf(run) is { } taken ? $"“{run.Name}” can’t run: another program uses {taken}." : $"“{run.Name}” can’t start: {reason}";
		}
	}

	private void OnFailed(ProfileEntry entry, string message)
	{
		lock (_Gate)
		{
			if (entry.Id is { } id)
			{
				_Blocked[id] = message;
				// If they are allowed, it failed for another reason, and would fail again at once.
				if (runs.ObstacleOf(entry) is { NeedsSetup: true } && !CanMakeSticks())
				{
					_NeedSticks.Add(id);
				}
				else
				{
					_NeedSticks.Remove(id);
				}

				if (StringComparer.OrdinalIgnoreCase.Equals(_Manual, id))
				{
					// If nothing was stopped for it, the one before it is still the one that the user has picked.
					_Manual = StringComparer.OrdinalIgnoreCase.Equals(_Replaced, runs.Running?.Id) ? _Replaced : null;
					_Replaced = null;
				}
			}
		}

		Look();
	}

	private sealed record Decision
	{
		public required ProfileEntry? Run { get; init; }
		public RunSteering Steering { get; init; }

		/// <summary>It would run, but can't have its output devices right now, and it isn't time to ask again.</summary>
		public bool Waits { get; init; }

		/// <summary>The ids of those that would run now, if there were no other one.</summary>
		public required ImmutableHashSet<string> InFront { get; init; }

		/// <summary>The ids of those that may be paused. Every other one is stopped when it doesn't run.</summary>
		public required ImmutableHashSet<string> Kept { get; init; }

		public required ImmutableDictionary<string, ProfileRunStatus> Statuses { get; init; }
		public ImmutableArray<string> Asking { get; init; } = [];
	}

	/// <param name="RunsFor">The program of the profile that runs, the one in front if there is one. Null for the one that runs because no program fits.</param>
	/// <param name="IsInFront">It would run now: its program is in front, or it doesn't pause, or its editor is in front.</param>
	/// <param name="IsEditorOnly">Only its editor is in front.</param>
	private sealed record Candidate(ProfileEntry Entry, string? RunsFor, bool IsInFront, bool IsEditorOnly)
	{
		public string Id => Entry.Id!;
	}

	/// <summary>Under the gate.</summary>
	private Decision Decide()
	{
		var statuses = ImmutableDictionary.CreateBuilder<string, ProfileRunStatus>(StringComparer.OrdinalIgnoreCase);
		var current = runs.Running;
		var chosen = settings.Read();
		var candidates = Candidates(statuses, chosen.WhenNoProgramFits);
		if (candidates.Count > 0)
		{
			_IsFallbackStopped = false;
		}
		else if (Fallback(chosen.WhenNoProgramFits) is { } fallback)
		{
			if (_IsFallbackStopped)
			{
				statuses[fallback.Id!] = ProfileRunStatus.Stopped;
			}
			else
			{
				candidates.Add(new(fallback, null, IsInFront: true, IsEditorOnly: false));
			}
		}

		var kept = candidates.Select(static candidate => candidate.Id).ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
		var allInFront = candidates.Where(static candidate => candidate.IsInFront).Select(static candidate => candidate.Id).ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
		if (_Manual is { } manualId)
		{
			if (_Profiles.FirstOrDefault(profile => StringComparer.OrdinalIgnoreCase.Equals(profile.Id, manualId)) is { } manual)
			{
				_PauseAt = null;
				foreach (var candidate in candidates)
				{
					statuses[candidate.Id] = new() { State = StateBehind(candidate.Entry), Program = candidate.RunsFor, Behind = manual.Id, IsBehindManual = true };
				}

				statuses[manual.Id!] = new() { State = ProfileRunState.Running };
				return new() { Run = manual, Kept = kept, InFront = allInFront, Statuses = statuses.ToImmutable() };
			}

			// It is gone.
			_Manual = null;
		}

		var inFront = candidates.Where(static candidate => candidate.IsInFront).ToList();
		var key = string.Join('\n', inFront.Select(static candidate => candidate.Id));
		if (key != _OnceFor)
		{
			_Once = [];
			_OnceFor = string.Empty;
		}

		var orders = (chosen.Order ?? []).AddRange(_Once);
		var winner = Winner(inFront, orders);
		ImmutableArray<string> asking = winner is null && inFront.Count > 1 ? [..inFront.Select(static candidate => candidate.Id)] : [];

		// Until there is an answer, a profile that is already running continues.
		winner ??= inFront.FirstOrDefault(candidate => candidate.Entry.IsSameAs(current) && !runs.Steering.IsPaused);
		var steering = new RunSteering(false, winner?.IsEditorOnly == true);
		var run = winner;
		var waits = false;
		foreach (var id in _Obstacles.Keys.Where(id => !StringComparer.OrdinalIgnoreCase.Equals(id, run?.Id)).ToList())
		{
			// Asked again at once when it is in front again, but the user has been told already.
			_Obstacles[id] = _Obstacles[id] with { RetryAt = DateTimeOffset.MinValue };
		}

		if (run is not null)
		{
			_PauseAt = null;
			if (_Obstacles.TryGetValue(run.Id, out var obstacle))
			{
				var time = _Clock.GetUtcNow();
				waits = obstacle.RetryAt is { } at ? time < at : run.IsEditorOnly;
				if (waits && obstacle.RetryAt is { } later)
				{
					LookAt(later - time);
				}
			}
		}
		else if (asking.IsEmpty)
		{
			// Nothing is in front. If none has a process yet, one gets it, so that it goes on at once. One that can't have its outputs is
			// asked again when it is in front: until then nobody waits for it, and nothing would say when to try.
			var waiting = candidates.Where(candidate => !candidate.IsInFront && !_Obstacles.ContainsKey(candidate.Id)).ToList();
			run = waiting.FirstOrDefault(candidate => candidate.Entry.IsSameAs(current))
			      ?? (runs.Paused.Any(paused => candidates.Any(candidate => candidate.Entry.IsSameAs(paused))) ? null : Winner(waiting, orders));
			steering = new(true, false);
			if (run is not null && run.Entry.IsSameAs(current) && !runs.Steering.IsPaused)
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
				: candidate.IsInFront ? new() { State = run is null ? ProfileRunState.Queued : StateBehind(candidate.Entry), Program = candidate.RunsFor, Behind = run?.Id }
				: new() { State = ProfileRunState.Paused, Program = candidate.RunsFor };
		}

		return new() { Run = run?.Entry, Steering = steering, Waits = waits, Kept = kept, InFront = allInFront, Statuses = statuses.ToImmutable(), Asking = asking };

		// One with a process pauses for the one that runs. Another one hasn't started.
		ProfileRunState StateBehind(ProfileEntry entry) =>
			entry.IsSameAs(current) || runs.Paused.Any(entry.IsSameAs) ? ProfileRunState.Paused : ProfileRunState.Queued;
	}

	/// <summary>The profile for when no program fits. Null if there is none, if it is gone, or if it can't run as it is. Under the gate.</summary>
	private ProfileEntry? Fallback(string? id) => id is { } wanted && !_Blocked.ContainsKey(wanted)
		? _Profiles.FirstOrDefault(profile => StringComparer.OrdinalIgnoreCase.Equals(profile.Id, wanted))
		: null;

	/// <summary>The profiles that may run or be paused, because a program of theirs is running. Under the gate.</summary>
	/// <param name="statuses">Gets those of all others.</param>
	/// <param name="fallbackId">The one that runs while there are none.</param>
	private List<Candidate> Candidates(ImmutableDictionary<string, ProfileRunStatus>.Builder statuses, string? fallbackId)
	{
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
				if (!StringComparer.OrdinalIgnoreCase.Equals(fallbackId, id))
				{
					_Obstacles.Remove(id);
				}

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

		return candidates;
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
	public void Stop(string profileId) => _ = automation.StopByHandAsync(profileId);
}
