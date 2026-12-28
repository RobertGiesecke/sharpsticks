using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>The profile folder as the editor sees it: by profile id, never by path.</summary>
internal sealed class ProfileStore(ProfileCatalog catalog, Func<ProfileEntry?> running) : IProfileStore
{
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
			return File.ReadAllText(entry.Path);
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
			return ProfileJson.ParseDevices(File.ReadAllText(Path.Combine(catalog.Folder, name)));
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable("deviceFile", exception);
		}
	}

	private readonly Lock _Gate = new();
	private readonly Dictionary<string, int> _Revisions = new(StringComparer.OrdinalIgnoreCase);

	// Counted from the start of the app. A file changed by another program is not noticed yet.
	public int Revision(string profileId)
	{
		lock (_Gate)
		{
			return _Revisions.GetValueOrDefault(profileId, 1);
		}
	}

	public int Write(string profileId, string json)
	{
		if (Find(profileId) is not { } entry)
		{
			throw Unreadable(string.Empty, new FileNotFoundException($"There is no profile '{profileId}'."));
		}

		try
		{
			lock (_Gate)
			{
				//TODO: names, branches and the limit of kept versions (library design, section 6c).
				Directory.CreateDirectory(VersionFolder(profileId));
				var now = DateTimeOffset.UtcNow;
				KeepOldState(profileId, entry.Path, now);

				// Kept first: if this fails, the profile is still the old one.
				var version = VersionPath(profileId, now);
				File.WriteAllText(version, json);
				try
				{
					// Written next to the file and moved over it, so that a crash leaves one of the two whole.
					var temporary = entry.Path + ".new";
					File.WriteAllText(temporary, json);
					File.Move(temporary, entry.Path, overwrite: true);
				}
				catch
				{
					// It was never applied, so it is no version.
					File.Delete(version);
					throw;
				}

				return _Revisions[profileId] = _Revisions.GetValueOrDefault(profileId, 1) + 1;
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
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
						// Moving refuses to replace a file, also one that appeared just now.
						File.Move(temporary, path);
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

	/// <summary>
	/// Keeps what is about to be replaced, unless it is the newest version already. It isn't before
	/// the first Apply, or if the file was changed by hand.
	/// </summary>
	private void KeepOldState(string profileId, string path, DateTimeOffset now)
	{
		if (Versions(profileId).MaxBy(static version => version.SavedAt) is { } newest
		    && ReadVersion(profileId, newest) == File.ReadAllText(path))
		{
			return;
		}

		// The time has to sort before the Apply, and no other version may be overwritten.
		var saved = VersionPath(profileId, File.GetLastWriteTimeUtc(path));
		if (File.GetLastWriteTimeUtc(path) > now.UtcDateTime.AddMilliseconds(-1) || File.Exists(saved))
		{
			saved = VersionPath(profileId, now.AddMilliseconds(-1));
		}

		File.Copy(path, saved, overwrite: true);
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
	public string? ReadDraft(string profileId)
	{
		try
		{
			lock (_Gate)
			{
				var path = DraftPath(profileId);
				return File.Exists(path) ? File.ReadAllText(path) : null;
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}

	public void WriteDraft(string profileId, string text)
	{
		try
		{
			lock (_Gate)
			{
				Directory.CreateDirectory(VersionFolder(profileId));
				var path = DraftPath(profileId);
				var temporary = path + ".new";
				File.WriteAllText(temporary, text);
				File.Move(temporary, path, overwrite: true);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}

	public void DeleteDraft(string profileId)
	{
		try
		{
			lock (_Gate)
			{
				var path = DraftPath(profileId);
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

	private string VersionPath(string profileId, DateTimeOffset savedAt) =>
		Path.Combine(VersionFolder(profileId), StoredVersion.NameFor(savedAt) + ".json");

	// Next to the versions. Its name is no time, so it is not listed as one.
	private string DraftPath(string profileId) => Path.Combine(VersionFolder(profileId), "draft.json");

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
