using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

// Several profiles with a process each, of which one may send. The others are paused, and keep their state and every
// output device that the running one doesn't need (library design, section 6c "Paused").
//
// The order is always the same, and all of it happens under the gate of the supervisor: first everybody who has one of the
// needed devices is asked for it and says that it is paused and has given it up, or its process has ended. Only then the
// next one starts or goes on. So no answer that comes late, or never, can make two of them send.
//
// A paused profile that wants to go on first takes what nobody of us has. If another program has one of those, nobody else is
// asked for anything: a game would see how a device is given up and taken back, for nothing.
internal sealed partial class ProfileSupervisor
{
	/// <summary>A profile that made room for another one.</summary>
	/// <param name="Entry">Its file.</param>
	/// <param name="Document">What the file said last.</param>
	private sealed record KeptProfile(ProfileEntry Entry, ProfileDocument Document)
	{
		/// <summary>Null if its process had to end. Then another one is started for it when its turn comes.</summary>
		public RunningProfile? Process { get; init; }

		/// <summary>Where that one goes on. Null: at the beginning.</summary>
		public string? Handover { get; init; }

		/// <summary>Its process had to be ended before it said where it was, and that wasn't the beginning.</summary>
		public bool HasLostState { get; init; }
	}

	private readonly Lock _KeptGate = new();

	/// <summary>The one that ran last comes first.</summary>
	private ImmutableArray<KeptProfile> _Kept = [];

	/// <summary>How long a profile may take to pause and give its outputs up, or to take them back. It does that between two frames.</summary>
	internal TimeSpan LendTimeout { get; init; } = TimeSpan.FromSeconds(2);

	/// <summary>
	/// Whether a process can give an output device up and have the same one again. A uinput device is gone when it is closed,
	/// so on Linux a profile that has to make room says where it was and ends.
	/// </summary>
	internal bool CanLendOutputs { get; init; } = OperatingSystem.IsWindows();

	/// <summary>The profiles that are paused for another one, the one that ran last first. <see cref="Current"/> isn't one of them, also if it is paused.</summary>
	public ImmutableArray<ProfileEntry> Paused => [..Kept.Select(static kept => kept.Entry)];

	/// <summary>The profiles whose processes may have output devices open.</summary>
	public ImmutableArray<ProfileEntry> Open =>
	[
		.._Current is { } current ? [current.Entry] : (ReadOnlySpan<ProfileEntry>)[],
		..Kept.Where(static kept => kept.Process is not null).Select(static kept => kept.Entry),
	];

	/// <summary>A paused profile has lost its state, because its process had to be ended: a text for the user. Raised on any thread.</summary>
	public event Action<ProfileEntry, string>? StateLost;

	private ImmutableArray<KeptProfile> Kept
	{
		get
		{
			lock (_KeptGate)
			{
				return _Kept;
			}
		}
	}

	private KeptProfile? FindKept(ProfileEntry entry) => Kept.FirstOrDefault(kept => kept.Entry.IsSameAs(entry));

	/// <summary>The process of a profile, paused or not.</summary>
	private RunningProfile? FindProcess(string profileId) =>
		_Current is { } current && HasId(current.Entry, profileId) ? current : Kept.FirstOrDefault(kept => HasId(kept.Entry, profileId))?.Process;

	private static bool HasId(ProfileEntry entry, string profileId) => string.Equals(entry.Id, profileId, StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// Remembers a paused profile, unless its process has ended by itself in the meantime. One that is known already keeps its place:
	/// the first one is the one that ran last.
	/// </summary>
	/// <param name="profile">How it is from now on.</param>
	/// <param name="insteadOf">Its process, which is about to be ended.</param>
	private void Keep(KeptProfile profile, RunningProfile? insteadOf = null)
	{
		lock (_KeptGate)
		{
			if ((profile.Process ?? insteadOf) is { IsGone: true })
			{
				return;
			}

			_Kept = _Kept.FirstOrDefault(kept => kept.Entry.IsSameAs(profile.Entry)) is { } old ? _Kept.Replace(old, profile) : _Kept.Insert(0, profile);
		}
	}

	private void Forget(ProfileEntry entry)
	{
		lock (_KeptGate)
		{
			_Kept = _Kept.RemoveAll(kept => kept.Entry.IsSameAs(entry));
		}
	}

	private bool HasGone(RunningProfile process)
	{
		lock (_KeptGate)
		{
			return process.IsGone;
		}
	}

	/// <summary>Its process has ended, whoever ended it.</summary>
	/// <returns>Nobody expected that anymore, see <see cref="GiveUp"/>.</returns>
	private bool Forget(RunningProfile process)
	{
		lock (_KeptGate)
		{
			process.IsGone = true;
			if (process.HasRun && !process.ReleasedEverything)
			{
				// It has ended without a word.
				if (ReleaseButtons is not null)
				{
					_Left = _Left.Union(process.Held);
				}

				if (ReleaseExtensions is { } release && process is { Program: { } program, WithExtensionOutputs: { IsEmpty: false } documents })
				{
					_ReleasingExtensions = [.._ReleasingExtensions.Where(static task => !task.IsCompleted), Task.Run(() => release(program, documents))];
				}
			}

			_Kept = _Kept.RemoveAll(kept => kept.Process == process);
			var wasStuck = _Stuck.Contains(process);
			_Stuck = _Stuck.Remove(process);
			return wasStuck;
		}
	}

	/// <summary>
	/// Pauses the running profile and lets another one run: it goes on if it was paused before, and starts otherwise. The one
	/// that is paused keeps its process, and the output devices that the other one doesn't need.
	/// </summary>
	/// <returns>
	/// Why the profile can't run, although nothing is wrong with it: usually another program has one of its output devices. If it was
	/// paused, it stays so. This can be tried again; a process is only started for that if it has none. Null in every other case,
	/// also if it failed as <see cref="Failed"/> says.
	/// </returns>
	public Task<string?> PauseAndSwitchToAsync(ProfileEntry entry, RunSteering steering) =>
		SwitchAsync(entry, steering, keepsCurrent: true, Interlocked.Increment(ref _LastRequest), tried: []);

	public bool IsPaused(ProfileEntry entry) => FindKept(entry) is not null;

	/// <summary>What <see cref="TakenOutputsOf"/> says, by the path of the profile.</summary>
	private readonly ConcurrentDictionary<string, string> _Taken = new(StringComparer.OrdinalIgnoreCase);

	public string? TakenOutputsOf(ProfileEntry entry) => _Taken.GetValueOrDefault(entry.Path);

	/// <summary>What <see cref="ObstacleOf"/> says, by the path of the profile.</summary>
	private readonly ConcurrentDictionary<string, RunObstacle> _Obstacles = new(StringComparer.OrdinalIgnoreCase);

	public RunObstacle? ObstacleOf(ProfileEntry entry) => _Obstacles.GetValueOrDefault(entry.Path);

	private void NoteTaken(ProfileEntry entry, ProfileDocument document, RunnerMessage message)
	{
		if (message.TakenDevice is { } id)
		{
			_Taken[entry.Path] = OutputNames(document, [id]);
		}
		else
		{
			_Taken.TryRemove(entry.Path, out _);
		}
	}

	/// <summary>What the editor says about a paused profile. Nothing special for any other one.</summary>
	public PausedDetails DetailsOf(ProfileEntry entry)
	{
		if (_Current is { Steering.IsPaused: true } last && last.Entry.IsSameAs(entry))
		{
			return new(null, null, false, ModeOf(last.Document, last.Handover));
		}

		if (FindKept(entry) is not { } kept)
		{
			return default;
		}

		var document = kept.Process?.Document ?? kept.Document;
		var mode = kept.HasLostState ? null : ModeOf(document, kept.Process?.Handover ?? kept.Handover);
		return _Current is { } current && !current.Entry.IsSameAs(entry) && OutputIds(document).Intersect(current.Held) is { IsEmpty: false } taken
			? new(current.Entry.Id, OutputNames(document, taken), kept.HasLostState, mode)
			: new(null, null, kept.HasLostState, mode);
	}

	/// <summary>The mode in which a profile goes on: the one that it was in, or the nearest one below that is still there.</summary>
	private static string? ModeOf(ProfileDocument document, string? handover)
	{
		if (RunnerMessage.ToHandover(handover) is not { } known)
		{
			return null;
		}

		if (known.Layers is not { IsDefaultOrEmpty: false } layers)
		{
			// It was paused before its first frame, and begins when it goes on.
			return LayerDto.MainId;
		}

		return layers.LastOrDefault(id => (document.Layers ?? []).Any(layer => ProfileIds.Comparer.Equals(layer.Id, id))) ?? LayerDto.MainId;
	}

	/// <summary>A paused process can't go on, or not with the file. Another one goes on from where it was.</summary>
	private async Task EndForAnotherAsync(RunningProfile process, ProfileEntry entry, ProfileDocument document, TimeSpan patience)
	{
		// Noted before it ends, so that the profile keeps its place among the paused ones.
		process.StopRequested = true;
		Keep(new(entry, document) { Handover = process.Handover }, insteadOf: process);
		await EndAsync(process, patience).ConfigureAwait(false);
	}

	/// <summary>Stops one profile, running or paused. The others stay as they are.</summary>
	public async Task StopAsync(ProfileEntry entry)
	{
		Interlocked.Increment(ref _LastRequest);
		await _Gate.WaitAsync().ConfigureAwait(false);
		try
		{
			if (_Current is { } current && current.Entry.IsSameAs(entry))
			{
				await StopCurrentAsync().ConfigureAwait(false);
			}
			else if (FindKept(entry) is { } kept)
			{
				await StopAsync(kept).ConfigureAwait(false);
			}

			await GiveBackAsync().ConfigureAwait(false);
		}
		finally
		{
			LeaveGate();
		}
	}

	/// <summary>Stops the running profile and every paused one.</summary>
	public async Task StopAllAsync()
	{
		Interlocked.Increment(ref _LastRequest);
		await _Gate.WaitAsync().ConfigureAwait(false);
		try
		{
			await Task.WhenAll([StopCurrentAsync(), ..Kept.Select(StopAsync)]).ConfigureAwait(false);
		}
		finally
		{
			LeaveGate();
		}
	}

	private volatile bool _HasEnded;

	/// <summary>Completes with that, for whoever waits for a process that is starting.</summary>
	private readonly TaskCompletionSource _EndAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);

	/// <summary>Stops every profile for good: what was asked for before and waits for its turn doesn't start anymore either.</summary>
	public async Task EndAsync()
	{
		_HasEnded = true;
		_EndAsked.TrySetResult();
		await StopAllAsync().ConfigureAwait(false);
		await CleaningOf(null).ConfigureAwait(false);
	}

	private async Task StopAsync(KeptProfile kept)
	{
		if (kept.Process is { } process)
		{
			process.StopRequested = true;
			await EndAsync(process, StopTimeout).ConfigureAwait(false);
			return;
		}

		Forget(kept.Entry);
		Changed?.Invoke();
		RestartWatcher(kept.Document.Id);
	}

	/// <summary>Makes sure that nobody else sends, and that nobody else has one of these output devices.</summary>
	/// <param name="needed">What the next profile opens.</param>
	/// <param name="current">The one that runs. It pauses in any case. Null if none does.</param>
	/// <param name="next">The next profile itself, if it is a paused one.</param>
	private Task MakeRoomAsync(ImmutableHashSet<uint> needed, RunningProfile? current, KeptProfile? next)
	{
		IEnumerable<RunningProfile> asked =
		[
			..current is null ? [] : (ReadOnlySpan<RunningProfile>)[current],
			..Kept.Where(kept => !ReferenceEquals(kept, next)).Select(static kept => kept.Process).OfType<RunningProfile>().Where(process => process.Held.Overlaps(needed)),
		];
		return Task.WhenAll(asked.Select(process => LendAsync(process, process.Held.Intersect(needed))));
	}

	/// <summary>Completes when the process is paused and has given these output devices up, or when it has ended.</summary>
	private async Task LendAsync(RunningProfile process, ImmutableHashSet<uint> ids)
	{
		var hasAnswered = await process.LendAsync(ids, LendTimeout).ConfigureAwait(false);
		if (hasAnswered && (ids.IsEmpty || CanLendOutputs))
		{
			Interlocked.CompareExchange(ref _Current, null, process);
			Keep(new(process.Entry, process.Document) { Process = process });
			return;
		}

		if (!hasAnswered && process.Ended.IsCompleted)
		{
			// Whoever follows it has said so.
			return;
		}

		// Without an answer nobody knows what it does, so it must not get any further. Its keys are released before this goes on.
		process.StopRequested = true;
		var hasLostState = !hasAnswered && process.Handover is null && !(process.Mode is { } mode && ProfileIds.IsMain(mode));
		Keep(new(process.Entry, process.Document) { Handover = process.Handover, HasLostState = hasLostState }, insteadOf: process);
		if (await EndAsync(process, hasAnswered ? StopTimeout : TimeSpan.Zero).ConfigureAwait(false) && !hasAnswered)
		{
			Tell(process.Entry, WhyEnded(process.Entry.Name, process.Document, ids, process.Mode, keepsState: process.Handover is not null));
		}
	}

	/// <summary>
	/// The paused profiles have again what nobody else of us has now, the one that ran last first: a game then sees what they
	/// say about their outputs while they are paused. They stay paused.
	/// </summary>
	/// <param name="except">One that has just tried in vain.</param>
	private async Task GiveBackAsync(ProfileEntry? except = null)
	{
		foreach (var process in Kept.Select(static kept => kept.Process).OfType<RunningProfile>())
		{
			// If another program has one of them now, it is asked for again when the profile goes on.
			if (NobodyHas(process) is not { IsEmpty: false } ids || process.Entry.IsSameAs(except))
			{
				continue;
			}

			await CleaningOf(ids).ConfigureAwait(false);
			if (await process.TakeBackAsync(ids, goesOnAs: null, LendTimeout).ConfigureAwait(false) is null)
			{
				await EndSilentAsync(process).ConfigureAwait(false);
			}
		}
	}

	/// <summary>What the process gave up, and no other process of us has now.</summary>
	private ImmutableHashSet<uint> NobodyHas(RunningProfile process)
	{
		IEnumerable<RunningProfile?> all = [_Current, ..Kept.Select(static kept => kept.Process), ..Stuck];
		return process.Lent.Except(all.OfType<RunningProfile>().Where(other => other != process).SelectMany(static other => other.Held));
	}

	/// <summary>The running profile has ended by itself, so nobody needs its outputs anymore.</summary>
	private async Task GiveBackLaterAsync()
	{
		await _Gate.WaitAsync().ConfigureAwait(false);
		try
		{
			await GiveBackAsync().ConfigureAwait(false);
		}
		finally
		{
			LeaveGate();
		}
	}

	/// <summary>A paused process doesn't answer. It has said before where it was, so another one can go on from there.</summary>
	private Task EndSilentAsync(RunningProfile process) =>
		process.Ended.IsCompleted ? Task.CompletedTask : EndForAnotherAsync(process, process.Entry, process.Document, TimeSpan.Zero);

	private enum GoingOn
	{
		/// <summary>It has what it asked for.</summary>
		Ready,

		/// <summary>It is still paused, because it can't have its outputs.</summary>
		Refused,

		/// <summary>It has ended by itself, and that was said.</summary>
		Crashed,

		/// <summary>The profile needs another process.</summary>
		Ended,
	}

	/// <summary>Lets a paused process have output devices again.</summary>
	/// <param name="process">Which one.</param>
	/// <param name="ids">Nobody of us has them anymore.</param>
	/// <param name="goesOnAs">Null: it stays paused. Otherwise nobody else may be running.</param>
	private async Task<(GoingOn How, string? Obstacle)> RegainAsync(RunningProfile process, ImmutableHashSet<uint> ids, RunSteering? goesOnAs)
	{
		await CleaningOf(ids).ConfigureAwait(false);
		var answer = await process.TakeBackAsync(ids, goesOnAs, LendTimeout).ConfigureAwait(false);
		switch (answer?.Status)
		{
			case RunnerStatus.Regained:
				return (GoingOn.Ready, null);
			case RunnerStatus.RegainFailed:
				return (GoingOn.Refused, answer.Text ?? "Its outputs are in use.");
			default:
				if (process.Ended.IsCompleted)
				{
					return (GoingOn.Crashed, null);
				}

				await EndSilentAsync(process).ConfigureAwait(false);
				return (GoingOn.Ended, null);
		}
	}

	/// <summary>Lets a paused process go on, with what its file says now. Everything it needs has been given up by the others.</summary>
	/// <param name="process">Which one.</param>
	/// <param name="entry">Its profile.</param>
	/// <param name="file">Null: it goes on as it is.</param>
	/// <param name="steering">How it goes on.</param>
	private async Task<(GoingOn How, string? Obstacle)> GoOnAsync(RunningProfile process, ProfileEntry entry, FileNow? file, RunSteering steering)
	{
		if (file is not null && process.FixedPart != FixedPart(entry, file.Profile, file.Host))
		{
			await EndForAnotherAsync(process, entry, file.Profile.Document, StopTimeout).ConfigureAwait(false);
			return (GoingOn.Ended, null);
		}

		// With a new file it reads that first, and stays paused until then.
		var hasNews = file is not null && process.FileState != FileState(file.Profile);
		if (await RegainAsync(process, process.Lent, hasNews || steering.IsPaused ? null : steering).ConfigureAwait(false) is not (GoingOn.Ready, _) and var refused)
		{
			return refused;
		}

		if (file is not null)
		{
			TakeFile(process, file);
		}

		Forget(entry);
		_Current = process;
		_Next = null;
		process.Steer(steering);
		if (HasGone(process))
		{
			// It ended before it was the current one, so nobody has taken it away again.
			Interlocked.CompareExchange(ref _Current, null, process);
		}

		Changed?.Invoke();
		return (GoingOn.Ready, null);
	}

	/// <summary>Tells the process that its file has changed, if it has.</summary>
	private static void TakeFile(RunningProfile process, FileNow file)
	{
		var state = FileState(file.Profile);
		if (process.FileState != state)
		{
			process.Take(file.Profile, file.Host.Kinds, state);
		}
	}

	/// <summary>Changes with everything that a process reads for its profile, also with the devices of the library.</summary>
	private static string FileState(LoadedProfile profile)
	{
		var devices = new DeviceFileDocument { FormatVersion = 0, FileKind = DeviceFileDocument.DevicesFileKind, Devices = profile.Devices };
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ProfileJson.Write(profile.Document) + ProfileJson.Write(devices))));
	}

	private static ImmutableHashSet<uint> OutputIds(ProfileDocument document) => [..(document.Outputs?.Values ?? []).Select(static output => output.DeviceId)];

	/// <summary>For a sentence: "VJoy1 and VJoy2".</summary>
	private static string OutputNames(ProfileDocument document, ImmutableHashSet<uint> ids)
	{
		string[] names = [..(document.Outputs?.Values ?? []).Where(output => ids.Contains(output.DeviceId)).OrderBy(static output => output.DeviceId)
			.Select(static output => output.Name ?? $"vJoy {output.DeviceId}")];
		return names.Length switch
		{
			0 => "its outputs",
			1 => names[0],
			_ => $"{string.Join(", ", names[..^1])} and {names[^1]}",
		};
	}

	/// <summary>What the user is told about a profile whose process had to be ended, because it didn't answer.</summary>
	/// <param name="name">The profile.</param>
	/// <param name="document">What its process has read.</param>
	/// <param name="ids">The output devices that it was asked for.</param>
	/// <param name="mode">The id of the mode it was in. Null if nobody knows.</param>
	/// <param name="keepsState">It had said where it was, so nothing is lost.</param>
	internal static string WhyEnded(string name, ProfileDocument document, ImmutableHashSet<uint> ids, string? mode, bool keepsState)
	{
		var text = $"“{name}” didn’t let go of {OutputNames(document, ids)} and was ended.";
		if (keepsState || (mode is not null && ProfileIds.IsMain(mode)))
		{
			return text;
		}

		var start = $"{text} It goes on in {NameOf(LayerDto.MainId)}";
		return mode is null ? start + "." : $"{start}, not in {NameOf(mode)}.";

		string NameOf(string id) => (document.Layers ?? []).FirstOrDefault(layer => ProfileIds.Comparer.Equals(layer.Id, id))?.Name ?? (ProfileIds.IsMain(id) ? "Main" : id);
	}
}
