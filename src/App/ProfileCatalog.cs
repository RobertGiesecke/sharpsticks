using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>A profile file. Unreadable ones are listed too, so that they don't seem lost.</summary>
internal sealed record ProfileEntry(string Path, string Name, bool IsReadable, string? Id = null)
{
	/// <summary>
	/// Another file has the same id, for example after a copy in Explorer. Neither can be started until one of them has
	/// another id: which of the two is meant can't be known, and their versions would be mixed.
	/// </summary>
	public bool HasTwin { get; init; }

	/// <summary>The same profile, also if its file has another name by now.</summary>
	public bool IsSameAs(ProfileEntry? other) =>
		other is not null && (string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase)
		                      || (Id is not null && string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase)));

	/// <summary>Why it can't be read, if that is so. The id in there may not be its own, so <see cref="Id"/> is null then.</summary>
	public UnreadableProfile? Unreadable { get; init; }

	/// <summary>Null if it can be started.</summary>
	public string? Obstacle => !IsReadable
		? $"can’t run, {Unreadable?.Kind switch
		{
			UnreadableKind.Newer => "needs a newer SharpSticks",
			UnreadableKind.NoAccess => "can’t be read right now",
			_ => "can’t be read",
		}}"
		: HasTwin ? "same id as another file" : null;

	/// <summary>Where the profile's device file is, for a branch that doesn't run: its state is kept in another folder. Null if it is beside the file.</summary>
	public string? DeviceFolder { get; init; }

	/// <summary>Which programs start it. Null if none does.</summary>
	public ActivationDto? Activation { get; init; }
}

/// <summary>The profiles in a folder. Read anew each time, so files can be added while the app runs.</summary>
internal sealed class ProfileCatalog(string folder)
{
	/// <summary>SHARPSTICKS_PROFILES names another folder, for trying things without touching the real profiles.</summary>
	public static string DefaultFolder { get; } =
		Environment.GetEnvironmentVariable("SHARPSTICKS_PROFILES") is { Length: > 0 } folder
			? Path.GetFullPath(folder)
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "sharpsticks", "profiles");

	/// <summary>By path, as each file was read last. Every request looks a profile up more than once, and to parse them all each time takes longer than the rest of it.</summary>
	private readonly ConcurrentDictionary<string, (string Text, ProfileEntry? Entry)> _Known = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>The files that couldn't be read the last time. Nobody waits for them again: each request would take a second then.</summary>
	private readonly ConcurrentDictionary<string, bool> _WithoutAccess = new(StringComparer.OrdinalIgnoreCase);

	public string Folder => folder;

	/// <summary>What is in the files of the folder itself, not in those of its subfolders.</summary>
	public FileTexts Texts { get; } = new();

	/// <summary>A test lets it leave a file out.</summary>
	internal Func<string, IEnumerable<string>> List { get; init; } = static folder => Directory.EnumerateFiles(folder, "*.json");

	public void EnsureFolder() => Directory.CreateDirectory(folder);

	/// <summary>
	/// In the order of every list and menu: those that can be read by name, then the others by name. Whether one can start just now
	/// makes no difference, because that changes by itself and the lines would jump.
	/// </summary>
	public ImmutableArray<ProfileEntry> Read()
	{
		var entries = ImmutableArray.CreateBuilder<ProfileEntry>();
		foreach (var path in Files())
		{
			if (ReadEntry(path) is { } entry)
			{
				entries.Add(entry);
			}
		}

		entries.Sort(static (a, b) =>
			a.IsReadable != b.IsReadable ? a.IsReadable ? -1 : 1
			: string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) is var byName and not 0 ? byName
			: string.CompareOrdinal(a.Path, b.Path));
		var twins = entries.Where(static entry => entry.Id is not null).GroupBy(static entry => entry.Id!, StringComparer.OrdinalIgnoreCase)
			.Where(static group => group.Skip(1).Any()).Select(static group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
		return twins.Count == 0 ? entries.ToImmutable() : [..entries.Select(entry => entry with { HasTwin = entry.Id is { } id && twins.Contains(id) })];
	}

	/// <summary>
	/// The profiles and the device files in the folder. While a file is replaced, Windows can leave it out of the list, although it is
	/// there all the time. One that was read before, or that the app itself replaces, is only gone if its name isn't found either.
	/// </summary>
	public List<string> Files()
	{
		if (!Directory.Exists(folder))
		{
			return [];
		}

		var files = FileReplacements.List(folder, ".json", SearchOption.TopDirectoryOnly, List);
		// Also one that is broken, which would look like a profile.
		files.RemoveAll(static file => Path.GetFileName(file).Equals(DefaultsFile.FileName, StringComparison.OrdinalIgnoreCase));
		var listed = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
		foreach (var (path, _) in _Known)
		{
			if (listed.Contains(path))
			{
				continue;
			}

			if (SafeRead.Exists(path))
			{
				files.Add(path);
			}
			else
			{
				_Known.TryRemove(path, out _);
				Texts.Forget(path);
			}
		}

		return files;
	}

	/// <summary>Null for a file with shared devices, which can't be run.</summary>
	private ProfileEntry? ReadEntry(string path)
	{
		try
		{
			var text = _WithoutAccess.ContainsKey(path) ? Texts.ReadAtOnce(path) : Texts.Read(path);
			_WithoutAccess.TryRemove(path, out _);
			if (_Known.TryGetValue(path, out var last) && last.Text == text && (last.Entry is null || last.Entry.Path == path))
			{
				return last.Entry;
			}

			var entry = Entry(path, text);
			if (entry?.Unreadable is { ProfileId: null } file && (last.Entry?.Id ?? last.Entry?.Unreadable?.ProfileId) is { } id)
			{
				// Too broken to say it, but it was still that profile when it was read before.
				entry = Entry(file with { ProfileId = id });
			}

			_Known[path] = (text, entry);
			return entry;
		}
		catch (IOException exception) when (SafeRead.IsInUse(exception) && _Known.TryGetValue(path, out var known))
		{
			// A save can take longer than the reading waits, on a PC that is busy with a game. A profile that seems gone
			// would be stopped, or lose its live values.
			return known.Entry;
		}
		catch (FileNotFoundException)
		{
			// Deleted just now.
			_WithoutAccess.TryRemove(path, out _);
			return null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			_WithoutAccess[path] = true;
			var before = _Known.TryGetValue(path, out var known) ? known.Entry : null;
			return Entry(UnreadableProfile.WithoutAccess(path, before?.Id ?? before?.Unreadable?.ProfileId, before?.Name));
		}
	}

	private static ProfileEntry Entry(UnreadableProfile file) => new(file.Path, file.Name, IsReadable: false) { Unreadable = file };

	/// <summary>As the file is listed when this is its text. Null for a file with shared devices, which can't be run.</summary>
	public static ProfileEntry? Entry(string path, string json)
	{
		try
		{
			using (var document = JsonDocument.Parse(json))
			{
				if (document.RootElement.ValueKind == JsonValueKind.Object
				    && document.RootElement.TryGetProperty("fileKind", out _))
				{
					return null;
				}
			}
		}
		catch (JsonException)
		{
			// The next one finds that too, and says why.
		}

		try
		{
			var profile = ProfileJson.Parse(json);
			return new(path, string.IsNullOrWhiteSpace(profile.Name) ? FileName(path) : profile.Name, IsReadable: true, profile.Id) { Activation = profile.Activation };
		}
		catch (ProfileException exception)
		{
			return Entry(UnreadableProfile.Of(path, json, exception.Problems[0]));
		}
	}

	private static string FileName(string path) => Path.GetFileNameWithoutExtension(path);
}
