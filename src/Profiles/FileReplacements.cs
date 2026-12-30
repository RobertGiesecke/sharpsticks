namespace SharpSticks.Profiles;

/// <summary>
/// The files that this process replaces at this moment. Until Windows has moved one file over another, neither the list of the folder
/// nor the name itself may find it. That is rare, but on a busy disk it can last for seconds, so nobody can just wait for a while.
/// </summary>
internal static class FileReplacements
{
	/// <summary>What the new state of a file is called until it is moved over the old one. It says to other processes of the app what happens.</summary>
	public const string Suffix = ".new";

	/// <summary>One that is older was left by a process that ended before it had moved it.</summary>
	private static readonly TimeSpan _LongestReplacement = TimeSpan.FromMinutes(1);

	/// <summary>Whether a file that isn't there is most likely being replaced by another process of the app.</summary>
	/// <exception cref="UnauthorizedAccessException">Nobody can say.</exception>
	public static bool IsUnderwayElsewhere(string path) => IsRecent(path + Suffix);

	/// <summary>
	/// On a busy disk, the gap was seen to last for more than four seconds. The app gives a profile that starts 15 seconds, and that reads
	/// its file in the meantime.
	/// </summary>
	private static readonly TimeSpan _LongestGap = TimeSpan.FromSeconds(10);

	/// <summary>
	/// Whether another process has begun so shortly before that the file will be there in a moment. All who wait for it give up at the
	/// same time, and those who come later don't wait at all.
	/// </summary>
	public static bool IsSoonOverElsewhere(string path) => Age(path + Suffix) < _LongestGap;

	private static bool IsRecent(string path) => Age(path) < _LongestReplacement;

	// A file that isn't there was written in 1601.
	private static TimeSpan Age(string path) => (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).Duration();

	/// <summary>The files of a folder and the folders in it that another process may be replacing.</summary>
	public static IEnumerable<string> Elsewhere(string folder, string extension) =>
		Directory.EnumerateFiles(folder, $"*{extension}{Suffix}", SearchOption.AllDirectories).Where(IsRecent).Select(static path => path[..^Suffix.Length]);

	private static readonly Lock _Gate = new();
	private static readonly List<string> _Underway = [];

	/// <summary>What was replaced since each of the lists that are being read was begun.</summary>
	private static readonly List<HashSet<string>> _Lists = [];

	/// <summary>Moves a file over another one, which counts as there all the time.</summary>
	/// <param name="move">A test moves it more slowly. Null just moves it.</param>
	public static void Move(string from, string to, Action<string, string>? move = null)
	{
		var path = Path.GetFullPath(to);
		lock (_Gate)
		{
			_Underway.Add(path);
			foreach (var list in _Lists)
			{
				list.Add(path);
			}
		}

		try
		{
			if (move is null)
			{
				File.Move(from, to, overwrite: true);
			}
			else
			{
				move(from, to);
			}
		}
		finally
		{
			lock (_Gate)
			{
				_Underway.Remove(path);
			}
		}
	}

	public static bool IsUnderway(string path)
	{
		path = Path.GetFullPath(path);
		lock (_Gate)
		{
			return _Underway.Contains(path, StringComparer.OrdinalIgnoreCase);
		}
	}

	/// <summary>The files of a folder, also those that were replaced while it was read. One of these may never have been there before.</summary>
	/// <param name="extension">Of the replaced files that count.</param>
	/// <param name="list">Reads the folder.</param>
	public static List<string> List(string folder, string extension, SearchOption depth, Func<string, IEnumerable<string>> list)
	{
		HashSet<string> replaced;
		lock (_Gate)
		{
			replaced = new(_Underway, StringComparer.OrdinalIgnoreCase);
			_Lists.Add(replaced);
		}

		List<string> files;
		try
		{
			files = [..list(folder)];
		}
		finally
		{
			lock (_Gate)
			{
				_Lists.RemoveAll(other => ReferenceEquals(other, replaced));
			}
		}

		if (replaced.Count == 0)
		{
			return files;
		}

		var root = Path.GetFullPath(folder);
		var known = files.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
		foreach (var path in replaced)
		{
			var inFolder = Path.GetRelativePath(root, path);
			if (!known.Contains(path) && path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && !Path.IsPathRooted(inFolder)
			    && !inFolder.StartsWith("..", StringComparison.Ordinal) && (depth == SearchOption.AllDirectories || Path.GetFileName(inFolder) == inFolder))
			{
				files.Add(Path.Combine(folder, inFolder));
			}
		}

		return files;
	}
}