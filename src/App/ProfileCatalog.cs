using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>A file name made from the name of a profile, which is free text.</summary>
internal static class ProfileFileName
{
	private const string Extension = ".sharpsticks.json";
	private const int MaxLength = 80;

	/// <param name="number">2 and up are added to the name, for when the plain one is taken.</param>
	/// <param name="extension">Another one than that of profiles, with its dot.</param>
	public static string For(string name, int number = 1, string extension = Extension)
	{
		// The characters Windows refuses, on every system: the file is meant to be shared. Among them are
		// both slashes, so the result can't lead to another folder. Half a pair of UTF-16 is no text.
		var safe = string.Concat(name.EnumerateRunes().Select(static rune =>
			rune.Value < ' ' || rune.Value is 0x7F or 0xFFFD || "<>:\"/\\|?*".Contains((char)rune.Value) && rune.IsBmp ? "_" : rune.ToString()));
		if (safe.Length > MaxLength)
		{
			safe = safe[..(char.IsHighSurrogate(safe[MaxLength - 1]) ? MaxLength - 1 : MaxLength)];
		}

		safe = safe.Trim(' ', '.');
		if (safe.Length == 0)
		{
			safe = "profile";
		}

		// Windows opens a device for these, whatever comes after the first dot.
		var stem = safe.Split('.')[0].TrimEnd();
		if (stem.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
		    || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
		                        && stem[3] is >= '0' and <= '9' or '¹' or '²' or '³')
		{
			safe = "_" + safe;
		}

		return safe + (number > 1 ? $" {number}" : string.Empty) + extension;
	}
}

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

	/// <summary>Null if it can be started.</summary>
	public string? Obstacle => !IsReadable ? "can't be read" : HasTwin ? "same id as another file" : null;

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

	public string Folder => folder;

	public void EnsureFolder() => Directory.CreateDirectory(folder);

	public ImmutableArray<ProfileEntry> Read()
	{
		if (!Directory.Exists(folder))
		{
			return [];
		}

		var entries = ImmutableArray.CreateBuilder<ProfileEntry>();
		foreach (var path in Directory.EnumerateFiles(folder, "*.json"))
		{
			if (ReadEntry(path) is { } entry)
			{
				entries.Add(entry);
			}
		}

		entries.Sort(static (a, b) =>
			string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) is var byName and not 0
				? byName
				: string.CompareOrdinal(a.Path, b.Path));
		var twins = entries.Where(static entry => entry.Id is not null).GroupBy(static entry => entry.Id!, StringComparer.OrdinalIgnoreCase)
			.Where(static group => group.Skip(1).Any()).Select(static group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
		return twins.Count == 0 ? entries.ToImmutable() : [..entries.Select(entry => entry with { HasTwin = entry.Id is { } id && twins.Contains(id) })];
	}

	/// <summary>Null for a file with shared devices, which can't be run.</summary>
	private ProfileEntry? ReadEntry(string path)
	{
		try
		{
			var text = SafeRead.Text(path);
			if (_Known.TryGetValue(path, out var last) && last.Text == text && (last.Entry is null || last.Entry.Path == path))
			{
				return last.Entry;
			}

			var entry = Entry(path, text);
			_Known[path] = (text, entry);
			return entry;
		}
		catch (IOException exception) when (SafeRead.IsInUse(exception) && _Known.TryGetValue(path, out var known))
		{
			// A save can take longer than the reading waits, on a PC that is busy with a game. A profile that seems gone
			// would be stopped, or lose its live values.
			return known.Entry;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return new(path, FileName(path), IsReadable: false);
		}
	}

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

			var profile = ProfileJson.Parse(json);
			return new(path, string.IsNullOrWhiteSpace(profile.Name) ? FileName(path) : profile.Name, IsReadable: true, profile.Id) { Activation = profile.Activation };
		}
		catch (Exception exception) when (exception is ProfileException or JsonException)
		{
			return new(path, FileName(path), IsReadable: false);
		}
	}

	private static string FileName(string path) => Path.GetFileNameWithoutExtension(path);
}
