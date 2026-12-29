namespace SharpSticks.Profiles;

/// <summary>
/// Saves what no page is there to save: edits that were held back while the profile ran or its code was built, and
/// a version once the user has paused. One for the whole app, whether or not an editor is open.
/// </summary>
public sealed class ProfileSaver : IDisposable
{
	/// <summary>After this long without an edit, the profile is kept as a version.</summary>
	public static readonly TimeSpan Pause = TimeSpan.FromMinutes(10);

	private readonly IProfileStore _Store;
	private readonly EditorServices _Services;

	/// <summary>Does the work as any editor would. It has no page, so nobody ever greets it.</summary>
	private readonly EditorSession _Editor;

	/// <summary>How long closing waits for what is being saved. A build that doesn't end must not keep the app open.</summary>
	private static readonly TimeSpan _LongestClose = TimeSpan.FromSeconds(5);

	private readonly CancellationTokenSource _Closed = new();

	/// <summary>One for each piece of work on another thread, and one until <see cref="Dispose"/>.</summary>
	private readonly CountdownEvent _Work = new(1);

	private readonly Lock _Gate = new();

	/// <summary>The profiles that are being looked at. True if something has changed again in the meantime.</summary>
	private readonly Dictionary<string, bool> _Settling = new(ProfileIds.Comparer);

	private readonly Dictionary<(string ProfileId, string Branch), ITimer> _Pauses = [];

	// Held while the list of what runs is compared, so that two changes in a row are seen in their order.
	private readonly Lock _StatusGate = new();
	private HashSet<string> _Running;

	public ProfileSaver(IProfileStore store, EditorServices services)
	{
		(_Store, _Services) = (store, services);
		_Editor = new(store, EditorSession.NewToken()) { Services = services };
		_Running = Running();
		services.Sessions.Saver = this;
		if (services.Status is { } status)
		{
			status.Changed += OnStatus;
		}

		if (services.Builds is { } builds)
		{
			builds.Changed += OnBuild;
		}

		// The app can have ended while a profile ran.
		foreach (var profile in store.List())
		{
			SettleSoon(profile.Id);
		}
	}

	private HashSet<string> Running() => _Store.List().Where(static profile => profile.IsRunning).Select(static profile => profile.Id).ToHashSet(ProfileIds.Comparer);

	// On another thread: whoever starts and stops profiles must not wait for files.
	private void OnStatus()
	{
		if (_Work.TryAddCount())
		{
			_ = Task.Run(LookAtStatus);
		}
	}

	private void LookAtStatus()
	{
		try
		{
			lock (_StatusGate)
			{
				var before = _Running;
				_Running = Running();
				foreach (var profileId in _Running.Except(before, ProfileIds.Comparer))
				{
					_Editor.NoteStart(profileId);
				}

				// All that don't run, and not only those that ran at the last look: a profile that was started and
				// stopped since then looks as if nothing had happened, and its edits would stay a draft.
				foreach (var profile in _Store.List())
				{
					if (!_Running.Contains(profile.Id))
					{
						SettleSoon(profile.Id);
					}
				}
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProfileException)
		{
			Console.Error.WriteLine($"Can't save after a profile has started or stopped: {exception.Message}");
		}
		finally
		{
			_Work.Signal();
		}
	}

	private void OnBuild(CustomBuildReport report)
	{
		if (report.State.Status == CustomBuildStatus.Ok)
		{
			SettleSoon(report.ProfileId);
		}
	}

	/// <summary>Edits of this profile may be able to become the profile now.</summary>
	internal void SettleSoon(string profileId)
	{
		lock (_Gate)
		{
			if (_Closed.IsCancellationRequested)
			{
				return;
			}

			if (!_Settling.TryAdd(profileId, false))
			{
				_Settling[profileId] = true;
				return;
			}

			// Can't have ended: closing cancels under this lock first.
			_Work.AddCount();
		}

		_ = Task.Run(() => SettleAsync(profileId));
	}

	private async Task SettleAsync(string profileId)
	{
		while (true)
		{
			try
			{
				await _Editor.SettleAsync(profileId, _Closed.Token).ConfigureAwait(false);
			}
			catch (Exception exception) when (exception is ProfileException or OperationCanceledException)
			{
				// Its code doesn't build, or the app ends. The edits stay a draft, and the editor says why.
			}
			// Nobody waits for this task. Without the message, the edits would just never arrive.
			catch (Exception exception)
			{
				Console.Error.WriteLine($"Can't save '{profileId}': {exception.Message}");
			}

			lock (_Gate)
			{
				if (!_Settling[profileId])
				{
					_Settling.Remove(profileId);
					_Work.Signal();
					return;
				}

				_Settling[profileId] = false;
			}
		}
	}

	/// <summary>The branch was edited just now, so its <see cref="Pause"/> starts again.</summary>
	internal void NoteEdit(string profileId, string branch)
	{
		var key = (profileId, branch);
		lock (_Gate)
		{
			if (_Closed.IsCancellationRequested)
			{
				return;
			}

			if (_Pauses.TryGetValue(key, out var pause))
			{
				pause.Change(Pause, Timeout.InfiniteTimeSpan);
			}
			else
			{
				_Pauses[key] = _Services.Clock.CreateTimer(_ => OnPause(profileId, branch), null, Pause, Timeout.InfiniteTimeSpan);
			}
		}
	}

	private void OnPause(string profileId, string branch)
	{
		lock (_Gate)
		{
			if (_Pauses.Remove((profileId, branch), out var pause))
			{
				pause.Dispose();
			}
		}

		try
		{
			_Editor.KeepIdle(profileId, branch);
		}
		// This is a timer: an exception would end the app. The branch or the profile may be gone by now.
		catch (Exception exception)
		{
			Console.Error.WriteLine($"Can't keep a version of '{profileId}': {exception.Message}");
		}
	}

	public void Dispose()
	{
		if (_Services.Status is { } status)
		{
			status.Changed -= OnStatus;
		}

		if (_Services.Builds is { } builds)
		{
			builds.Changed -= OnBuild;
		}

		lock (_Gate)
		{
			if (_Closed.IsCancellationRequested)
			{
				return;
			}

			_Closed.Cancel();
			foreach (var pause in _Pauses.Values)
			{
				pause.Dispose();
			}

			_Pauses.Clear();
		}

		// Else the app would end in the middle of writing a file.
		_Work.Signal();
		_Work.Wait(_LongestClose);
		_Editor.Dispose();
	}
}
