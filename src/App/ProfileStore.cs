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

	public ImmutableArray<StoredProfile> List()
	{
		var runningPath = running()?.Path;
		return
		[
			..Readable().Select(entry => new StoredProfile
			{
				Id = entry.Id!,
				Name = entry.Name,
				File = Path.GetFileName(entry.Path),
				IsRunning = string.Equals(entry.Path, runningPath, StringComparison.OrdinalIgnoreCase),
			}),
		];
	}

	public string? Read(string profileId)
	{
		if (Find(profileId) is not { } entry)
		{
			return null;
		}

		try
		{
			return SafeRead.Text(entry.Path);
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
			return ProfileJson.ParseDevices(SafeRead.Text(Path.Combine(catalog.Folder, name)));
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable("deviceFile", exception);
		}
	}

	private readonly Lock _Gate = new();
	private readonly Dictionary<string, int> _Revisions = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>A profile's file as the store has read or written it last.</summary>
	/// <param name="IsReadable">False while it is broken. The rest is then from before.</param>
	private sealed record KnownFile(string Path, string Name, string Text, bool IsReadable = true)
	{
		/// <summary>Whether both are the same line in the list of profiles.</summary>
		public bool IsListedAs(KnownFile other) => Path == other.Path && Name == other.Name && IsReadable == other.IsReadable;
	}

	// Null until the first Refresh. What the files were like before that is not known.
	private Dictionary<string, KnownFile>? _Known;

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
		foreach (var entry in Readable())
		{
			now.TryAdd(entry.Id!, new(entry.Path, entry.Name, SafeRead.Text(entry.Path)));
		}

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
				now[id] = file with { IsReadable = false };
			}
			else
			{
				removed.Add(id);
			}
		}

		var changed = ImmutableArray.CreateBuilder<string>();
		var isListChanged = removed.Count > 0;
		foreach (var (id, file) in now)
		{
			var old = before.GetValueOrDefault(id);
			isListChanged |= old?.IsListedAs(file) != true;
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
		return new() { Changed = changed.ToImmutable(), Removed = removed.ToImmutable(), IsListChanged = isListChanged };
	}

	/// <summary>The store has written this file itself. Under the gate.</summary>
	private void Remember(string path, string json)
	{
		if (_Known is not null && ProfileCatalog.ReadEntry(path) is { IsReadable: true, Id: { } id } entry)
		{
			_Known[id] = new(path, entry.Name, json);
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
					var path = Path.Combine(catalog.Folder, ProfileFileName.For(name, number));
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

	// The lock is for two pages that save the same draft. It also keeps a reader off a file that is being replaced.
	public string? ReadDraft(string profileId, string branch)
	{
		try
		{
			lock (_Gate)
			{
				var path = DraftPath(profileId, branch);
				return File.Exists(path) ? File.ReadAllText(path) : null;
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
				SafeWrite.Replace(DraftPath(profileId, branch), text);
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

	/// <summary>The profile's file, for starting it.</summary>
	public ProfileEntry? Find(string profileId) =>
		Readable().FirstOrDefault(entry => string.Equals(entry.Id, profileId, StringComparison.OrdinalIgnoreCase));

	private string VersionFolder(string profileId) => Path.Combine(catalog.Folder, "versions", SafeName(profileId));

	private string VersionPath(string profileId, DateTimeOffset savedAt) => VersionPath(profileId, StoredVersion.NameFor(savedAt));
	private string VersionPath(string profileId, string version) => Path.Combine(VersionFolder(profileId), version + ".json");

	// Next to the versions. Its name is no time, so it is not listed as one.
	private string DraftPath(string profileId, string branch) =>
		Path.Combine(VersionFolder(profileId), branch == BranchList.MainId ? "draft.json" : $"draft-{SafeName(branch)}.json");

	// An id from a file may contain anything; a folder name may not.
	private static string SafeName(string id) =>
		string.Concat(id.Select(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_')) is { Length: > 0 } name
			? name
			: "_";

	//TODO: two files with the same id. The design starts neither and offers a new id; here the first one wins.
	private IEnumerable<ProfileEntry> Readable() =>
		catalog.Read().Where(static entry => entry is { IsReadable: true, Id: not null });

	private static ProfileException Unreadable(string path, Exception exception) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error,
		Code = "file.unreadable",
		Path = path,
		Message = exception.Message,
	});
}
