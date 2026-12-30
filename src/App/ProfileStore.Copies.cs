using SharpSticks.Profiles;

namespace SharpSticks.App;

// Copies of the device library. Every profile depends on that one file, and no version of a profile has it.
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

	private string CopiesFolder => Path.Combine(catalog.Folder, CopiesFolderName);
	private string CopyPath(StoredVersion copy) => Path.Combine(CopiesFolder, copy.Version + ".json");
	private static bool IsLibrary(string name) => string.Equals(name, DeviceLibrary.FileName, StringComparison.OrdinalIgnoreCase);

	/// <summary>The newest first. A file with another name is no copy, such as one that couldn't be read.</summary>
	private List<StoredVersion> Copies() => !Directory.Exists(CopiesFolder) ? []
		: [..Directory.EnumerateFiles(CopiesFolder, "*.json").Select(static path => StoredVersion.Parse(Path.GetFileNameWithoutExtension(path))).OfType<StoredVersion>().OrderByDescending(static copy => copy.SavedAt)];

	/// <summary>
	/// The library becomes another one. What it was is kept before the first change of a day, and whenever it is lost. Under the
	/// gate.
	/// </summary>
	/// <param name="was">Null if there was none.</param>
	/// <param name="isLost">The file is gone or can't be read anymore, so this is the last that is known of it.</param>
	private void KeepLibrary(string? was, bool isLost)
	{
		if (was is null || !IsReadableLibrary(was))
		{
			return;
		}

		try
		{
			var now = Clock.GetUtcNow();
			var copies = Copies();
			var today = copies.Where(copy => DayOf(copy.SavedAt) == DayOf(now)).ToList();
			if (today.Count > 0 && !isLost || copies is [var newest, ..] && ReadCopy(newest) == was)
			{
				return;
			}

			Directory.CreateDirectory(CopiesFolder);
			SafeWrite.Replace(CopyPath(new() { Version = StoredVersion.NameFor(now), SavedAt = now }), was);

			// Of a day, the first and the last stay. A file that is broken again and again while somebody edits it by hand would
			// push out the other days otherwise.
			foreach (var copy in today.SkipLast(1).Concat(copies.Except(today).Skip(KeptCopies - 1 - Math.Min(today.Count, 1))))
			{
				File.Delete(CopyPath(copy));
			}

			foreach (var half in Directory.EnumerateFiles(CopiesFolder, "*.new"))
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
	private string? ReadCopy(StoredVersion copy)
	{
		try
		{
			return SafeRead.Text(CopyPath(copy)) is var text && IsReadableLibrary(text) ? text : null;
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
				return Copies().FirstOrDefault(copy => ReadCopy(copy) is not null);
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
			return ReadCopy(copy);
		}
	}

	private string LibraryPath => Path.Combine(catalog.Folder, DeviceLibrary.FileName);

	public bool RenewLibrary(string json, out StoredVersion? kept)
	{
		var path = LibraryPath;
		kept = null;
		try
		{
			lock (_Gate)
			{
				if (File.Exists(path))
				{
					if (IsReadableLibrary(SafeRead.Text(path)))
					{
						return false;
					}

					kept = PutAside(path);
				}

				catalog.EnsureFolder();
				SafeWrite.Replace(path, json);
				NoteLibrary(json);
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
				if (!File.Exists(LibraryPath) || SafeRead.Text(LibraryPath) != json || kept is not null && !File.Exists(AsidePath(kept)))
				{
					return false;
				}

				if (kept is null)
				{
					File.Delete(LibraryPath);
					NoteLibrary(null);
				}
				else
				{
					var text = SafeRead.Text(AsidePath(kept));
					File.Move(AsidePath(kept), LibraryPath, overwrite: true);
					NoteLibrary(IsDeviceText(text) ? text : null);
				}

				return true;
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable("deviceFile", exception);
		}
	}

	/// <summary>The store has changed the library itself. Under the gate.</summary>
	/// <param name="json">Null if there is none now.</param>
	private void NoteLibrary(string? json)
	{
		if (json is null)
		{
			_KnownDevices?.Remove(DeviceLibrary.FileName);
		}
		else
		{
			_KnownDevices?[DeviceLibrary.FileName] = json;
		}

		_DeviceRevisions[DeviceLibrary.FileName] = _DeviceRevisions.GetValueOrDefault(DeviceLibrary.FileName, 1) + 1;
	}

	private string AsidePath(StoredVersion kept) => Path.Combine(CopiesFolder, $"unreadable-{kept.Version}.json");

	/// <summary>A library that can't be read goes to the copies, where nothing deletes it. It may be all that somebody has. Under the gate.</summary>
	private StoredVersion PutAside(string path)
	{
		var now = Clock.GetUtcNow();
		var kept = new StoredVersion { Version = StoredVersion.NameFor(now), SavedAt = now };
		Directory.CreateDirectory(CopiesFolder);
		File.Move(path, AsidePath(kept));
		return kept;
	}
}