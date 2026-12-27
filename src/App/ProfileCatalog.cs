using System.Text.Json;

namespace SharpSticks.App;

/// <summary>A profile file. Unreadable ones are listed too, so that they don't seem lost.</summary>
internal sealed record ProfileEntry(string Path, string Name, bool IsReadable);

/// <summary>The profiles in a folder. Read anew each time, so files can be added while the app runs.</summary>
internal sealed class ProfileCatalog(string folder)
{
	public static string DefaultFolder { get; } = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "sharpsticks", "profiles");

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
			return new(path, string.IsNullOrWhiteSpace(profile.Name) ? FileName(path) : profile.Name, IsReadable: true);
		}
		catch (Exception exception) when (exception
			is ProfileException or JsonException or IOException or UnauthorizedAccessException)
		{
			return new(path, FileName(path), IsReadable: false);
		}
	}

	private static string FileName(string path) => Path.GetFileNameWithoutExtension(path);
}
