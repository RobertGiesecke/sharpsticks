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
	public static string For(string name, int number = 1)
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

		return safe + (number > 1 ? $" {number}" : string.Empty) + Extension;
	}
}

/// <summary>A profile file. Unreadable ones are listed too, so that they don't seem lost.</summary>
internal sealed record ProfileEntry(string Path, string Name, bool IsReadable, string? Id = null);

/// <summary>The profiles in a folder. Read anew each time, so files can be added while the app runs.</summary>
internal sealed class ProfileCatalog(string folder)
{
	/// <summary>SHARPSTICKS_PROFILES names another folder, for trying things without touching the real profiles.</summary>
	public static string DefaultFolder { get; } =
		Environment.GetEnvironmentVariable("SHARPSTICKS_PROFILES") is { Length: > 0 } folder
			? Path.GetFullPath(folder)
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "sharpsticks", "profiles");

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
		return entries.ToImmutable();
	}

	/// <summary>Null for a file with shared devices, which can't be run.</summary>
	private static ProfileEntry? ReadEntry(string path)
	{
		try
		{
			var json = File.ReadAllText(path);
			using (var document = JsonDocument.Parse(json))
			{
				if (document.RootElement.ValueKind == JsonValueKind.Object
				    && document.RootElement.TryGetProperty("fileKind", out _))
				{
					return null;
				}
			}

			var profile = ProfileJson.Parse(json);
			return new(path, string.IsNullOrWhiteSpace(profile.Name) ? FileName(path) : profile.Name, IsReadable: true, profile.Id);
		}
		catch (Exception exception) when (exception
			is ProfileException or JsonException or IOException or UnauthorizedAccessException)
		{
			return new(path, FileName(path), IsReadable: false);
		}
	}

	private static string FileName(string path) => Path.GetFileNameWithoutExtension(path);
}
