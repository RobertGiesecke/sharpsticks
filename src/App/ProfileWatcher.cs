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
/// Decides which profile is watched, so that the editor has live values of a profile that doesn't run.
/// There is at most one: the first that an editor wants values of, until no editor wants them any more.
/// </summary>
/// <remarks>
/// One loop does all the starting and stopping. Everybody else only leaves word of what has changed, so
/// no order of events can start two. A watcher that can't start or ends by itself is no error to report:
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
	private readonly List<TaskCompletionSource> _Waiting = [];
	private bool _IsOver;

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
				_Waiting.Add(isFree);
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

	/// <summary>Takes note of what has changed since the last time.</summary>
	/// <returns>Whether the process that watches now has to end because of it.</returns>
	private bool IsOutdated((string ProfileId, IWatchProcess Process)? current)
	{
		lock (_Gate)
		{
			// Without a process, the next one reads the file anyway.
			var hasChanged = current is { } running && _Changed.Contains(running.ProfileId);
			_Changed.Clear();
			if (!hasChanged || current!.Value.Process.Ended.IsCompleted)
			{
				return hasChanged;
			}
		}

		try
		{
			return !current!.Value.Process.TryReload();
		}
		catch (Exception exception)
		{
			// As in TryStart. A new process may do better.
			Console.Error.WriteLine($"Can't watch the new state of '{current!.Value.ProfileId}': {exception.Message}");
			return true;
		}
	}

	private async Task RunAsync()
	{
		(string ProfileId, IWatchProcess Process)? current = null;
		long? unwantedSince = null;
		var answered = new List<TaskCompletionSource>();
		while (true)
		{
			var isOutdated = IsOutdated(current);
			var wanted = _Telemetry.Wanted;
			string? next;
			bool mustStop, isOver;
			lock (_Gate)
			{
				if (current is { Process.Ended.IsCompleted: true } ended)
				{
					// With a newer file it may do better.
					if (!isOutdated)
					{
						_Failures[ended.ProfileId] = Stopwatch.GetTimestamp();
					}

					current = null;
				}

				isOver = _IsOver;
				answered.AddRange(_Waiting);
				_Waiting.Clear();

				var isWanted = current is { } watched && wanted.Contains(watched.ProfileId, StringComparer.OrdinalIgnoreCase);
				mustStop = isOver || isOutdated || current is { } claimed && _Claims.ContainsKey(claimed.ProfileId);
				if (current is not null && isWanted && !mustStop)
				{
					next = null;
					unwantedSince = null;
				}
				else
				{
					next = isOver ? null : wanted.FirstOrDefault(CanStart);
				}
			}

			var wait = Timeout.InfiniteTimeSpan;
			if (current is { } old && (mustStop || next is not null || HasLingered(out wait)))
			{
				await old.Process.StopAsync().ConfigureAwait(false);
				current = null;
				// Stopping takes a moment, in which everything may have changed.
				continue;
			}

			if (current is null && next is not null)
			{
				unwantedSince = null;
				if (TryStart(next) is { } process)
				{
					current = (next, process);
					_ = process.Ended.ContinueWith(_ => Wake(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
				}
				else
				{
					lock (_Gate)
					{
						_Failures[next] = Stopwatch.GetTimestamp();
					}

					// Another one may be wanted as well.
					continue;
				}
			}

			foreach (var waiting in answered)
			{
				waiting.SetResult();
			}

			answered.Clear();
			if (isOver)
			{
				return;
			}

			await _News.WaitAsync(wait).ConfigureAwait(false);
		}

		// Under the lock.
		bool CanStart(string profileId) =>
			!_Claims.ContainsKey(profileId)
			&& (!_Failures.TryGetValue(profileId, out var failedAt) || Stopwatch.GetElapsedTime(failedAt) >= RetryAfter);

		// Only asked if there is one, and nothing else to watch.
		bool HasLingered(out TimeSpan rest)
		{
			rest = Timeout.InfiniteTimeSpan;
			if (_Telemetry.Wanted.Contains(current!.Value.ProfileId, StringComparer.OrdinalIgnoreCase))
			{
				return false;
			}

			unwantedSince ??= Stopwatch.GetTimestamp();
			var left = Linger - Stopwatch.GetElapsedTime(unwantedSince.Value);
			if (left <= TimeSpan.Zero)
			{
				return true;
			}

			// Rounded up, or the last part of a millisecond would be spent in a busy loop.
			rest = TimeSpan.FromMilliseconds(Math.Ceiling(left.TotalMilliseconds));
			return false;
		}
	}

	/// <summary>Ends the watcher and waits for that.</summary>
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
