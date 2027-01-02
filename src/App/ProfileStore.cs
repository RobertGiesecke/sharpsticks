using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>The profile folder as the editor sees it: by profile id, never by path.</summary>
internal sealed partial class ProfileStore(ProfileCatalog catalog, Func<ProfileEntry?> running) : IProfileStore
{
	/// <summary>
	/// See <see cref="IExtensionPackages.GlobalsOf"/>. Asked for each version that is kept. Null where nothing is known of
	/// extensions.
	/// </summary>
	public Func<string, ImmutableArray<PackageDto>?>? GlobalsOf { get; set; }

	/// <summary>The pictures of devices, which the profiles and their versions name. Null where nothing keeps them.</summary>
	public PictureFiles? Pictures { get; set; }

	/// <summary>
	/// A version is what runs from now on: the id of the profile, the name of the version, and its text. Raised under the
	/// gate, so whoever listens only takes note of it.
	/// </summary>
	public event Action<string, string, string>? Applied;

	/// <summary>Versions of this profile were deleted. Raised under the gate too.</summary>
	public event Action<string>? VersionsGone;

	/// <summary>The profiles that are paused while another one runs. Their edits wait for Apply too. Null where nothing is paused.</summary>
	public Func<ImmutableArray<ProfileEntry>>? Paused { get; init; }

	/// <summary>The files of the profiles that run or are paused.</summary>
	private HashSet<string> OpenPaths()
	{
		var paths = (Paused?.Invoke() ?? []).Select(static entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
		if (running() is { } entry)
		{
			paths.Add(entry.Path);
		}

		return paths;
	}

	public ImmutableArray<StoredProfile> List()
	{
		var open = OpenPaths();
		lock (_Gate)
		{
			// Everybody who hears that a profile was started asks for this list.
			NoteStart();
		}

		return
		[
			// The first of several files with one id stands for it, as in Find.
			..Readable().GroupBy(static entry => entry.Id!, StringComparer.OrdinalIgnoreCase).Select(group => new StoredProfile
			{
				Id = group.First().Id!,
				Name = group.First().Name,
				File = Path.GetFileName(group.First().Path),
				IsRunning = group.Any(entry => open.Contains(entry.Path)),
				Twins = [..group.Skip(1).Select(static entry => Path.GetFileName(entry.Path))],
				Programs = group.First().Activation?.Programs ?? [],
			}),
		];
	}

	public ImmutableArray<UnreadableProfile> Unreadable() => Unreadable(catalog.Read());

	private static ImmutableArray<UnreadableProfile> Unreadable(ImmutableArray<ProfileEntry> entries)
	{
		// A copy of a file that was damaged has the id of the good one. Its own name is left then.
		var taken = entries.Select(static entry => entry.Id ?? entry.Unreadable?.ProfileId).OfType<string>().CountBy(static id => id, StringComparer.OrdinalIgnoreCase)
			.Where(static found => found.Value > 1).Select(static found => found.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
		return
		[
			// The name of a device file says what it is, also while nobody can read it. The Devices tab tells of that one.
			..entries.Select(static entry => entry.Unreadable).OfType<UnreadableProfile>().Where(static file => !IsNamedAsDeviceFile(file.File))
				.Select(file => file.ProfileId is { } id && taken.Contains(id) ? file with { ProfileId = null } : file),
		];
	}

	public void GiveNewId(string file, string newId)
	{
		try
		{
			lock (_Gate)
			{
				// Only a file that the catalog lists, so never another path.
				var entry = Readable().FirstOrDefault(entry => entry.HasTwin && string.Equals(Path.GetFileName(entry.Path), file, StringComparison.OrdinalIgnoreCase))
				            ?? throw new ProfileException(new ProfileProblem
				            {
					            Severity = ProblemSeverity.Error, Code = "profile.single", Path = string.Empty, Message = $"No other file has the id of {file} anymore.",
				            });
				SafeWrite.Replace(entry.Path, ProfileJson.Write(ProfileJson.Parse(catalog.Texts.Read(entry.Path)) with { Id = newId }) + "\n");
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}

	public string? Read(string profileId)
	{
		if (Find(profileId) is not { } entry)
		{
			return null;
		}

		try
		{
			return catalog.Texts.Read(entry.Path);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}

	// LoadedProfile has already refused names with a path in them.
	public DeviceFileDocument ReadDeviceFile(string name)
	{
		try
		{
			return ProfileJson.ParseDevices(catalog.Texts.Read(Path.Combine(catalog.Folder, name)));
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable("deviceFile", exception);
		}
	}

	/// <summary>A state of a profile, with what it has beside its file.</summary>
	/// <exception cref="ProfileException">It can't be read.</exception>
	public LoadedProfile ReadState(string json) =>
		LoadedProfile.FromDocument(ProfileJson.Parse(json), ReadDeviceFile) with { SoundFolder = Path.Combine(catalog.Folder, ProfileSounds.Folder) };

	private readonly Lock _Gate = new();
	private readonly Dictionary<string, int> _Revisions = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>A profile's file as the store has read or written it last.</summary>
	/// <param name="IsReadable">False while it is broken. The rest is then from before.</param>
	private sealed record KnownFile(string Path, string Name, string Text, bool IsReadable = true)
	{
		/// <summary>Whether both are the same line in the list of profiles.</summary>
		public bool IsListedAs(KnownFile other) => Path == other.Path && Name == other.Name && IsReadable == other.IsReadable && HasTwin == other.HasTwin;

		public bool HasTwin { get; init; }

		/// <summary>When it was found to be broken, as a timestamp of the clock.</summary>
		public long? BrokenSince { get; init; }

		/// <summary>While it is broken: there is a version with <see cref="Text"/>, or there can be none.</summary>
		public bool IsKept { get; init; }
	}

	// Null until the first Refresh. What the files were like before that is not known.
	private Dictionary<string, KnownFile>? _Known;

	/// <summary>As they were at the last <see cref="Refresh"/>.</summary>
	private ImmutableArray<UnreadableProfile> _Unreadable = [];

	public bool HasToLookAgain
	{
		get
		{
			lock (_Gate)
			{
				return _Unreadable.Any(static file => file.Kind == UnreadableKind.NoAccess) || _Known?.Values.Any(static file => file is { IsReadable: false, IsKept: false }) == true;
			}
		}
	}

	// Counted from the start of the app.
	public int Revision(string profileId)
	{
		lock (_Gate)
		{
			return _Revisions.GetValueOrDefault(profileId, 1);
		}
	}

	public FolderChanges Refresh()
	{
		try
		{
			lock (_Gate)
			{
				return RefreshNow();
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Whatever it is, the next look finds it.
			return FolderChanges.None;
		}
	}

	private FolderChanges RefreshNow()
	{
		var now = new Dictionary<string, KnownFile>(StringComparer.OrdinalIgnoreCase);
		var entries = catalog.Read();
		foreach (var entry in Readable(entries))
		{
			now.TryAdd(entry.Id!, new(entry.Path, entry.Name, catalog.Texts.Read(entry.Path)) { HasTwin = entry.HasTwin });
		}

		var deviceFiles = RefreshDeviceFiles();
		var unreadable = Unreadable(entries);
		var isListChanged = !unreadable.SequenceEqual(_Unreadable);
		_Unreadable = unreadable;
		if (_Known is not { } before)
		{
			_Known = now;
			return FolderChanges.None;
		}

		var removed = ImmutableArray.CreateBuilder<string>();
		foreach (var (id, file) in before)
		{
			if (now.ContainsKey(id))
			{
				continue;
			}

			// Half written, or broken by hand: it is still that profile. Another profile in the file is not.
			if (File.Exists(file.Path) && !now.Values.Any(other => string.Equals(other.Path, file.Path, StringComparison.OrdinalIgnoreCase)))
			{
				var broken = KeepLast(id, file);
				isListChanged |= broken.IsKept && !file.IsKept;
				now[id] = broken;
			}
			else
			{
				removed.Add(id);
			}
		}

		var changed = ImmutableArray.CreateBuilder<string>();
		var repaired = ImmutableArray.CreateBuilder<string>();
		isListChanged |= removed.Count > 0;
		foreach (var (id, file) in now)
		{
			var old = before.GetValueOrDefault(id);
			isListChanged |= old?.IsListedAs(file) != true;
			if (old is { IsReadable: false } && file.IsReadable)
			{
				repaired.Add(id);
			}

			if (old?.Text != file.Text)
			{
				// Also for a new file: the same id may have been here before, with another text.
				_Revisions[id] = _Revisions.GetValueOrDefault(id, 1) + 1;
				if (old is not null)
				{
					changed.Add(id);
				}
			}
		}

		_Known = now;
		return new() { Changed = changed.ToImmutable(), Removed = removed.ToImmutable(), Repaired = repaired.ToImmutable(), IsListChanged = isListChanged, DeviceFiles = deviceFiles };
	}

	/// <summary>The store has written this file itself. Under the gate.</summary>
	private void Remember(string path, string json)
	{
		// Not read again: a virus scanner may hold the new file just now, and the next look would then take it for somebody else's.
		if (_Known is not null && ProfileCatalog.Entry(path, json) is { IsReadable: true, Id: { } id } entry)
		{
			_Known[id] = new(path, entry.Name, json) { HasTwin = _Known.GetValueOrDefault(id)?.HasTwin == true };
		}
	}

	public int Write(string profileId, string json) => WriteBranch(profileId, null, json);

	/// <param name="branch">Null for the one that runs.</param>
	public int WriteBranch(string profileId, string? branch, string json) => Change(profileId, path =>
	{
		Directory.CreateDirectory(VersionFolder(profileId));
		var before = ReadBranches(profileId);
		var target = before.Find(branch ?? before.Open) ?? throw NoBranch(branch!);
		var list = KeepOldState(profileId, path, before);

		// Kept first: if this fails, the profile is still the old one.
		var version = NewVersion(profileId);
		list = Keep(profileId, list, version, target.Id, json, null);
		int revision;
		try
		{
			WriteBranches(profileId, list.With(list.Find(target.Id)! with { Applied = version }) with { Open = target.Id });
			revision = Replace(profileId, path, json);
		}
		catch
		{
			// It was never applied, so it is no version.
			WriteBranches(profileId, before);
			File.Delete(VersionPath(profileId, version));
			throw;
		}

		Thin(profileId);
		Applied?.Invoke(profileId, version, json);
		return revision;
	});

	public int Save(string profileId, string json) => Change(profileId, path => Replace(profileId, path, json));

	public DateTime? SavedAt(string profileId) => Find(profileId) is { } entry ? File.GetLastWriteTimeUtc(entry.Path) : null;

	/// <summary>The profile's file gets another text. Under the gate.</summary>
	/// <returns>The new revision.</returns>
	private int Replace(string profileId, string path, string json)
	{
		SafeWrite.Replace(path, json);
		Remember(path, json);
		return _Revisions[profileId] = _Revisions.GetValueOrDefault(profileId, 1) + 1;
	}

	public void Create(string name, string json)
	{
		try
		{
			catalog.EnsureFolder();

			// Written under a name that the list ignores and then moved, so that no half file is ever a profile.
			var temporary = Path.Combine(catalog.Folder, $"{Guid.NewGuid():N}.new");
			File.WriteAllText(temporary, json);
			try
			{
				for (var number = 1;; number++)
				{
					var file = ProfileFileName.For(name, number);
					var path = Path.Combine(catalog.Folder, file);
					if (IsTaken(file))
					{
						continue;
					}

					try
					{
						lock (_Gate)
						{
							// Moving refuses to replace a file, also one that appeared just now.
							File.Move(temporary, path);
							Remember(path, json);
						}

						return;
					}
					catch (IOException) when (Path.Exists(path))
					{
						// Another profile has this name. The next one gets a number.
					}
				}
			}
			catch
			{
				File.Delete(temporary);
				throw;
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}

	public ImmutableArray<StoredVersion> Versions(string profileId)
	{
		var folder = VersionFolder(profileId);
		try
		{
			// Files with other names were not made by Write and are left alone.
			return Directory.Exists(folder)
				?
				[
					..Directory.EnumerateFiles(folder, "*.json")
						.Select(static path => StoredVersion.Parse(Path.GetFileNameWithoutExtension(path)))
						.OfType<StoredVersion>(),
				]
				: [];
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}

	/// <summary>See <see cref="CustomBuilds.NewestWithoutRecord"/>. Also looks at the versions of profiles that are gone, which can come back.</summary>
	/// <exception cref="ProfileException">A list of versions can't be read.</exception>
	public DateTimeOffset? NewestWithoutGlobals()
	{
		try
		{
			lock (_Gate)
			{
				var folder = Path.Combine(catalog.Folder, "versions");
				DateTimeOffset?[] times =
				[
					..(Directory.Exists(folder) ? Directory.EnumerateDirectories(folder) : []).Select(static path => Path.GetFileName(path)).Select(name =>
					{
						var known = ReadBranches(name).Versions;
						return Versions(name).OrderByDescending(static version => version.SavedAt)
							.FirstOrDefault(version => known.GetValueOrDefault(version.Version)?.Globals is null
							                           && CustomBuilds.NamesCustomTypes(File.ReadAllText(VersionPath(name, version.Version))))?.SavedAt;
					}),
				];
				return times.Max();
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}

	public string? ReadVersion(string profileId, StoredVersion version)
	{
		try
		{
			return File.ReadAllText(VersionPath(profileId, version.SavedAt));
		}
		catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
		{
			return null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}

	/// <summary>The files of drafts that couldn't be read, so that a page was opened without what is in them. Under the gate.</summary>
	private readonly HashSet<string> _UnseenDrafts = new(StringComparer.Ordinal);

	// The lock is for two pages that save the same draft. It also keeps a reader off a file that is being replaced.
	public string? ReadDraft(string profileId, string branch)
	{
		try
		{
			lock (_Gate)
			{
				var path = DraftPath(profileId, branch);
				try
				{
					return SafeRead.TextOrNull(path);
				}
				catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
				{
					_UnseenDrafts.Add(path);
					throw;
				}
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}

	public void WriteDraft(string profileId, string branch, string text)
	{
		try
		{
			lock (_Gate)
			{
				Directory.CreateDirectory(VersionFolder(profileId));
				var path = DraftPath(profileId, branch);
				KeepUnseenDraft(profileId, path, text);
				SafeWrite.Replace(path, text);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}

	public void DeleteDraft(string profileId, string branch)
	{
		try
		{
			lock (_Gate)
			{
				var path = DraftPath(profileId, branch);
				KeepUnseenDraft(profileId, path, null);
				if (File.Exists(path))
				{
					File.Delete(path);
				}
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}

	/// <summary>
	/// The edits in a draft that can't be read, or couldn't when a page asked for it, may be all that is left of them, so the file is
	/// kept beside the new one. Under the gate.
	/// </summary>
	/// <param name="next">What takes its place. If that is the same, no copy is needed. Null for nothing.</param>
	private void KeepUnseenDraft(string profileId, string path, string? next)
	{
		string? text;
		try
		{
			text = SafeRead.TextOrNull(path);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// It may be possible to rename it all the same. If not, the edit isn't saved, and the page says so.
			text = string.Empty;
		}

		if (text is not null && (EditorSession.ParseDraft(text, profileId) is not { } draft || _UnseenDrafts.Contains(path) && !IsSame(draft.Document)))
		{
			SafeWrite.KeepAside(path, path);
		}

		_UnseenDrafts.Remove(path);

		bool IsSame(ProfileDocument document) => next is not null && EditorSession.ParseDraft(next, profileId) is { } other && ProfileJson.Write(other.Document) == ProfileJson.Write(document);
	}

	/// <summary>The profile's file, for starting it.</summary>
	public ProfileEntry? Find(string profileId) =>
		Readable().FirstOrDefault(entry => string.Equals(entry.Id, profileId, StringComparison.OrdinalIgnoreCase));

	/// <summary>The file with what is stored, for watching it.</summary>
	/// <param name="key">A <see cref="WatchKey"/>.</param>
	public ProfileEntry? FindWatched(string key)
	{
		var (profileId, branch) = WatchKey.Split(key);
		var entry = Find(profileId);
		var list = Branches(profileId);
		if (entry is null || branch is null || branch == list.Open)
		{
			return entry;
		}

		return list.Find(branch)?.State is { } state && StoredVersion.Parse(state) is { } version && VersionPath(profileId, version.SavedAt) is var path && File.Exists(path)
			? entry with { Path = path, DeviceFolder = catalog.Folder }
			: null;
	}

	private string VersionFolder(string profileId) => Path.Combine(catalog.Folder, "versions", SafeName(profileId));

	private string VersionPath(string profileId, DateTimeOffset savedAt) => VersionPath(profileId, StoredVersion.NameFor(savedAt));
	private string VersionPath(string profileId, string version) => Path.Combine(VersionFolder(profileId), version + ".json");

	// Next to the versions. Its name is no time, so it is not listed as one.
	private string DraftPath(string profileId, string branch) =>
		Path.Combine(VersionFolder(profileId), branch == BranchList.MainId ? "draft.json" : $"draft-{SafeName(branch)}.json");

	// An id from a file may contain anything; a folder name may not.
	internal static string SafeName(string id) =>
		string.Concat(id.Select(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_')) is { Length: > 0 } name
			? name
			: "_";

	private IEnumerable<ProfileEntry> Readable() => Readable(catalog.Read());
	private static IEnumerable<ProfileEntry> Readable(ImmutableArray<ProfileEntry> entries) => entries.Where(static entry => entry is { IsReadable: true, Id: not null });

	private static ProfileException Unreadable(string path, Exception exception) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error,
		Code = "file.unreadable",
		Path = path,
		Message = exception.Message,
	});
}
