using System.Collections.Immutable;
using System.Diagnostics;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>A process that reads a profile's inputs without any output.</summary>
internal interface IWatchProcess
{
	/// <summary>Completes when the process is gone, whoever ended it.</summary>
	Task Ended { get; }

	/// <summary>
	/// The profile's file is another one now. Lets the process go on with that, so that the values don't pause. False if
	/// it can't: then it has to be started again.
	/// </summary>
	bool TryReload();

	/// <summary>Ends it and waits for that.</summary>
	Task StopAsync();
}

/// <summary>
/// Watches the profiles that an editor wants live values of while they don't run, each in a process of its own.
/// </summary>
/// <remarks>
/// One loop does all the starting and stopping. Everybody else only leaves word of what has changed, so
/// no order of events can start two for a profile. The loop waits for no process to end, so that one that takes
/// its time holds up no other profile. A watcher that can't start or ends by itself is no error to report:
/// the page shows the problems of a profile, and nobody asked for a watcher by name.
/// </remarks>
internal sealed class ProfileWatcher : IAsyncDisposable
{
	private static readonly TimeSpan _ClaimTimeout = TimeSpan.FromSeconds(5);

	private readonly TelemetryHub _Telemetry;
	private readonly Func<string, IWatchProcess?> _Start;
	private readonly Lock _Gate = new();
	private readonly SemaphoreSlim _News = new(0);
	private readonly Task _Loop;

	/// <summary>By profile id, how often. A profile that restarts is claimed again before the old claim ends.</summary>
	private readonly Dictionary<string, int> _Claims = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>By profile id, when.</summary>
	private readonly Dictionary<string, long> _Failures = new(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _Changed = new(StringComparer.OrdinalIgnoreCase);
	private readonly List<(string ProfileId, TaskCompletionSource IsFree)> _Waiting = [];
	private bool _IsOver;

	/// <summary>One process. Only the loop uses it.</summary>
	private sealed class Watched(string profileId, IWatchProcess process)
	{
		public string ProfileId => profileId;
		public IWatchProcess Process => process;

		/// <summary>Null while an editor wants its values.</summary>
		public long? UnwantedSince { get; set; }

		/// <summary>It was told to end. Until it has, there is no other one for the profile.</summary>
		public bool IsEnding { get; set; }
	}

	/// <param name="telemetry">Knows what the editors want.</param>
	/// <param name="start">Starts watching a profile. Null if it can't.</param>
	public ProfileWatcher(TelemetryHub telemetry, Func<string, IWatchProcess?> start)
	{
		_Telemetry = telemetry;
		_Start = start;
		telemetry.SubscriptionsChanged += Wake;
		_Loop = Task.Run(RunAsync);
	}

	/// <summary>How long a watcher goes on without an editor. A page that is loaded again is back within that.</summary>
	public TimeSpan Linger { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>
	/// The most processes at a time, not counting those that are ending. If editors want more profiles, those that were
	/// asked for last are watched.
	/// </summary>
	public int Limit { get; init; } = 8;

	/// <summary>
	/// After a failure, a new subscription tries again only after this. A page subscribes with each
	/// scrolling, and each try is a process.
	/// </summary>
	public TimeSpan RetryAfter { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>
	/// The profile is about to run for real. Completes when nothing watches it any more, and nothing will
	/// until the result is disposed.
	/// </summary>
	public async Task<IDisposable> ClaimAsync(string profileId)
	{
		var isFree = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		lock (_Gate)
		{
			_Claims[profileId] = _Claims.GetValueOrDefault(profileId) + 1;
			if (_IsOver)
			{
				isFree.SetResult();
			}
			else
			{
				_Waiting.Add((profileId, isFree));
			}
		}

		Wake();
		try
		{
			await isFree.Task.WaitAsync(_ClaimTimeout).ConfigureAwait(false);
		}
		catch (TimeoutException)
		{
			// A watcher holds no output device, so the profile can run beside one that refuses to end.
		}

		return new Claim(this, profileId);
	}

	/// <summary>The profile's file is another one now. The process is only started again if it can't go on with that.</summary>
	public void Restart(string profileId)
	{
		lock (_Gate)
		{
			_Changed.Add(profileId);
			_Failures.Remove(profileId);
		}

		Wake();
	}

	private void Release(string profileId)
	{
		lock (_Gate)
		{
			if (--_Claims[profileId] == 0)
			{
				_Claims.Remove(profileId);
			}

			_Failures.Remove(profileId);
		}

		Wake();
	}

	private void Wake() => _News.Release();

	private IWatchProcess? TryStart(string profileId)
	{
		try
		{
			return _Start(profileId);
		}
		// Whatever it is, the loop has to go on: starting a profile for real waits for it.
		catch (Exception exception)
		{
			Console.Error.WriteLine($"Can't watch '{profileId}': {exception.Message}");
			return null;
		}
	}

	/// <summary>Lets the process go on with the new state of its profile's file.</summary>
	/// <returns>False if it can't. Then another process has to.</returns>
	private static bool TryReload(Watched watched)
	{
		try
		{
			return watched.Process.TryReload();
		}
		catch (Exception exception)
		{
			// As in TryStart. A new process may do better.
			Console.Error.WriteLine($"Can't watch the new state of '{watched.ProfileId}': {exception.Message}");
			return false;
		}
	}

	private static void End(Watched watched)
	{
		if (watched.IsEnding)
		{
			return;
		}

		watched.IsEnding = true;
		// Its end wakes the loop, see Follow.
		_ = watched.Process.StopAsync();
	}

	private void Follow(IWatchProcess process) =>
		_ = process.Ended.ContinueWith(_ => Wake(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

	private async Task RunAsync()
	{
		var all = new Dictionary<string, Watched>(StringComparer.OrdinalIgnoreCase);
		var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var waiting = new List<(string ProfileId, TaskCompletionSource IsFree)>();
		while (true)
		{
			// Those that were asked for last come first.
			var asked = _Telemetry.Wanted;
			ImmutableArray<string> wanted;
			ImmutableArray<Watched> claimed;
			bool isOver;
			lock (_Gate)
			{
				isOver = _IsOver;
				changed.Clear();
				changed.UnionWith(_Changed);
				_Changed.Clear();
				foreach (var profileId in changed)
				{
					// The file may have changed while the one before it was tried.
					_Failures.Remove(profileId);
				}

				waiting.AddRange(_Waiting);
				_Waiting.Clear();

				foreach (var watched in all.Values.Where(static watched => watched.Process.Ended.IsCompleted).ToArray())
				{
					all.Remove(watched.ProfileId);
					// With a newer file it may do better.
					if (!watched.IsEnding && !changed.Contains(watched.ProfileId))
					{
						_Failures[watched.ProfileId] = Stopwatch.GetTimestamp();
					}
				}

				wanted = isOver ? [] : [..asked.Where(CanBeWatched).Take(Limit)];
				claimed = [..all.Values.Where(watched => isOver || _Claims.ContainsKey(watched.ProfileId))];
			}

			foreach (var watched in claimed)
			{
				End(watched);
			}

			foreach (var watched in all.Values.Where(watched => !watched.IsEnding && changed.Contains(watched.ProfileId)))
			{
				if (!TryReload(watched))
				{
					End(watched);
				}
			}

			var hasFailed = false;
			foreach (var profileId in wanted.Where(profileId => !all.ContainsKey(profileId)))
			{
				if (TryStart(profileId) is { } process)
				{
					all.Add(profileId, new(profileId, process));
					Follow(process);
				}
				else
				{
					hasFailed = true;
					lock (_Gate)
					{
						_Failures[profileId] = Stopwatch.GetTimestamp();
					}
				}
			}

			// Nothing starts for a profile that is claimed, so what is gone now stays gone.
			foreach (var claim in waiting.Where(claim => !all.ContainsKey(claim.ProfileId)))
			{
				claim.IsFree.TrySetResult();
			}

			waiting.RemoveAll(static claim => claim.IsFree.Task.IsCompleted);
			if (isOver && all.Count == 0)
			{
				return;
			}

			// Only now that the others have started: one that can't start needs no place, and what is wanted is another list then.
			if (!hasFailed)
			{
				EndUnwanted(asked, wanted, out var wait);
				await _News.WaitAsync(wait).ConfigureAwait(false);
			}
		}

		// Under the lock.
		bool CanBeWatched(string profileId) =>
			!_Claims.ContainsKey(profileId)
			&& (all.ContainsKey(profileId) || !_Failures.TryGetValue(profileId, out var failedAt) || Stopwatch.GetElapsedTime(failedAt) >= RetryAfter);

		// Those that no editor has wanted for long enough, and those whose place another one needs.
		void EndUnwanted(ImmutableArray<string> asked, ImmutableArray<string> wanted, out TimeSpan rest)
		{
			rest = Timeout.InfiniteTimeSpan;
			var places = Limit - wanted.Length;
			foreach (var watched in all.Values.Where(static watched => !watched.IsEnding))
			{
				if (!asked.Contains(watched.ProfileId, StringComparer.OrdinalIgnoreCase))
				{
					watched.UnwantedSince ??= Stopwatch.GetTimestamp();
					continue;
				}

				watched.UnwantedSince = null;
				if (!wanted.Contains(watched.ProfileId, StringComparer.OrdinalIgnoreCase))
				{
					End(watched);
				}
			}

			foreach (var watched in all.Values.Where(static watched => !watched.IsEnding && watched.UnwantedSince is not null)
				         .OrderByDescending(static watched => watched.UnwantedSince))
			{
				var left = Linger - Stopwatch.GetElapsedTime(watched.UnwantedSince!.Value);
				if (places-- <= 0 || left <= TimeSpan.Zero)
				{
					End(watched);
				}
				else if (rest == Timeout.InfiniteTimeSpan || left < rest)
				{
					// Rounded up, or the last part of a millisecond would be spent in a busy loop.
					rest = TimeSpan.FromMilliseconds(Math.Ceiling(left.TotalMilliseconds));
				}
			}
		}
	}

	/// <summary>Ends all of them and waits for that.</summary>
	public async ValueTask DisposeAsync()
	{
		_Telemetry.SubscriptionsChanged -= Wake;
		lock (_Gate)
		{
			_IsOver = true;
		}

		Wake();
		await _Loop.ConfigureAwait(false);
	}

	private sealed class Claim(ProfileWatcher watcher, string profileId) : IDisposable
	{
		private int _IsDisposed;

		public void Dispose()
		{
			if (Interlocked.Exchange(ref _IsDisposed, 1) == 0)
			{
				watcher.Release(profileId);
			}
		}
	}
}
