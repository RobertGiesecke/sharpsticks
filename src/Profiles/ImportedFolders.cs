namespace SharpSticks.Profiles;

/// <summary>A file of another program that lies where such files usually are.</summary>
public sealed record FoundImport
{
	public required string Path { get; init; }
	public required DateTimeOffset At { get; init; }
}

/// <summary>Looks into the folders of <see cref="ImportsFilesAttribute.Folders"/>.</summary>
public sealed class ImportedFolders
{
	/// <summary>More of them would be no list to choose from.</summary>
	public const int MaxFiles = 50;

	/// <summary>The value of a variable of the system.</summary>
	public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

	/// <summary>The folder of the user.</summary>
	public string Home { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

	/// <summary>The files of these kinds, the newest first. A folder that isn't there or can't be read has none.</summary>
	public ImmutableArray<FoundImport> Find(ImmutableArray<ImportedFileKind> kinds)
	{
		var found = new Dictionary<string, FoundImport>(StringComparer.OrdinalIgnoreCase);
		foreach (var kind in kinds.OrEmpty())
		{
			foreach (var folder in kind.Folders.OrEmpty().Select(FolderOf).OfType<string>())
			{
				try
				{
					foreach (var file in new DirectoryInfo(folder).EnumerateFiles().Where(file => kind.Takes(file.Name)))
					{
						found.TryAdd(file.FullName, new() { Path = file.FullName, At = file.LastWriteTimeUtc });
					}
				}
				catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
				{
					// The other program isn't here, or has its files somewhere else.
				}
			}
		}

		return [..found.Values.OrderByDescending(static file => file.At).ThenBy(static file => file.Path, StringComparer.OrdinalIgnoreCase).Take(MaxFiles)];
	}

	/// <returns>Null if it names a variable that isn't set, or no folder of this PC.</returns>
	internal string? FolderOf(string written)
	{
		var folder = written;
		for (var begin = folder.IndexOf('%'); begin >= 0;)
		{
			if (folder.IndexOf('%', begin + 1) is not (> 0 and var end))
			{
				break;
			}

			if (Variable(folder[(begin + 1)..end]) is not { Length: > 0 } value)
			{
				return null;
			}

			folder = folder[..begin] + value + folder[(end + 1)..];
			begin = folder.IndexOf('%', begin + value.Length);
		}

		if (folder is "~" || folder.StartsWith("~/", StringComparison.Ordinal) || folder.StartsWith(@"~\", StringComparison.Ordinal))
		{
			folder = Path.Join(Home, folder[1..]);
		}

		return IsOnThisPc(folder) ? folder : null;
	}

	/// <summary>A path to another PC would send the name of the user there.</summary>
	internal static bool IsOnThisPc(string path) =>
		Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal);
}
