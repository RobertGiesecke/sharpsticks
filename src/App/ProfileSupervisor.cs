using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text;
using SharpSticks.InputSynthesis;
// Also global usings of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Runs one profile at a time, each in its own process: a crash or hang in a profile doesn't take the
/// tray with it, and the process-wide device registries start empty. Others may be paused meanwhile and keep their
/// processes, see <see cref="PauseAndSwitchToAsync"/>. Next to them, more processes may watch
/// profiles that don't run, see <see cref="ProfileWatcher"/>. Those are never <see cref="Current"/>.
/// </summary>
/// <remarks>
/// The states of a process, and what may happen in each. Every step to another one happens under the gate, except where a process ends by
/// itself. Whoever waited without the gate (for a build, or for the driver) looks again under it whether that is still wanted.
/// <list type="bullet">
/// <item>Starting: it is <see cref="Current"/>, or the successor of the one that is. It opens its devices and has nothing pressed. It
/// hears how it is steered. Then it runs, or it ends: by itself, or after <see cref="StartTimeout"/>.</item>
/// <item>Running: only <see cref="Current"/>, and only while no other process may send. It has all of its output devices, and writes them.
/// It can be paused, make room, be replaced by its successor, or be stopped.</item>
/// <item>Paused: it is <see cref="Current"/> and has everything, or it is kept for later and has what no other one needs (see
/// <see cref="RunningProfile.Held"/>). It sends nothing. It goes on only once it has all of its output devices.</item>
/// <item>Released: its successor is starting. It has no output device, but the buttons are as it left them, so they count as left down
/// until one of the two runs. It ends when the successor runs, and otherwise takes everything back and goes on.</item>
/// <item>Ending: it was told to stop, or its time was up and it is to be killed. It gets nothing more, and nobody waits longer for it than
/// <see cref="StopTimeout"/> and <see cref="KillTimeout"/>.</item>
/// <item>Closed: it says that it has closed everything (stopped, failed, or an output device was taken). It has nothing anymore, however
/// long its end takes.</item>
/// <item>Stuck, killed: the system has taken the order, but the process stays. None of its code runs, so it presses nothing. Only the
/// driver knows whether its output devices are free, and is asked before somebody needs them.</item>
/// <item>Stuck, not killed: the system has refused. What it has and may press counts as taken until it is gone.</item>
/// <item>Gone: a button may still be down on what it hadn't closed, until that is released or a profile runs that has it.</item>
/// </list>
/// </remarks>
/// <param name="launch">Starts a process.</param>
/// <param name="synthesizer">Releases keys that a killed profile may have left down. Null if the system does that.</param>
/// <param name="hosts">Gives the program for a profile with custom code. Without it, such a profile can't run.</param>
internal sealed partial class ProfileSupervisor(Func<RunnerCommand, IRunnerProcess> launch, IInputSynthesizer? synthesizer, IProfileHosts? hosts = null)
	: IAsyncDisposable, IProfileStatus, IProfileRuns, IRunningDevices
{
	/// <summary>What the profile that runs says about its devices: its id and a message for the editor.</summary>
	public event Action<string, string>? Reported;

	/// <summary>A line that the process of a profile has written to its error output. Raised on any thread.</summary>
	public event Action<ProfileEntry, string>? Wrote;

	/// <summary>A step of the profile that runs wants it to end: its id, and that of the profile to run in its place, or null.</summary>
	public event Action<string, string?>? EndWanted;

	public bool IsRunning(string profileId) => FindProcess(profileId) is { Started.IsCompletedSuccessfully: true, Ended.IsCompleted: false };

	public void Assign(string profileId, string alias, Guid instanceGuid) => FindProcess(profileId)?.Assign(alias, instanceGuid);

	/// <summary>Opening devices takes a moment. After this, the profile is considered stuck.</summary>
	internal TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(15);

	internal TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(3);

	/// <summary>How long a running profile may take to give its outputs to the process that replaces it. It does that between two frames.</summary>
	private static readonly TimeSpan _ReleaseTimeout = TimeSpan.FromSeconds(2);

	/// <summary>Shorter, because a watcher holds nothing down that it would have to release.</summary>
	private static readonly TimeSpan _WatchStopTimeout = TimeSpan.FromSeconds(1);

	/// <summary>
	/// How long a process may take to be gone after it was killed. One that hangs in a driver stays, whatever is done to it. Nothing
	/// waits for it any longer then, see <see cref="GiveUp"/>.
	/// </summary>
	internal TimeSpan KillTimeout { get; init; } = TimeSpan.FromSeconds(3);

	private readonly SemaphoreSlim _Gate = new(1, 1);
	private volatile RunningProfile? _Current;
	private TelemetryHub? _Telemetry;
	private ProfileWatcher? _Watcher;

	/// <summary>Counts the starts and stops that were asked for.</summary>
	private int _LastRequest;

	/// <summary>The profiles that an editor watches as soon as their program is built.</summary>
	private readonly HashSet<string> _WaitingForHost = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>The profile that is running or starting.</summary>
	public ProfileEntry? Current => _Current?.Entry;

	private volatile ProfileEntry? _Next;

	/// <summary>
	/// As <see cref="Current"/>, but also the one that is about to start while the old process ends. For the editor, a profile
	/// that starts again with an Apply has never stopped.
	/// </summary>
	public ProfileEntry? Running => _Current?.Entry ?? _Next;

	private readonly ConcurrentDictionary<string, int> _Starts = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>How often a process was started for the profile with this path. One that is applied may be started again.</summary>
	public int StartsOf(string path) => _Starts.GetValueOrDefault(path);

	private void NoteStart(ProfileEntry entry) => _Starts.AddOrUpdate(entry.Path, 1, static (_, count) => count + 1);

	/// <summary><see cref="Current"/> or <see cref="Running"/> has changed. Raised on any thread.</summary>
	public event Action? Changed;

	/// <summary>A profile didn't start or ended by itself. Raised on any thread.</summary>
	public event Action<ProfileEntry, string>? Failed;

	/// <summary>A new state of a profile can't run. If the profile runs or is paused, it goes on as it was. Raised on any thread.</summary>
	public event Action<ProfileEntry, string>? ApplyFailed;

	/// <summary>
	/// Gives the editors live values: of the profile that runs, and of those that they show and that don't.
	/// Called once, before a profile is started.
	/// </summary>
	/// <param name="telemetry">Gets the values.</param>
	/// <param name="find">The file of a profile or of one of its branches, by <see cref="WatchKey"/>.</param>
	public void ReportTo(TelemetryHub telemetry, Func<string, ProfileEntry?> find)
	{
		_Telemetry = telemetry;
		_Watcher = new(telemetry, key => find(key) is { } entry ? StartWatcher(key, entry, () => find(key)) : WatchObstacleKind.Missing) { Linger = WatchLinger };
		if (hosts is not null)
		{
			hosts.Changed += WatchBuilt;
		}
	}

	private void WatchBuilt(CustomBuildReport report)
	{
		if (report.State.Status != CustomBuildStatus.Ok)
		{
			return;
		}

		lock (_WaitingForHost)
		{
			// A watcher that runs goes on: saving code changes nothing before an Apply.
			if (_WaitingForHost.RemoveWhere(key => string.Equals(WatchKey.Split(key).ProfileId, report.ProfileId, StringComparison.OrdinalIgnoreCase)) == 0)
			{
				return;
			}
		}

		RestartWatcher(report.ProfileId);
	}

	/// <summary>See <see cref="ProfileWatcher.Linger"/>.</summary>
	internal TimeSpan WatchLinger { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>
	/// Stops the running profile and starts another one. A profile with errors is refused before
	/// the running one is touched. The same goes for one whose custom code can't be built. For the one that runs, this is
	/// <see cref="ApplyAsync"/>.
	/// </summary>
	public async Task SwitchToAsync(ProfileEntry entry)
	{
		if (_Current is { StopRequested: false } current && current.Entry.IsSameAs(entry))
		{
			await ApplyAsync(entry).ConfigureAwait(false);
		}
		else if (await SwitchToAsync(entry, default).ConfigureAwait(false) is { } obstacle)
		{
			Fail(entry, obstacle, isAboutOutputs: true);
		}
	}

	/// <summary>How the running profile was told to run last. Nothing special if none runs.</summary>
	public RunSteering Steering => _Current?.Steering ?? default;

	public bool IsPausedByButton => _Current?.IsPausedByButton == true;

	/// <summary>Pauses the running profile or lets it go on, and holds its keys back or not. It keeps its process either way.</summary>
	public void Steer(RunSteering steering)
	{
		lock (_SteerGate)
		{
			_Current?.Steer(steering);
			if (_Successor is { } next && next != _Current)
			{
				next.Steer(steering);
			}
		}
	}

	/// <summary>So that no order is lost in the moment in which one process takes the place of another.</summary>
	private readonly Lock _SteerGate = new();

	/// <summary>
	/// The process that is about to take the place of the running one, see <see cref="ReplaceAsync"/>. It hears every order too: when it
	/// runs, it is already as it was wanted last.
	/// </summary>
	private volatile RunningProfile? _Successor;

	/// <summary>Stops the running profile and lets another one start, or go on if it is paused.</summary>
	/// <param name="entry">The profile.</param>
	/// <param name="steering">How it starts.</param>
	/// <returns>See <see cref="PauseAndSwitchToAsync"/>.</returns>
	public Task<string?> SwitchToAsync(ProfileEntry entry, RunSteering steering) =>
		SwitchAsync(entry, steering, keepsCurrent: false, Interlocked.Increment(ref _LastRequest), tried: []);

	/// <param name="entry">Which one.</param>
	/// <param name="why">What the user is told.</param>
	/// <param name="isAboutOutputs">Whether what <see cref="TakenOutputsOf"/> says is the reason. Otherwise that is over.</param>
	/// <param name="obstacle">The parts of it, if it has any.</param>
	private void Fail(ProfileEntry entry, string why, bool isAboutOutputs = false, RunObstacle? obstacle = null)
	{
		if (obstacle is null)
		{
			_Obstacles.TryRemove(entry.Path, out _);
		}
		else
		{
			_Obstacles[entry.Path] = obstacle;
		}

		if (!isAboutOutputs)
		{
			_Taken.TryRemove(entry.Path, out _);
		}

		Failed?.Invoke(entry, why);
	}

	/// <summary>What the file of a profile says now, and the program for it.</summary>
	private sealed record FileNow(LoadedProfile Profile, ProfileHost Host);

	/// <summary>
	/// The program for a profile, and what the file said when it was asked for. A build takes a while, and the file can say something
	/// else by the time it is over. Then the program isn't for that, and whoever has waited asks again.
	/// </summary>
	private readonly record struct Built(ProfileHost Host, string State);

	/// <summary>What the file says now, to compare. Null if it can't be read.</summary>
	private static string? StateNow(ProfileEntry entry)
	{
		try
		{
			return FileState(LoadedProfile.Load(entry.Path));
		}
		catch (ProfileException)
		{
			return null;
		}
	}

	/// <param name="entry">The profile.</param>
	/// <param name="steering">How it starts.</param>
	/// <param name="keepsCurrent">The running one pauses. Otherwise it ends.</param>
	/// <param name="request">The number of this wish.</param>
	/// <param name="tried">The output devices that the driver was asked for already. Time has passed with that.</param>
	/// <returns>See <see cref="PauseAndSwitchToAsync"/>.</returns>
	private async Task<string?> SwitchAsync(ProfileEntry entry, RunSteering steering, bool keepsCurrent, int request, ImmutableHashSet<uint> tried)
	{
		var hasWaited = !tried.IsEmpty;
		while (true)
		{
			(var goesOn, var built, var refusal, hasWaited) = await BuildFirstAsync(entry, request, hasWaited).ConfigureAwait(false);
			if (!goesOn)
			{
				return null;
			}

			var switched = await SwitchWithAsync(entry, built, steering, keepsCurrent, refusal, tried, hasWaited ? request : null).ConfigureAwait(false);
			if (switched.ToTry is { } ids)
			{
				await TryToReleaseAsync(ids).ConfigureAwait(false);
				tried = tried.Union(ids);
				hasWaited = true;
			}
			else if (!switched.FileHasChanged)
			{
				return switched.Obstacle;
			}
		}
	}

	/// <summary>What came of a switch.</summary>
	/// <param name="Obstacle">See <see cref="PauseAndSwitchToAsync"/>.</param>
	private readonly record struct Switched(string? Obstacle)
	{
		/// <summary>The file says something else than when the program was asked for. Nothing has happened, and it has to be asked for again.</summary>
		public bool FileHasChanged { get; init; }

		/// <summary>The driver has to be asked for these output devices first, and then this again. Maybe others have made room already.</summary>
		public ImmutableHashSet<uint>? ToTry { get; init; }

		/// <summary>Only for an Apply: how the profile was running.</summary>
		public RunSteering Steering { get; init; }

		/// <summary>Only for an Apply: the number of the last thing that was asked for before its turn.</summary>
		public int Request { get; init; }
	}

	/// <param name="entry">The profile.</param>
	/// <param name="built">Null: its process goes on as it is.</param>
	/// <param name="steering">How it goes on or starts.</param>
	/// <param name="keepsCurrent">The running one pauses. Otherwise it ends.</param>
	/// <param name="refusal">Why there is no program. Null if it is still being built.</param>
	/// <param name="tried">The output devices that the driver was asked for already.</param>
	/// <param name="request">Only if this is the last thing that was asked for. Null: in any case.</param>
	private async Task<Switched> SwitchWithAsync(ProfileEntry entry, Built? built, RunSteering steering, bool keepsCurrent, string? refusal,
		ImmutableHashSet<uint> tried, int? request)
	{
		await _Gate.WaitAsync().ConfigureAwait(false);
		try
		{
			if (_HasEnded)
			{
				return default;
			}

			if (request is { } number && number != Volatile.Read(ref _LastRequest))
			{
				if (!tried.IsEmpty)
				{
					await GiveBackAsync().ConfigureAwait(false);
				}

				return default;
			}

			FileNow? file = null;
			try
			{
				if (built is { } forIt && (file = ReadNow(entry, forIt)) is null)
				{
					return new() { FileHasChanged = true };
				}
			}
			catch (ProfileException exception)
			{
				refusal = exception.Message;
			}

			_Taken.TryRemove(entry.Path, out _);
			if (file is null)
			{
				// Its process still has the state from before, and goes on with that.
				if (ProcessOf(entry) is not { } old)
				{
					Refuse(entry, refusal);
					return default;
				}

				TellOnce(old, refusal);
			}

			// The same profile again: its process builds the new state next to the running one and lets it take over the outputs, so
			// nothing is released in between.
			if (_Current is { StopRequested: false } current && current.Entry.IsSameAs(entry)
			    && (file is null || await ApplyToCurrentAsync(current, entry, file, steering).ConfigureAwait(false)))
			{
				if (file is null && current.Steering != steering)
				{
					current.Steer(steering);
				}

				return default;
			}

			return await SwitchUnderGateAsync(entry, file, steering, keepsCurrent, refusal, tried).ConfigureAwait(false);
		}
		finally
		{
			if (_Next is not null)
			{
				// It has no process, so nothing else says that it doesn't run.
				_Next = null;
				Changed?.Invoke();
			}

			LeaveGate();
		}
	}

	/// <returns>Null if the file says something else than when its program was asked for.</returns>
	/// <exception cref="ProfileException">It can't run like this.</exception>
	private static FileNow? ReadNow(ProfileEntry entry, Built built)
	{
		var profile = LoadedProfile.Load(entry.Path);
		if (FileState(profile) != built.State)
		{
			return null;
		}

		ThrowOnErrors(profile, built.Host.Kinds);
		return new(profile, built.Host);
	}

	/// <param name="entry">The profile. It isn't the one that runs, or can't go on in any other way.</param>
	/// <param name="file">Null: its paused process goes on as it is.</param>
	/// <param name="steering">How it goes on or starts.</param>
	/// <param name="keepsCurrent">The running one pauses. Otherwise it ends.</param>
	/// <param name="refusal">Why there is no <paramref name="file"/>. Null if it is still being built.</param>
	/// <param name="tried">See <see cref="WhoBlocks"/>.</param>
	private async Task<Switched> SwitchUnderGateAsync(ProfileEntry entry, FileNow? file, RunSteering steering, bool keepsCurrent, string? refusal,
		ImmutableHashSet<uint> tried)
	{
		var pausing = keepsCurrent && _Current is { StopRequested: false } running && !running.Entry.IsSameAs(entry) ? running : null;
		var hasStopped = pausing is null && _Current is not null;
		var document = file?.Profile.Document ?? FindKept(entry)!.Process!.Document;
		var inputs = file is null ? FindKept(entry)!.Process!.Inputs : PressableInputs.Of(document, file.Host.Kinds);
		if (WhoBlocks(document, inputs, tried) is { } blocked)
		{
			if (blocked.ToTry is null)
			{
				await MakeWayAsync().ConfigureAwait(false);
			}

			return blocked;
		}

		IDisposable? claim = null;
		if (FindKept(entry)?.Process is { } waiting && (file is null || waiting.FixedPart == FixedPart(entry, file.Profile, file.Host)))
		{
			if (hasStopped)
			{
				// What it had is free for the next one.
				_Next = entry;
				await StopCurrentAsync().ConfigureAwait(false);
			}

			if (NobodyHas(waiting) is { IsEmpty: false } free
			    && await RegainAsync(waiting, free, goesOnAs: null).ConfigureAwait(false) is (GoingOn.Refused or GoingOn.Crashed, var why))
			{
				await MakeWayAsync().ConfigureAwait(false);
				return new(why);
			}

			// It claims the profile itself when it goes on, and doesn't wait for that.
		}
		else
		{
			// Before the old one ends: if it is the same profile, it would be watched until it is back.
			claim = await ClaimAsync(document.Id).ConfigureAwait(false);
		}

		// First the old one ends, or pauses and gives up what is needed: only one process can own an output device.
		_Next = entry;
		if (pausing is null)
		{
			await StopCurrentAsync().ConfigureAwait(false);
		}

		var kept = FindKept(entry);
		await MakeRoomAsync(OutputIds(document), pausing, kept).ConfigureAwait(false);
		if (WhoBlocks(document, inputs, tried) is { } stuck)
		{
			// One of them couldn't be ended just now.
			claim?.Dispose();
			if (stuck.ToTry is null)
			{
				await GiveBackAsync(except: entry).ConfigureAwait(false);
			}

			return stuck;
		}

		if (_HasEnded)
		{
			// That took a while, and the user has quit in the meantime.
			claim?.Dispose();
			return default;
		}

		if (kept?.Process is { } paused)
		{
			var (how, obstacle) = await GoOnAsync(paused, entry, file, steering).ConfigureAwait(false);
			if (how != GoingOn.Ended)
			{
				// Its process has a claim of its own.
				claim?.Dispose();
				if (how != GoingOn.Ready || hasStopped)
				{
					await GiveBackAsync(except: entry).ConfigureAwait(false);
				}

				return new(obstacle);
			}
		}

		if (file is null)
		{
			claim?.Dispose();
			await GiveBackAsync(except: entry).ConfigureAwait(false);
			Refuse(entry, refusal);
			return default;
		}

		if (WhoBlocks(document, inputs, tried) is { } left)
		{
			// Its own process from before.
			claim?.Dispose();
			if (left.ToTry is null)
			{
				await GiveBackAsync(except: entry).ConfigureAwait(false);
			}

			return left;
		}

		if (_HasEnded)
		{
			claim?.Dispose();
			return default;
		}

		claim ??= await ClaimAsync(document.Id).ConfigureAwait(false);
		var taken = await StartAsync(entry, file, claim, steering, FindKept(entry)).ConfigureAwait(false);
		if (_Current is not null)
		{
			Forget(entry);
		}

		if (_Current is null || hasStopped)
		{
			await GiveBackAsync().ConfigureAwait(false);
		}

		return new(taken);

		// It can't run, but the user wants it and not the one that runs.
		async Task MakeWayAsync()
		{
			if (pausing is not null)
			{
				await MakeRoomAsync([], pausing, next: null).ConfigureAwait(false);
				Changed?.Invoke();
			}

			if (hasStopped)
			{
				_Next = entry;
				await StopCurrentAsync().ConfigureAwait(false);
				await GiveBackAsync(except: entry).ConfigureAwait(false);
			}
		}
	}

	/// <summary>
	/// The file of a profile was replaced. If it runs, the new state takes the outputs over, and it goes on as it is steered at that
	/// moment. If it is paused, its process takes the new state at once and stays paused, in the same mode if that is still there. If
	/// it neither runs nor is paused by then, nothing happens. No other profile is touched, and none is kept from starting. Of several
	/// for one profile only the last one counts.
	/// </summary>
	public async Task ApplyAsync(ProfileEntry entry)
	{
		var id = entry.Id ?? entry.Path;
		var number = _Applies.AddOrUpdate(id, 1, static (_, last) => last + 1);
		while (true)
		{
			// First, and without the gate: what runs goes on, can be paused and stopped, and stays if there is no new program.
			Built built;
			string? asked = null;
			try
			{
				var profile = LoadedProfile.Load(entry.Path);
				asked = FileState(profile);
				built = new(hosts is null ? ProfileHost.Own : await hosts.GetAsync(profile).ConfigureAwait(false), asked);
			}
			catch (ProfileException exception)
			{
				if (_Applies[id] != number || IsGone())
				{
					return;
				}

				if (asked is not null && StateNow(entry) != asked)
				{
					// That error isn't in the file anymore.
					continue;
				}

				if (ProcessOf(entry) is { } old)
				{
					TellOnce(old, exception.Message);
				}
				else
				{
					ApplyFailed?.Invoke(entry, exception.Message);
				}

				return;
			}

			if (_Applies[id] != number || IsGone())
			{
				return;
			}

			var applied = await ApplyWithAsync(entry, built).ConfigureAwait(false);
			if (applied.FileHasChanged)
			{
				continue;
			}

			var obstacle = applied.Obstacle;
			if (applied.ToTry is { } ids)
			{
				// From here on it is a start like any other: its old process has made room, or never had these output devices. But the user
				// may have asked for something else in the meantime, and this is no new wish.
				await TryToReleaseAsync(ids).ConfigureAwait(false);
				obstacle = await SwitchAsync(entry, applied.Steering, keepsCurrent: false, applied.Request, tried: ids).ConfigureAwait(false);
			}

			if (obstacle is not null)
			{
				Fail(entry, obstacle, isAboutOutputs: true);
			}

			return;
		}

		// It has another name since then, and whoever follows the files asks for it with that.
		bool IsGone()
		{
			if (SafeRead.Exists(entry.Path))
			{
				return false;
			}

			Changed?.Invoke();
			return true;
		}
	}

	/// <summary>How often each profile was applied, by its id.</summary>
	private readonly ConcurrentDictionary<string, int> _Applies = new(StringComparer.OrdinalIgnoreCase);

	private async Task<Switched> ApplyWithAsync(ProfileEntry entry, Built built)
	{
		// Before it waits: whatever is asked for from now on has its turn after this.
		//TODO: a profile that was asked for before this, and whose program is ready only while the driver is asked, is stopped again for this
		// one. The app doesn't ask for a profile before IsReady says yes.
		var request = Volatile.Read(ref _LastRequest);
		await _Gate.WaitAsync().ConfigureAwait(false);
		try
		{
			var current = _Current is { StopRequested: false } running && running.Entry.IsSameAs(entry) ? running : null;
			var kept = current is null ? FindKept(entry) : null;
			if (_HasEnded || (current is null && kept is null))
			{
				return default;
			}

			FileNow file;
			try
			{
				if (ReadNow(entry, built) is not { } now)
				{
					return new() { FileHasChanged = true };
				}

				file = now;
			}
			catch (ProfileException exception)
			{
				ApplyFailed?.Invoke(entry, exception.Message);
				return default;
			}

			if (current is not null)
			{
				if (!await ApplyToCurrentAsync(current, entry, file, current.Steering).ConfigureAwait(false))
				{
					var steering = current.Steering;
					return await SwitchUnderGateAsync(entry, file, steering, keepsCurrent: false, refusal: null, tried: []).ConfigureAwait(false) with { Steering = steering, Request = request };
				}
			}
			else if (kept!.Process is not { } process)
			{
				// The file is read when it goes on.
				Keep(kept with { Entry = entry, Document = file.Profile.Document });
			}
			else if (process.FixedPart == FixedPart(entry, file.Profile, file.Host))
			{
				TakeFile(process, file);
			}
			else
			{
				await EndForAnotherAsync(process, entry, file.Profile.Document, StopTimeout).ConfigureAwait(false);
				Changed?.Invoke();
			}

			if (current is null or { IsResting: true })
			{
				RestartWatcher(file.Profile.Document.Id);
			}

			return default;
		}
		finally
		{
			if (_Next is not null)
			{
				_Next = null;
				Changed?.Invoke();
			}

			LeaveGate();
		}
	}

	/// <summary>Gives the running profile its new state, without letting go of anything.</summary>
	/// <returns>False if it has to start again for that. Nothing has happened then.</returns>
	private async Task<bool> ApplyToCurrentAsync(RunningProfile current, ProfileEntry entry, FileNow file, RunSteering steering)
	{
		if (current.FixedPart == FixedPart(entry, file.Profile, file.Host))
		{
			current.Take(file.Profile, file.Host.Kinds, FileState(file.Profile));
			if (current.Steering != steering)
			{
				current.Steer(steering);
			}

			return true;
		}

		// Its process can't go on with the file, but the outputs are the same: the next process takes them as they are.
		return current.OutputsPart == OutputsPart(file.Profile)
		       && await ReplaceAsync(current, entry, file.Profile, file.Host, steering).ConfigureAwait(false);
	}

	/// <summary>The profile doesn't run.</summary>
	/// <param name="entry">Which one.</param>
	/// <param name="why">Null if its program is still being built. Whoever asked can ask again.</param>
	private void Refuse(ProfileEntry entry, string? why)
	{
		if (why is null)
		{
			Changed?.Invoke();
		}
		else
		{
			Fail(entry, why);
		}
	}

	/// <summary>A process goes on with the state from before. The user hears that once for each reason, and not each time it goes on.</summary>
	private void TellOnce(RunningProfile process, string? why)
	{
		if (why is not null && process.Refusal != why)
		{
			process.Refusal = why;
			ApplyFailed?.Invoke(process.Entry, why);
		}
	}

	/// <summary>
	/// Starts another process for the profile that runs, and gives it the output devices as they are: the running one
	/// releases its keys and mouse buttons, says where it is and gives the devices up, and the new one opens them without
	/// resetting them. If the new one doesn't get to run, the old one takes them back and goes on.
	/// </summary>
	/// <returns>False if the running one didn't give anything up. It runs as before then.</returns>
	//TODO: start the new process first and let it open its inputs before the old one gives the outputs up, as the design
	// has it. Now nobody writes the outputs while the new process starts, and a device that is missing shows only then.
	private async Task<bool> ReplaceAsync(RunningProfile current, ProfileEntry entry, LoadedProfile profile, ProfileHost host, RunSteering steering)
	{
		if (current.Steering != steering)
		{
			current.Steer(steering);
		}

		// If it rests, the new one takes the place of the watcher. That begins to rest by itself later.
		var claim = await current.StayAsync().ConfigureAwait(false) ? await ClaimAsync(profile.Document.Id).ConfigureAwait(false) : null;
		if (await current.ReleaseAsync(_ReleaseTimeout).ConfigureAwait(false) is not { } handover)
		{
			claim?.Dispose();
			return false;
		}

		lock (_KeptGate)
		{
			if (ReleaseButtons is not null)
			{
				// They are as it left them, with buttons down. Whichever of the two runs next writes them.
				_Left = _Left.Union(OutputIds(current.Document));
			}
		}

		if (_HasEnded)
		{
			// It is stopped right after this, and lets its buttons go then.
			claim?.Dispose();
			current.Reclaim();
			return true;
		}

		RunningProfile next;
		try
		{
			// Not paused only to be told to run: it would let everything go that is held down right now.
			lock (_SteerGate)
			{
				next = _Successor = Launch(entry, profile, host, isWatch: false, claim, current.Steering, handover);
			}

			next.FixedPart = FixedPart(entry, profile, host);
			next.OutputsPart = OutputsPart(profile);
			next.ReloadFailed = text => ApplyFailed?.Invoke(entry, text);
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			claim?.Dispose();
			current.Reclaim();
			Fail(entry, exception.Message);
			return true;
		}

		// Says why, if it ends without getting to run.
		NoteStart(entry);
		hosts?.NoteRun(profile.Document.Id, host, ProgramRun.Starting);
		next.OnRunning = () => hosts?.NoteRun(profile.Document.Id, host, ProgramRun.Works);
		_ = WatchAsync(next, profile.Document.Id, host);
		await StartedAsync(next).ConfigureAwait(false);
		if (_HasEnded && !next.HasRun)
		{
			// Nobody else knows it yet.
			next.StopRequested = true;
			await EndAsync(next, StopTimeout).ConfigureAwait(false);
		}

		if (!next.HasRun || next.Ended.IsCompleted)
		{
			_Successor = null;
			current.Reclaim();
			return true;
		}

		// The profile is still the one that runs, so it isn't watched in between.
		next.TakeClaimOf(current);
		lock (_SteerGate)
		{
			_Current = next;
			_Successor = null;
		}

		if (HasGone(next))
		{
			// It ended before it was the current one, so nobody has taken it away again.
			Interlocked.CompareExchange(ref _Current, null, next);
		}

		current.StopRequested = true;
		await EndAsync(current, StopTimeout).ConfigureAwait(false);
		Changed?.Invoke();
		return true;
	}

	/// <summary>Completes when the process runs or has ended. One that takes too long is ended. The end of the app doesn't wait for it.</summary>
	private async Task StartedAsync(RunningProfile process)
	{
		var first = await Task.WhenAny(process.Started, _EndAsked.Task, Task.Delay(StartTimeout)).ConfigureAwait(false);
		if (first != process.Started && first != _EndAsked.Task)
		{
			process.FailureText = "The profile did not start in time.";
			await EndAsync(process, TimeSpan.Zero).ConfigureAwait(false);
		}
	}

	/// <summary>Gives a curve of the profile other numbers, if it runs or is paused. Its file stays as it is.</summary>
	/// <returns>Whether it has a process.</returns>
	public bool Tune(ProfileEntry entry, CurveTune tune)
	{
		if (ProcessOf(entry) is not { } process)
		{
			return false;
		}

		process.Tune(tune);
		return true;
	}

	/// <summary>Shows a value at an output of the profile as long as this is said again and again, see <see cref="RunnerMessage.TestCommand"/>.</summary>
	/// <param name="test">The JSON of <see cref="OutputTest"/>. Null ends it.</param>
	/// <returns>Whether it has a process.</returns>
	public bool Test(ProfileEntry entry, string? test)
	{
		if (ProcessOf(entry) is not { } process)
		{
			return false;
		}

		process.Test(test);
		return true;
	}

	/// <summary>Uses an output of the profile in three seconds as if somebody pressed it, see <see cref="RunnerMessage.PressCommand"/>.</summary>
	/// <param name="send">The JSON of <see cref="OutputSend"/>. Null ends it.</param>
	/// <returns>Whether it has a process.</returns>
	public bool Send(ProfileEntry entry, string? send)
	{
		if (ProcessOf(entry) is not { } process)
		{
			return false;
		}

		process.Send(send);
		return true;
	}

	/// <summary>Null if the profile neither runs nor is paused, or is just being stopped.</summary>
	private RunningProfile? ProcessOf(ProfileEntry entry) =>
		(_Current is { } current && current.Entry.IsSameAs(entry) ? current : FindKept(entry)?.Process) is { StopRequested: false } process ? process : null;

	/// <summary>
	/// Whether the profile runs or is paused and its process can go on with what the file says now, so that an Apply
	/// lets go of no output. False also while its program is still being built.
	/// </summary>
	public bool CanTakeOver(ProfileEntry entry)
	{
		if (ProcessOf(entry) is not { } current)
		{
			// A paused one without a process has no output to let go of.
			return IsPaused(entry);
		}

		try
		{
			var profile = LoadedProfile.Load(entry.Path);
			var host = hosts is null ? ProfileHost.Own : hosts.TryGet(profile);
			return host is not null && current.FixedPart == FixedPart(entry, profile, host);
		}
		catch (ProfileException)
		{
			return false;
		}
	}

	/// <summary>
	/// The program for a profile. A first build takes a while, in which the running profile goes on and can be stopped. A profile
	/// that has a process doesn't wait for it: it goes on with what it has.
	/// </summary>
	/// <param name="entry">Which one.</param>
	/// <param name="request">The number of what was asked for.</param>
	/// <param name="hasWaited">Whether it has waited for a build before.</param>
	/// <returns>
	/// False if there is none, or if something else was started or stopped in the meantime. No program: its process goes on as it is. The
	/// text says why, unless the program is just not ready.
	/// </returns>
	private async Task<(bool GoesOn, Built? Built, string? Refusal, bool HasWaited)> BuildFirstAsync(ProfileEntry entry, int request, bool hasWaited)
	{
		while (true)
		{
			string? asked = null;
			try
			{
				var profile = LoadedProfile.Load(entry.Path);
				asked = FileState(profile);
				var building = hosts?.GetAsync(profile) ?? Task.FromResult(ProfileHost.Own);
				if (!building.IsCompleted)
				{
					hasWaited = true;
					if (ProcessOf(entry) is not null)
					{
						return (true, null, null, true);
					}
				}

				var host = await building.ConfigureAwait(false);
				return (!IsOutdated(), new(host, asked), null, hasWaited);
			}
			catch (ProfileException exception)
			{
				if (IsOutdated())
				{
					return default;
				}

				if (hasWaited && asked is not null && StateNow(entry) is { } now && now != asked)
				{
					// That error isn't in the file anymore.
					continue;
				}

				if (ProcessOf(entry) is not null)
				{
					return (true, null, exception.Message, hasWaited);
				}

				Fail(entry, exception.Message);
				return default;
			}
		}

		bool IsOutdated() => hasWaited && Volatile.Read(ref _LastRequest) != request;
	}

	/// <summary>What is being built because somebody asked <see cref="IsReady"/>: the path of the profile and the state of its file.</summary>
	private readonly HashSet<string> _Building = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// Whether the profile can start or go on without waiting for its program. If not, it is being built, and <see cref="Changed"/> or
	/// <see cref="Failed"/> says when that is over.
	/// </summary>
	public bool IsReady(ProfileEntry entry)
	{
		if (hosts is null || ProcessOf(entry) is not null)
		{
			return true;
		}

		Task<ProfileHost> building;
		string asked;
		try
		{
			var profile = LoadedProfile.Load(entry.Path);
			asked = FileState(profile);
			building = hosts.GetAsync(profile);
		}
		catch (ProfileException)
		{
			// Starting it says why it can't.
			return true;
		}

		if (building.IsCompletedSuccessfully)
		{
			return true;
		}

		var followed = $"{entry.Path}\n{asked}";
		lock (_Building)
		{
			// One that has failed isn't over before the user has been told. Starting the profile would tell it once more.
			if (_Building.Contains(followed))
			{
				return false;
			}

			if (building.IsCompleted)
			{
				return true;
			}

			_Building.Add(followed);
		}

		_ = FollowAsync();
		return false;

		async Task FollowAsync()
		{
			string? error = null;
			try
			{
				await building.ConfigureAwait(false);
			}
			catch (ProfileException exception)
			{
				error = exception.Message;
			}

			// Only while it is about what is wanted now: the profile may run by now, or its file may say something else.
			if (error is not null && ProcessOf(entry) is null && StateNow(entry) == asked)
			{
				Fail(entry, error);
			}

			// After that, or somebody who looks in between would ask for it once more.
			lock (_Building)
			{
				_Building.Remove(followed);
			}

			// Whoever has asked in the meantime was told to wait for this.
			Changed?.Invoke();
		}
	}

	public bool HasProcess(ProfileEntry entry) => ProcessOf(entry) is not null;

	public async Task StopAsync()
	{
		Interlocked.Increment(ref _LastRequest);
		await _Gate.WaitAsync().ConfigureAwait(false);
		try
		{
			await StopCurrentAsync().ConfigureAwait(false);
			await GiveBackAsync().ConfigureAwait(false);
		}
		finally
		{
			LeaveGate();
		}
	}

	/// <summary>
	/// The file of a profile that doesn't run was replaced. If an editor watches it, it sees the new one from now on. The
	/// process that watches it goes on if it can, see <see cref="FixedPart"/>.
	/// </summary>
	public void RestartWatcher(string profileId) => _Watcher?.Restart(profileId);

	public async ValueTask DisposeAsync()
	{
		if (_Watcher is { } watcher)
		{
			if (hosts is not null)
			{
				hosts.Changed -= WatchBuilt;
			}

			// One that can't be ended must not keep the app open.
			await Task.WhenAny(watcher.DisposeAsync().AsTask(), Task.Delay(_WatchStopTimeout + KillTimeout + _WatchStopTimeout)).ConfigureAwait(false);
		}

		await EndAsync().ConfigureAwait(false);
	}

	private static void ThrowOnErrors(LoadedProfile profile, CustomKinds kinds)
	{
		ImmutableArray<ProfileProblem> errors =
		[
			..ProfileValidator.Validate(profile, kinds).Where(static problem => problem.Severity == ProblemSeverity.Error),
		];
		if (!errors.IsEmpty)
		{
			throw new ProfileException(errors);
		}
	}

	private RunningProfile Launch(ProfileEntry entry, LoadedProfile profile, ProfileHost host, bool isWatch, IDisposable? claim,
		RunSteering steering = default, string? handover = null, string? watchKey = null) =>
		new(entry, launch(new(entry.Path, isWatch) { DeviceFolder = entry.DeviceFolder, Host = host.Program, Steering = steering, Handover = handover }), PressableInputs.Of(profile.Document, host.Kinds),
			(ask, revision) => _Telemetry?.Start(watchKey ?? profile.Document.Id, ask, revision), claim)
		{
			Steering = steering,
			KillTimeout = KillTimeout,
			Document = profile.Document,
			Program = isWatch ? null : host.Program,
			ToRelease = ExtensionOutputRelease.NeededFor(profile),
			FileState = isWatch ? null : FileState(profile),
			HasWritten = isWatch ? null : HasWritten,
			ClaimAgain = !isWatch && _Watcher is { } watcher ? () => watcher.ClaimAsync(profile.Document.Id) : null,
			RestAfter = WatchPausedAfter,
			Moved = isWatch ? null : () => Changed?.Invoke(),
			NoteTaken = isWatch ? null : message => NoteTaken(entry, profile.Document, message),
			// One that is only watched says nothing: the app looks at the devices itself then.
			EndWanted = isWatch ? null : other => EndWanted?.Invoke(profile.Document.Id, other),
			ReportDevice = isWatch ? null : message => Reported?.Invoke(profile.Document.Id, message),
			Wrote = isWatch ? null : line => Wrote?.Invoke(entry, line),
		};

	/// <param name="entry">The profile.</param>
	/// <param name="file">What it runs with.</param>
	/// <param name="claim">Keeps it from being watched while it runs.</param>
	/// <param name="steering">How it starts.</param>
	/// <param name="kept">It was paused, and has no process anymore.</param>
	/// <returns>Why a paused one doesn't go on, although nothing is wrong with it.</returns>
	private async Task<string?> StartAsync(ProfileEntry entry, FileNow file, IDisposable? claim, RunSteering steering, KeptProfile? kept)
	{
		var (profile, host) = file;
		RunningProfile running;
		try
		{
			await CleaningOf(OutputIds(profile.Document)).ConfigureAwait(false);
			//TODO: the process reads the file itself, a moment after this has. If it is saved in between with one more output that a paused
			// profile has, nobody has made room for that, and the profile stays blocked ("Another program uses ...") until it is started again.
			running = Launch(entry, profile, host, isWatch: false, claim, steering, RunnerMessage.WithSharedOutputs(kept?.Handover));
			running.FixedPart = FixedPart(entry, profile, host);
			running.OutputsPart = OutputsPart(profile);
			running.ReloadFailed = text => ApplyFailed?.Invoke(entry, text);
			running.CanWait = kept is not null;
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			claim?.Dispose();
			Fail(entry, exception.Message);
			return null;
		}

		NoteStart(entry);
		_Current = running;
		_Next = null;
		hosts?.NoteRun(profile.Document.Id, host, ProgramRun.Starting);
		running.OnRunning = () => hosts?.NoteRun(profile.Document.Id, host, ProgramRun.Works);
		Changed?.Invoke();
		_ = WatchAsync(running, profile.Document.Id, host);

		await StartedAsync(running).ConfigureAwait(false);
		return running.IsWaiting ? running.FailureText : null;
	}

	private async Task StopCurrentAsync()
	{
		if (_Current is not { } running)
		{
			return;
		}

		running.StopRequested = true;
		await EndAsync(running, StopTimeout).ConfigureAwait(false);
	}

	/// <summary>Follows a process to its end, whoever ends it.</summary>
	private async Task WatchAsync(RunningProfile running, string profileId, ProfileHost host)
	{
		await running.ReadToEndAsync().ConfigureAwait(false);
		hosts?.NoteRun(profileId, host, running.HasSpoken || running.StopRequested ? ProgramRun.Ended : ProgramRun.Broken);

		if (!running.ReleasedEverything && synthesizer is not null)
		{
			running.Inputs.Release(synthesizer);
		}

		// Whoever hears of the failure may ask for its end too.
		var wasAsked = running.StopRequested;
		if (!wasAsked && !running.IsWaiting && running.TellsFailure())
		{
			// While it still counts as the one that runs or is paused: whoever sees that nothing runs must know already that it can't.
			// Otherwise the automation starts it once more.
			var text = running.FailureText ?? "The profile ended unexpectedly.";
			var taken = running.WasRefused ? TakenOutputsOf(running.Entry) : null;
			Fail(running.Entry, taken is null ? text : $"Another program uses {taken}.", isAboutOutputs: taken is not null, taken is null ? running.Obstacle : null);
		}

		// In this order, see GoOnAsync.
		var wasStuck = Forget(running);
		Interlocked.CompareExchange(ref _Current, null, running);
		running.SetEnded();
		Changed?.Invoke();
		if (wasStuck)
		{
			Reported?.Invoke(profileId, RunnerMessage.StuckEvent(null));
		}

		if (!wasAsked || wasStuck)
		{
			_ = GiveBackLaterAsync();
		}

		// Last, so that the editors know that it has stopped before they get values of a watcher.
		running.Dispose();
		if (running.IsResting && PausedAt(profileId) is null)
		{
			// One that shows where it was paused is out of date.
			RestartWatcher(profileId);
		}
	}

	/// <summary>If the profile can't run, that is no failure to report: the editor lists the profile's problems.</summary>
	/// <param name="key">What the editors ask for.</param>
	/// <param name="entry">The file with that.</param>
	/// <param name="findAgain">Where it is when its file has changed.</param>
	private WatchStart StartWatcher(string key, ProfileEntry entry, Func<ProfileEntry?> findAgain)
	{
		RunningProfile watcher;
		try
		{
			if (ReadForWatcher(key, entry) is not var (profile, host))
			{
				return WatchObstacleKind.Code;
			}

			var fixedPart = FixedPart(entry, profile, host);
			var paused = PausedAt(key);
			watcher = Launch(entry, profile, host, isWatch: true, claim: null, handover: paused, watchKey: key);
			watcher.CanReload = () => PausedAt(key) is null == paused is null && findAgain() is { } now && ReadForWatcher(key, now) is var (next, nextHost) && FixedPart(now, next, nextHost) == fixedPart;
		}
		catch (ProfileException)
		{
			return WatchObstacleKind.Problems;
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			return new(null, new(WatchObstacleKind.Failed, exception.Message));
		}

		_ = FollowWatcherAsync(watcher);
		return new(watcher, null);
	}

	/// <summary>Null if its program isn't built yet.</summary>
	/// <exception cref="ProfileException">The profile can't run.</exception>
	private (LoadedProfile Profile, ProfileHost Host)? ReadForWatcher(string key, ProfileEntry entry)
	{
		var profile = LoadedProfile.Load(entry.Path, entry.DeviceFolder);
		if (HostForWatcher(key, profile) is not { } host)
		{
			return null;
		}

		ThrowOnErrors(profile, host.Kinds);
		return (profile, host);
	}

	/// <summary>
	/// What a process can't change anymore: its program, its file, and the devices that it has declared, because the registries
	/// for them are process-wide. Everything else, also how the axes are read, it can take from the file again.
	/// </summary>
	private static string FixedPart(ProfileEntry entry, LoadedProfile profile, ProfileHost host)
	{
		var deviceIds = DeviceMatching.AssignIds(profile.Devices, DeviceMatching.CurrentPlatform);
		return string.Join('\n',
		[
			// A program with a version in it goes on with another state too, as long as that needs the same code.
			host.Code?.ToString(),
			entry.Path,
			..DeviceMatching.Declare(profile.Devices, deviceIds, DeviceMatching.CurrentPlatform)
				.Select(static device => $"{device.DeviceId} {device.Identity.ProductGuid} {device.Identity.InstanceGuid} {device.Identity.ProductName}"),
			OutputsPart(profile),
		]);
	}

	/// <summary>The output devices as the profile declares them. With the same ones, another process can take them as they are.</summary>
	private static string OutputsPart(LoadedProfile profile) => string.Join('\n',
		(profile.Document.Outputs?.Values ?? []).Select(static output => $"output {output.DeviceId} {output.ButtonCount} {output.HatCount ?? 0} {string.Join(' ', output.Axes ?? [])}"));

	/// <summary>Null while it is being built: a start for real waits for the watcher, so this can't wait. See <see cref="WatchBuilt"/>.</summary>
	private ProfileHost? HostForWatcher(string key, LoadedProfile profile)
	{
		if (hosts is null)
		{
			return ProfileHost.Own;
		}

		// Noted before asking, because the build may end before this goes on.
		lock (_WaitingForHost)
		{
			_WaitingForHost.Add(key);
		}

		var host = hosts.TryGet(profile);
		if (host is not null)
		{
			lock (_WaitingForHost)
			{
				_WaitingForHost.Remove(key);
			}
		}

		return host;
	}

	// Its status changes nothing for anybody else, and there is nothing it could have left pressed.
	private async Task FollowWatcherAsync(RunningProfile watcher)
	{
		var reading = watcher.ReadToEndAsync();
		if (await Task.WhenAny(reading, watcher.Started, Task.Delay(StartTimeout)).ConfigureAwait(false) is var first
		    && first != reading && first != watcher.Started)
		{
			watcher.FailureText = "The process that reads them did not start in time.";
			_ = watcher.EndAsync(TimeSpan.Zero, TimeSpan.Zero);
		}

		await reading.ConfigureAwait(false);
		watcher.SetEnded();
		watcher.Dispose();
	}

	/// <param name="entry">Which one.</param>
	/// <param name="process">Its process.</param>
	/// <param name="inputs">What it can press.</param>
	/// <param name="startTelemetry">Connects the editors once it runs. Gets the way to send it a line, and the revision of what it has read if that isn't the present one.</param>
	/// <param name="claim">Keeps it from being watched while it runs.</param>
	private sealed partial class RunningProfile(ProfileEntry entry, IRunnerProcess process, PressableInputs inputs,
		Func<Action<string>, int?, TelemetryHub.RunningProfile?> startTelemetry, IDisposable? claim) : IWatchProcess, IDisposable
	{
		private const int ErrorLinesToKeep = 5;

		private readonly RunnerInput _Input = new(process.Input);

		/// <summary>So that a process that has just started isn't told to reload between its first question and the news of it.</summary>
		private readonly Lock _TelemetryGate = new();

		/// <summary>Null until it runs.</summary>
		private TelemetryHub.RunningProfile? _Telemetry;

		private readonly TaskCompletionSource _Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly TaskCompletionSource _Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly Lock _ProcessLock = new();
		private bool _Disposed;

		public ProfileEntry Entry => entry;

		/// <summary>Everything that it may hold down: also what a state before the present one could press.</summary>
		public PressableInputs Inputs { get; private set; } = inputs;

		/// <summary>Completes when the profile runs, and also when it has ended without getting there.</summary>
		public Task Started => _Started.Task;

		public Task Ended => _Ended.Task;

		public volatile bool StopRequested;

		private int _HasToldFailure;

		/// <summary>Whether nobody has been told yet that it has failed. It can end just when it is given up.</summary>
		public bool TellsFailure() => Interlocked.Exchange(ref _HasToldFailure, 1) == 0;
		public string? FailureText { get; set; }

		/// <summary>The parts of <see cref="FailureText"/>, if it has any.</summary>
		public RunObstacle? Obstacle { get; private set; }

		/// <summary>What it was told last.</summary>
		public RunSteering Steering { get; set; }

		/// <summary>See <see cref="IProfileRuns.IsPausedByButton"/>.</summary>
		public bool IsPausedByButton => _IsPausedByButton;

		private volatile bool _IsPausedByButton;

		public void Steer(RunSteering steering)
		{
			lock (_TelemetryGate)
			{
				Steering = steering;
				if (!steering.IsPaused && _HasRun)
				{
					// From now on it presses something again, and where it was is no longer where it is.
					ReleasedEverything = false;
					Handover = null;
				}
			}

			_Input.Steer(steering);
			if (!steering.IsPaused)
			{
				Rest(false);
			}
		}

		/// <summary>What its process has read last.</summary>
		public required ProfileDocument Document { get; set; }

		/// <summary>The program with the user's code that it runs in. Null for the app itself and for a watcher.</summary>
		public HostProgram? Program { get; init; }

		/// <summary>For the outputs of extensions that <see cref="Document"/> has.</summary>
		public ProfileDocument? ToRelease { get; set; }

		/// <summary>The same of the state before that, which it goes on with if it can't take the new one.</summary>
		private ProfileDocument? _ToReleaseBefore;

		/// <summary>The states of the profile whose outputs of extensions it may have left on.</summary>
		public ImmutableArray<ProfileDocument> WithExtensionOutputs => [..new[] { _ToReleaseBefore, ToRelease }.OfType<ProfileDocument>()];

		/// <summary>See <see cref="ProfileSupervisor.FileState"/>. Null for a watcher.</summary>
		public string? FileState { get; set; }

		/// <summary>Its end was noticed. Only under the lock for the paused ones.</summary>
		public bool IsGone { get; set; }

		/// <summary>The output devices that it gave up for another profile and doesn't have back.</summary>
		public ImmutableHashSet<uint> Lent { get; private set; } = [];

		/// <summary>The output devices that it has.</summary>
		public ImmutableHashSet<uint> Held => OutputIds(Document).Except(Lent);

		/// <summary>It can't be ended, and the driver has given these to somebody else.</summary>
		public void HasLost(ImmutableHashSet<uint> ids) => Lent = Lent.Union(ids);

		/// <summary>The system has taken the order to end it. None of its code runs anymore, also if it doesn't go away.</summary>
		public bool WasKilled { get; private set; }

		/// <summary>It has these output devices and has written everything on them.</summary>
		public Action<ImmutableHashSet<uint>>? HasWritten { get; init; }

		/// <summary>It may still press something. Without an answer nobody knows.</summary>
		public bool MayPress => !ReleasedEverything && !Inputs.IsEmpty;

		/// <summary>Why it didn't take the newest state of its file. Null if it did.</summary>
		public string? Refusal { get; set; }

		/// <summary>It goes on for a paused profile, so it can wait for its output devices.</summary>
		public bool CanWait { get; set; }

		/// <summary>It has ended because somebody else has one of its output devices, and another one tries again later.</summary>
		public bool IsWaiting => CanWait && _WasRefused;

		/// <summary>It couldn't run because somebody else has one of its output devices.</summary>
		public bool WasRefused => _WasRefused;

		private volatile bool _WasRefused;

		/// <summary>The file has changed, and the process can go on with it.</summary>
		public void Take(LoadedProfile profile, CustomKinds kinds, string state)
		{
			FileState = state;
			if (Refusal is null)
			{
				_ToReleaseBefore = ToRelease;
			}

			ToRelease = ExtensionOutputRelease.NeededFor(profile);
			Document = profile.Document;
			Refusal = null;
			_Revision = null;
			Inputs = Inputs.With(PressableInputs.Of(Document, kinds));
			Reload();
		}

		/// <summary>Where it is, for another process of the profile. Only known while it is paused, and a moment later than that.</summary>
		public string? Handover { get; private set; }

		/// <summary>The id of the mode that it was in when it was asked to pause for another profile. Null if it didn't even say that.</summary>
		public string? Mode => _Mode;

		private volatile string? _Mode;

		/// <summary>Completes with what the process says about its outputs, see <see cref="OutputsRequest"/>.</summary>
		private volatile TaskCompletionSource<RunnerMessage>? _Moved;

		/// <summary>Pauses it, and asks for some of its output devices.</summary>
		/// <returns>False if it didn't say in time that it has done both, or has ended.</returns>
		public async Task<bool> LendAsync(ImmutableHashSet<uint> ids, TimeSpan patience)
		{
			Steering = Steering with { IsPaused = true };
			// What it said the last time is no longer where it is.
			_Mode = null;
			if (await AskAsync(new(IsBack: false, ids), patience).ConfigureAwait(false) is not { Status: RunnerStatus.Yielded } answer)
			{
				return false;
			}

			Lent = Lent.Union(ids);
			Handover = answer.Text;
			Rest(true);
			return true;
		}

		/// <summary>Lets it have these output devices again.</summary>
		/// <param name="ids">Which ones.</param>
		/// <param name="goesOnAs">See <see cref="OutputsRequest.GoesOnAs"/>. Null: it stays paused.</param>
		/// <param name="patience">For its answer.</param>
		/// <returns>What it says. Null if it said nothing in time, or has ended.</returns>
		public async Task<RunnerMessage?> TakeBackAsync(ImmutableHashSet<uint> ids, RunSteering? goesOnAs, TimeSpan patience)
		{
			var hadReleased = ReleasedEverything;
			if (goesOnAs is not null)
			{
				// It may press something before its answer is here.
				ReleasedEverything = false;
			}

			var answer = await AskAsync(new(IsBack: true, ids) { GoesOnAs = goesOnAs }, patience).ConfigureAwait(false);
			if (answer is { Status: RunnerStatus.Regained })
			{
				Lent = Lent.Except(ids);
				HasWritten?.Invoke(ids);
			}
			else if (answer is not null)
			{
				ReleasedEverything = hadReleased;
			}

			return answer;
		}

		private async Task<RunnerMessage?> AskAsync(OutputsRequest request, TimeSpan patience)
		{
			var moved = new TaskCompletionSource<RunnerMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
			_Moved = moved;
			if (_Ended.Task.IsCompleted || !_HasRun)
			{
				return null;
			}

			_Input.Ask(request);
			var first = await Task.WhenAny(moved.Task, _Ended.Task, Task.Delay(patience)).ConfigureAwait(false);
			return first == moved.Task ? await moved.Task.ConfigureAwait(false) : null;
		}

		/// <summary>Called with what it says when it tries to get its output devices, whether it does or not.</summary>
		public Action<RunnerMessage>? NoteTaken { get; init; }

		/// <summary>Called once the profile runs, and always before its end is noticed.</summary>
		public Action? OnRunning { get; set; }

		/// <summary>It has said how it does, also if that was why it can't run.</summary>
		public bool HasSpoken { get; private set; }

		/// <summary>It got as far as running, at least once.</summary>
		public bool HasRun => _HasRun;

		private volatile bool _HasRun;
		private IDisposable? _Claim = claim;

		/// <summary>Completes with what the process hands over when it has given its outputs up, or with null at its end.</summary>
		private volatile TaskCompletionSource<string?>? _Released;

		/// <summary>Asks the process for its output devices, for the one that replaces it.</summary>
		/// <returns>What it hands over. Null if it didn't answer in time or has ended.</returns>
		public async Task<string?> ReleaseAsync(TimeSpan patience)
		{
			var released = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
			_Released = released;
			if (_Ended.Task.IsCompleted || !_HasRun)
			{
				return null;
			}

			_Input.Release();
			var first = await Task.WhenAny(released.Task, _Ended.Task, Task.Delay(patience)).ConfigureAwait(false);
			return first == released.Task ? await released.Task.ConfigureAwait(false) : null;
		}

		/// <summary>The process that was to replace this one doesn't run: this one takes its outputs back and goes on.</summary>
		public void Reclaim()
		{
			// Nobody else may touch them from now on.
			Lent = [];
			_Input.Reclaim();
		}

		/// <summary>The other process ends, and this one is the profile from now on.</summary>
		public void TakeClaimOf(RunningProfile other) => _Claim ??= Interlocked.Exchange(ref other._Claim, null);

		/// <summary>The process said goodbye, or never got to pressing anything.</summary>
		public bool ReleasedEverything { get; private set; } = true;

		public async Task ReadToEndAsync()
		{
			var errors = ReadErrorsAsync();
			// A thread of its own that waits in the read: many live values a second come this way, and waiting for them
			// with await makes garbage each time.
			await Task.Factory.StartNew(ReadFrames, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
			EndTelemetry();
			var errorText = await errors.ConfigureAwait(false);
			await process.WaitForExitAsync().ConfigureAwait(false);
			FailureText ??= errorText.Length > 0 ? errorText : null;
		}

		private void ReadFrames()
		{
			var frames = new RunnerFrameReader(process.Frames);
			while (frames.TryRead(out var kind, out var content))
			{
				switch (kind)
				{
					case RunnerFrameKind.Live:
						_Telemetry?.Publish(content);
						break;
					case RunnerFrameKind.Event:
						// Not with the live values: every page is told, whether it shows values or not.
						ReportDevice?.Invoke(Encoding.UTF8.GetString(content));
						break;
					case RunnerFrameKind.Status when RunnerMessage.FromContent(content) is { } message:
						HasSpoken = true;
						Follow(message);
						break;
				}
			}
		}

		private void Follow(RunnerMessage message)
		{
			switch (message)
			{
				case { Status: RunnerStatus.Released }:
					ReleasedEverything = true;
					Lent = OutputIds(Document);
					lock (_TelemetryGate)
					{
						// Until it runs again, if it ever does: the process that replaces it reports under the same name.
						_Telemetry?.Dispose();
						_Telemetry = null;
					}

					_Released?.TrySetResult(message.Text ?? "{}");
					break;
				case { Status: RunnerStatus.Yielding }:
					_Mode = message.Text;
					break;
				case { Status: RunnerStatus.Yielded }:
					ReleasedEverything = true;
					_Moved?.TrySetResult(message);
					break;
				case { Status: RunnerStatus.Regained or RunnerStatus.RegainFailed }:
					NoteTaken?.Invoke(message);
					_Moved?.TrySetResult(message);
					break;
				case { Status: RunnerStatus.Running }:
					ReleasedEverything = false;
					Lent = [];
					HasWritten?.Invoke(Held);
					OnRunning?.Invoke();
					if (Steering.IsPaused && Moved is not null)
					{
						// Before anybody hears that it runs. Whoever pauses it after that gets the answer without this.
						_Input.AskWhere();
					}

					_HasRun = true;
					_Started.TrySetResult();
					lock (_TelemetryGate)
					{
						_Telemetry = _IsOver || IsResting ? null : startTelemetry(_Input.Watch, null);
					}

					break;
				case { Status: RunnerStatus.Where }:
					lock (_TelemetryGate)
					{
						if (!Steering.IsPaused)
						{
							// It goes on already.
							break;
						}

						Handover = message.Text;
					}

					Rest(true);
					Moved?.Invoke();
					break;
				case { Status: RunnerStatus.WantsToStop or RunnerStatus.WantsOther }:
					EndWanted?.Invoke(message.Status == RunnerStatus.WantsOther ? message.Text : null);
					break;
				case { Status: RunnerStatus.PausedByButton or RunnerStatus.PauseButtonOff }:
					_IsPausedByButton = message.Status == RunnerStatus.PausedByButton;
					Moved?.Invoke();
					break;
				case { Status: RunnerStatus.ReloadFailed, Text: var text }:
					ReloadFailed?.Invoke(text ?? "The profile could not take its new state.");
					break;
				case { Status: RunnerStatus.Failed or RunnerStatus.OutputsTaken, Text: var text }:
					_WasRefused = message.Status == RunnerStatus.OutputsTaken;
					NoteTaken?.Invoke(message);
					HasClosedEverything();
					if (FailureText is null)
					{
						(FailureText, Obstacle) = (text, message.Obstacle);
					}

					break;
				case { Status: RunnerStatus.Stopped }:
					HasClosedEverything();
					break;
			}
		}

		/// <summary>It has closed its output devices, or never opened them. All that is left is its end, which can take long too.</summary>
		private void HasClosedEverything()
		{
			ReleasedEverything = true;
			Lent = OutputIds(Document);
		}

		private async Task<string> ReadErrorsAsync()
		{
			var lines = new Queue<string>();
			while (await process.Errors.ReadLineAsync().ConfigureAwait(false) is { } line)
			{
				Wrote?.Invoke(line);
				if (lines.Count == ErrorLinesToKeep)
				{
					lines.Dequeue();
				}

				lines.Enqueue(line);
			}

			return string.Join(Environment.NewLine, lines);
		}

		public required TimeSpan KillTimeout { get; init; }

		Task IWatchProcess.StopAsync() => EndAsync(_WatchStopTimeout, KillTimeout);

		/// <summary>Gets each line of its error output.</summary>
		public Action<string>? Wrote { get; init; }

		/// <summary>Gets what <see cref="ProfileSupervisor.EndWanted"/> says.</summary>
		public Action<string?>? EndWanted { get; init; }

		/// <summary>Gets what the process says about its devices.</summary>
		public Action<string>? ReportDevice { get; init; }

		public void Assign(string alias, Guid instanceGuid) => _Input.Assign(alias, instanceGuid);

		/// <summary>Whether this process can go on with what the profile's file says now.</summary>
		public Func<bool>? CanReload { get; set; }

		/// <summary>See <see cref="ProfileSupervisor.FixedPart"/>. Null for a watcher, which has <see cref="CanReload"/>.</summary>
		public string? FixedPart { get; set; }

		/// <summary>See <see cref="ProfileSupervisor.OutputsPart"/>. Null for a watcher.</summary>
		public string? OutputsPart { get; set; }

		/// <summary>The process goes on as it was, because the new state of the file couldn't be built.</summary>
		public Action<string>? ReloadFailed { get; set; }

		public bool TryReload()
		{
			try
			{
				if (CanReload?.Invoke() != true)
				{
					return false;
				}
			}
			catch (ProfileException)
			{
				return false;
			}

			Reload();
			return true;
		}

		public void Tune(CurveTune tune) => _Input.Tune(tune);
		public void Test(string? test) => _Input.Test(test);
		public void Send(string? send) => _Input.Send(send);

		/// <summary>Tells the process that its file has changed.</summary>
		public void Reload()
		{
			lock (_TelemetryGate)
			{
				if (_Telemetry is { } telemetry)
				{
					telemetry.Renew(_Input.Reload);
				}
				else
				{
					// It hasn't been asked for anything yet, and will be for the new state then.
					_Input.Reload();
				}
			}
		}

		private bool _IsOver;

		private void EndTelemetry()
		{
			lock (_TelemetryGate)
			{
				_IsOver = true;
				_Telemetry?.Dispose();
				_Telemetry = null;
			}
		}

		/// <summary>It can't be ended. For the editors it doesn't run anymore.</summary>
		public void GiveUp()
		{
			EndTelemetry();
			Interlocked.Exchange(ref _Claim, null)?.Dispose();
		}

		/// <summary>Asks the process to stop, kills it after <paramref name="patience"/>, and waits for its end.</summary>
		/// <param name="patience">For the process.</param>
		/// <param name="killPatience">For the system.</param>
		/// <returns>False if it is still there.</returns>
		public async Task<bool> EndAsync(TimeSpan patience, TimeSpan killPatience)
		{
			_Input.Stop();

			if (await Task.WhenAny(_Ended.Task, Task.Delay(patience)).ConfigureAwait(false) != _Ended.Task)
			{
				Kill();
				await Task.WhenAny(_Ended.Task, Task.Delay(killPatience)).ConfigureAwait(false);
			}

			return _Ended.Task.IsCompleted;
		}

		public void SetEnded()
		{
			_Started.TrySetResult();
			_Ended.TrySetResult();
		}

		private void Kill()
		{
			lock (_ProcessLock)
			{
				if (_Disposed)
				{
					return;
				}

				try
				{
					process.Kill();
					WasKilled = true;
				}
				catch (InvalidOperationException)
				{
					// It ended just now.
					WasKilled = true;
				}
				catch (System.ComponentModel.Win32Exception)
				{
					// The system refuses. If it was killed before, that still counts.
				}
			}
		}

		public void Dispose()
		{
			lock (_ProcessLock)
			{
				_Disposed = true;
				process.Dispose();
			}

			EndTelemetry();
			Interlocked.Exchange(ref _Claim, null)?.Dispose();
		}
	}
}
