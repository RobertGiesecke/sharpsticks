using SharpSticks.Profiles;

namespace SharpSticks.App;

// Copies of the device files, for the library of this PC. Every profile depends on that one file, and no version of a profile has it.
internal sealed partial class ProfileStore
{
	/// <summary>
	/// A folder of its own, so that nothing takes a copy for a device file. They end in .json all the same: the pictures that
	/// only a copy names are kept for it, see <see cref="PictureFiles.CleanUp"/>.
	/// </summary>
	private const string CopiesFolderName = "library-copies";

	private const int KeptCopies = 10;

	/// <summary>For the days of the copies.</summary>
	public TimeProvider Clock { get; init; } = TimeProvider.System;

	/// <summary>Another device file than the usual one has a folder in it, so that nothing takes the copy of one for that of another.</summary>
	private string CopiesFolder(string name) => string.Equals(name, DeviceLibrary.FileName, StringComparison.OrdinalIgnoreCase)
		? Path.Combine(catalog.Folder, CopiesFolderName)
		: Path.Combine(catalog.Folder, CopiesFolderName, name);

	private string CopyPath(string name, StoredVersion copy) => Path.Combine(CopiesFolder(name), copy.Version + ".json");

	/// <summary>The newest first. A file with another name is no copy, such as one that couldn't be read.</summary>
	private List<StoredVersion> Copies(string name) => !Directory.Exists(CopiesFolder(name)) ? []
		: [..Directory.EnumerateFiles(CopiesFolder(name), "*.json").Select(static path => StoredVersion.Parse(Path.GetFileNameWithoutExtension(path))).OfType<StoredVersion>().OrderByDescending(static copy => copy.SavedAt)];

	/// <summary>
	/// A device file becomes another one. What it was is kept before the first change of a day, and whenever it is lost. Under the
	/// gate.
	/// </summary>
	/// <param name="was">Null if there was none.</param>
	/// <param name="isLost">The file is gone or can't be read anymore, so this is the last that is known of it.</param>
	private void KeepCopy(string name, string? was, bool isLost)
	{
		if (was is null || !IsReadableLibrary(was))
		{
			return;
		}

		try
		{
			var now = Clock.GetUtcNow();
			var copies = Copies(name);
			var today = copies.Where(copy => DayOf(copy.SavedAt) == DayOf(now)).ToList();
			if (today.Count > 0 && !isLost || copies is [var newest, ..] && ReadCopy(name, newest) == was)
			{
				return;
			}

			Directory.CreateDirectory(CopiesFolder(name));
			SafeWrite.Replace(CopyPath(name, new() { Version = StoredVersion.NameFor(now), SavedAt = now }), was);

			// Of a day, the first and the last stay. A file that is broken again and again while somebody edits it by hand would
			// push out the other days otherwise.
			foreach (var copy in today.SkipLast(1).Concat(copies.Except(today).Skip(KeptCopies - 1 - Math.Min(today.Count, 1))))
			{
				File.Delete(CopyPath(name, copy));
			}

			foreach (var half in Directory.EnumerateFiles(CopiesFolder(name), "*.new"))
			{
				// Left by a crash.
				File.Delete(half);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// An edit is worth more than a copy of what was before it.
		}
	}

	private DateTime DayOf(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, Clock.LocalTimeZone).Date;

	private static bool IsReadableLibrary(string text)
	{
		try
		{
			ProfileJson.ParseDevices(text);
			return true;
		}
		catch (ProfileException)
		{
			return false;
		}
	}

	/// <summary>Null if it is gone or can't be read.</summary>
	private string? ReadCopy(string name, StoredVersion copy)
	{
		try
		{
			return SafeRead.Text(CopyPath(name, copy)) is var text && IsReadableLibrary(text) ? text : null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public StoredVersion? LibraryCopy()
	{
		try
		{
			lock (_Gate)
			{
				var name = FindLibrary();
				return Copies(name).FirstOrDefault(copy => ReadCopy(name, copy) is not null);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public string? ReadLibraryCopy(StoredVersion copy)
	{
		lock (_Gate)
		{
			return ReadCopy(LibraryFile(), copy);
		}
	}

	public bool RenewLibrary(string json, out StoredVersion? kept)
	{
		kept = null;
		try
		{
			lock (_Gate)
			{
				var name = FindLibrary();
				var path = DeviceFilePath(name);
				if (SafeRead.TextOrNull(path) is { } text)
				{
					if (IsReadableLibrary(text))
					{
						return false;
					}

					kept = PutAside(name);
				}

				catalog.EnsureFolder();
				SafeWrite.Replace(path, json);
				NoteDeviceFile(name, json);
				return true;
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable("deviceFile", exception);
		}
	}

	public bool TakeBackLibrary(string json, StoredVersion? kept)
	{
		try
		{
			lock (_Gate)
			{
				var name = FindLibrary();
				var path = DeviceFilePath(name);
				if (SafeRead.TextOrNull(path) != json || kept is not null && !File.Exists(AsidePath(name, kept)))
				{
					return false;
				}

				if (kept is null)
				{
					File.Delete(path);
					NoteDeviceFile(name, null);
				}
				else
				{
					var text = SafeRead.Text(AsidePath(name, kept));
					FileReplacements.Move(AsidePath(name, kept), path);
					NoteDeviceFile(name, IsDeviceFile(name, text) ? text : null);
				}

				return true;
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable("deviceFile", exception);
		}
	}

	/// <summary>The store has made or removed the file itself. Under the gate.</summary>
	/// <param name="json">Null if there is none now.</param>
	private void NoteDeviceFile(string name, string? json)
	{
		if (json is null)
		{
			_KnownDevices?.Remove(name);
		}
		else
		{
			_KnownDevices?[name] = json;
		}

		_DeviceRevisions[name] = _DeviceRevisions.GetValueOrDefault(name, 1) + 1;
	}

	private string AsidePath(string name, StoredVersion kept) => Path.Combine(CopiesFolder(name), $"unreadable-{kept.Version}.json");

	/// <summary>A device file that can't be read goes to the copies, where nothing deletes it. It may be all that somebody has. Under the gate.</summary>
	private StoredVersion PutAside(string name)
	{
		var now = Clock.GetUtcNow();
		var kept = new StoredVersion { Version = StoredVersion.NameFor(now), SavedAt = now };
		Directory.CreateDirectory(CopiesFolder(name));
		File.Move(DeviceFilePath(name), AsidePath(name, kept));
		return kept;
	}
}