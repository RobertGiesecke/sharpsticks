// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

// What an editor sees of a paused profile. Its process reads nothing while it is paused, so another one that only watches shows
// what is pressed, in the mode in which the profile is paused. That one is only there while an editor shows the profile.
internal sealed partial class ProfileSupervisor
{
	/// <summary>How long a profile is paused before it is watched. Whoever is back at once doesn't start a process with that.</summary>
	internal TimeSpan WatchPausedAfter { get; init; } = TimeSpan.FromSeconds(1);

	private Task<IDisposable?> ClaimAsync(string profileId)
	{
		return _Watcher is { } watcher ? Claim(watcher) : Task.FromResult<IDisposable?>(null);

		async Task<IDisposable?> Claim(ProfileWatcher from) => await from.ClaimAsync(profileId).ConfigureAwait(false);
	}

	/// <summary>Where a paused profile is, for the process that watches it.</summary>
	/// <param name="key">What the editors ask for. A branch of its own is never paused.</param>
	/// <returns>Null if it isn't paused. "{}" if it goes on at its beginning.</returns>
	private string? PausedAt(string key)
	{
		if (WatchKey.Split(key) is not (var profileId, null))
		{
			return null;
		}

		if (_Current is { } current && HasId(current.Entry, profileId))
		{
			return current.IsResting ? current.Handover ?? "{}" : null;
		}

		return Kept.FirstOrDefault(kept => HasId(kept.Entry, profileId)) is { } found ? found.Process?.Handover ?? found.Handover ?? "{}" : null;
	}

	private sealed partial class RunningProfile
	{
		/// <summary>Keeps the profile from being watched again. Null for a watcher, and if there are none.</summary>
		public Func<Task<IDisposable>>? ClaimAgain { get; init; }

		public TimeSpan RestAfter { get; init; }

		/// <summary>It has said where it is.</summary>
		public Action? Moved { get; init; }

		/// <summary>It is paused, and its values come from a watcher if anybody wants them.</summary>
		public bool IsResting { get; private set; }

		/// <summary>Of the file that it has read, if it isn't the present one.</summary>
		private int? _Revision;

		/// <summary>One at a time: it takes a moment until a watcher has ended.</summary>
		private readonly SemaphoreSlim _RestGate = new(1, 1);

		/// <summary>Counts the changes that were asked for. Only the newest one happens.</summary>
		private int _RestTurn;

		/// <summary>The editors get its values from a watcher, or from itself again. Nothing waits for that.</summary>
		private void Rest(bool rests)
		{
			if (ClaimAgain is { } claimAgain)
			{
				_ = RestAsync(rests, Interlocked.Increment(ref _RestTurn), claimAgain);
			}
		}

		private async Task RestAsync(bool rests, int turn, Func<Task<IDisposable>> claimAgain)
		{
			if (rests)
			{
				await Task.Delay(RestAfter).ConfigureAwait(false);
			}

			await _RestGate.WaitAsync().ConfigureAwait(false);
			try
			{
				if (turn != Volatile.Read(ref _RestTurn))
				{
					return;
				}

				if (rests)
				{
					lock (_TelemetryGate)
					{
						if (_IsOver)
						{
							return;
						}

						IsResting = true;
						_Revision = _Telemetry?.Revision ?? _Revision;
						_Telemetry?.Dispose();
						_Telemetry = null;
					}

					Interlocked.Exchange(ref _Claim, null)?.Dispose();
				}
				else if (IsResting)
				{
					// It has no output device, so the profile goes on beside it until it has ended.
					var claim = _Claim is null ? await claimAgain().ConfigureAwait(false) : null;
					lock (_TelemetryGate)
					{
						if (_IsOver)
						{
							claim?.Dispose();
							return;
						}

						_Claim ??= claim;
						if (turn == Volatile.Read(ref _RestTurn))
						{
							IsResting = false;
							_Telemetry = startTelemetry(_Input.Watch, _Revision);
						}
					}
				}
			}
			finally
			{
				_RestGate.Release();
			}
		}

		/// <summary>It stays as it is, resting or not, until it is steered again or says anew that it runs.</summary>
		/// <returns>Whether it rests.</returns>
		public async Task<bool> StayAsync()
		{
			Interlocked.Increment(ref _RestTurn);
			await _RestGate.WaitAsync().ConfigureAwait(false);
			_RestGate.Release();
			return IsResting;
		}
	}
}
