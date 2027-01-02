namespace SharpSticks.Profiles;

/// <summary>What has changed in the profile folder since the last look, other than by the app itself.</summary>
public sealed record FolderChanges
{
	public static FolderChanges None { get; } = new();

	/// <summary>Profiles with another text than before. Each has a new revision.</summary>
	public ImmutableArray<string> Changed { get; init; } = [];

	/// <summary>Profiles whose file is gone. One that can't be read right now is not among them.</summary>
	public ImmutableArray<string> Removed { get; init; } = [];

	/// <summary>Profiles whose file was broken and can be read again, with the same text as before or another one.</summary>
	public ImmutableArray<string> Repaired { get; init; } = [];

	/// <summary>The list of profiles is another one: files appeared or disappeared, or have other names.</summary>
	public bool IsListChanged { get; init; }

	/// <summary>The names of shared device files that are others than before, new or gone. Each has a new revision.</summary>
	public ImmutableArray<string> DeviceFiles { get; init; } = [];
}

/// <summary>
/// The open editors of one app. They tell each other what they change, so that none shows an old
/// state (library design, "Keeping several editors in step").
/// </summary>
/// <remarks>
/// Whoever changes a profile's stored text, its branches or a draft holds <see cref="Gate"/> from the look at the
/// current state to the last event. So all editors get the events in the order of the changes.
/// </remarks>
public sealed partial class EditorSessions
{
	private readonly List<EditorSession> _Open = [];
	private readonly Dictionary<string, long> _Serials = new(ProfileIds.Comparer);

	/// <summary>
	/// They begin with the time, so that they are higher than all that this app gave before it was started again: a page that
	/// stayed open takes only a higher one for news.
	/// </summary>
	private readonly long _FirstSerial;
	private long _LastSerial;

	public EditorSessions() => _FirstSerial = _LastSerial = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

	private int _LastNumber;

	internal Lock Gate { get; } = new();

	/// <summary>What the programs make of the profiles, for the list that every editor gets. Null where nothing starts by itself.</summary>
	internal IProfilePrograms? Programs { get; set; }

	/// <summary>
	/// The file of this profile is another one without an Apply: another program has changed it, or edits were saved. Or a
	/// script was imported again on a branch that doesn't run.
	/// Raised on any thread, and must not take long.
	/// </summary>
	public event Action<string>? FileChanged;

	/// <summary>A profile was added or removed by another program. Raised on any thread, and must not take long.</summary>
	public event Action? ListChanged;

	/// <summary>Null in tests, and until the app has made one.</summary>
	internal ProfileSaver? Saver { get; set; }

	/// <summary>The branches that were edited here since the app was started, or since another program has changed them.</summary>
	private readonly HashSet<string> _Edited = new(ProfileIds.Comparer);

	/// <summary>Whether the state of the branch comes from somewhere else. Asked before an edit, so it doesn't anymore after that. Under the gate.</summary>
	internal bool TakeNews(string key) => _Edited.Add(key);

	/// <summary>What the last library.join has done, so that it can be taken back. Under the gate.</summary>
	internal EditorSession.JoinedLibrary? Joined { get; set; }

	/// <summary>The number of the first library.join. Another one each time the app starts, because a page that stays open still has the old ones.</summary>
	internal int FirstJoin { get; } = Random.Shared.Next(1, 1_000_000_000);

	/// <summary>
	/// While library.join or library.unjoin changes the profiles: its number, which every event about them has. For a page this is one step
	/// of all profiles, and not one of each. Under the gate.
	/// </summary>
	internal (int Number, bool IsUndone)? Joining { get; set; }

	/// <summary>Edits were written to the profile's file.</summary>
	internal void NoteFile(string profileId) => FileChanged?.Invoke(profileId);

	/// <summary>Looks for files that another program has changed, and tells every editor.</summary>
	public void NoticeFiles(IProfileStore store)
	{
		lock (Gate)
		{
			var changes = store.Refresh();
			foreach (var profileId in changes.Changed)
			{
				_Edited.RemoveWhere(key => key.StartsWith(profileId + "/", StringComparison.OrdinalIgnoreCase));
				try
				{
					EditorSession.TellFileChanged(this, store, profileId);
				}
				catch (ProfileException)
				{
					// Changed once more just now, to something that can't be read. The next look finds what comes of it.
				}

				FileChanged?.Invoke(profileId);
			}

			if (changes.IsListChanged || !changes.Removed.IsEmpty)
			{
				EditorSession.TellList(this, store, null, changes.Removed);
				ListChanged?.Invoke();
			}

			foreach (var profileId in changes.Repaired)
			{
				// What was edited while nothing could be stored in the file.
				Saver?.SettleSoon(profileId);
			}

			foreach (var name in changes.DeviceFiles)
			{
				EditorSession.TellDeviceFile(this, store, name, null);
			}

			NoticeDefaults(store);
		}
	}

	/// <returns>The number that names the session in events.</returns>
	internal int Join(EditorSession session)
	{
		lock (Gate)
		{
			_Open.Add(session);
			return ++_LastNumber;
		}
	}

	internal void Leave(EditorSession session)
	{
		lock (Gate)
		{
			_Open.Remove(session);
			Show(session, null);
		}
	}

	/// <summary>The session shows this branch now, or none. Those that show the same one hear of it.</summary>
	/// <returns>How many others show it.</returns>
	internal int Show(EditorSession session, (string ProfileId, string Branch)? shown)
	{
		lock (Gate)
		{
			var before = session.Shown;
			session.Shown = shown;
			if (before is { } left && !IsSame(left, shown))
			{
				TellCount(left, session);
			}

			return shown is { } now ? TellCount(now, session) : 0;
		}
	}

	private static bool IsSame((string ProfileId, string Branch) one, (string ProfileId, string Branch)? other) =>
		other is { } some && ProfileIds.Comparer.Equals(one.ProfileId, some.ProfileId) && one.Branch == some.Branch;

	private int TellCount((string ProfileId, string Branch) shown, EditorSession except)
	{
		var showing = _Open.Where(session => IsSame(shown, session.Shown)).ToList();
		foreach (var session in showing)
		{
			if (session != except)
			{
				session.TellOthers(shown, showing.Count - 1);
			}
		}

		return showing.Count(session => session != except);
	}

	/// <summary>Which state of a branch this is. It grows with every change of the stored text or the draft.</summary>
	internal long Serial(string key) => _Serials.GetValueOrDefault(key, _FirstSerial);

	/// <summary>The branch was changed. Under the gate.</summary>
	internal long Count(string key) => _Serials[key] = ++_LastSerial;

	/// <summary>Every session but the one that has done it. Under the gate.</summary>
	internal IEnumerable<EditorSession> Others(EditorSession? by) => _Open.Where(session => session != by);
}
