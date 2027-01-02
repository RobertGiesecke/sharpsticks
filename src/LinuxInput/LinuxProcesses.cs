using System.IO;

namespace SharpSticks.LinuxInput;

/// <summary>What the system says about one process.</summary>
/// <param name="ShortName">Its name as the kernel has it, cut at 15 characters.</param>
/// <param name="Executable">The file it runs. Null for a process of another user, whose link can't be read.</param>
/// <param name="CommandLine">Its arguments, each ended by a zero character.</param>
internal readonly record struct ProcessFacts(string ShortName, string? Executable, string CommandLine);

/// <summary>The processes of the system. Tests have a folder of their own in place of /proc.</summary>
internal interface IProcessFiles
{
	void FillProcessIds(List<int> processIds);

	/// <summary>False for a process that has ended, or that says nothing about itself.</summary>
	bool TryRead(int processId, out ProcessFacts facts);
}

/// <summary>Reads /proc: a folder per process, with <c>comm</c>, <c>cmdline</c> and the link <c>exe</c>.</summary>
/// <param name="root">/proc.</param>
/// <param name="readLink">Where a link leads. Tests give one, because Windows needs a privilege to make links.</param>
internal sealed class ProcFolder(string root, Func<string, string?>? readLink = null) : IProcessFiles
{
	private readonly Func<string, string?> _ReadLink = readLink ?? (static path => new FileInfo(path).LinkTarget);

	public void FillProcessIds(List<int> processIds)
	{
		try
		{
			foreach (var folder in Directory.EnumerateDirectories(root))
			{
				if (int.TryParse(Path.GetFileName(folder.AsSpan()), System.Globalization.NumberStyles.None, null, out var processId))
				{
					processIds.Add(processId);
				}
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// No list this time. The caller keeps what it knew.
			processIds.Clear();
		}
	}

	public bool TryRead(int processId, out ProcessFacts facts)
	{
		var folder = Path.Combine(root, processId.ToString(System.Globalization.CultureInfo.InvariantCulture));
		try
		{
			var name = File.ReadAllText(Path.Combine(folder, "comm")).TrimEnd('\n');
			var commandLine = File.ReadAllText(Path.Combine(folder, "cmdline"));
			facts = new(name, ReadLink(Path.Combine(folder, "exe")), commandLine);
			return true;
		}
		// It ends while it is read, or belongs to somebody else.
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			facts = default;
			return false;
		}
	}

	private string? ReadLink(string path)
	{
		try
		{
			return _ReadLink(path);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}
}

/// <summary>Which program a process is, by the names that a profile can ask for.</summary>
internal static class ProcessNames
{
	/// <summary>The kernel cuts the short name of a process here.</summary>
	private const int ShortNameLength = 15;

	private const string Deleted = " (deleted)";

	/// <summary>
	/// By the file it runs, by its short name, and for a Windows program under Wine or Proton by the .exe of its
	/// command line: there the file that runs is Wine, and the short name is cut.
	/// </summary>
	public static bool Matches(in ProcessFacts facts, ProcessCondition condition)
	{
		if (PathOf(facts) is { Length: > 0 } file && condition.Matches(file))
		{
			return true;
		}

		if (WindowsProgram(facts) is { Length: > 0 } windows && condition.Matches(windows))
		{
			return true;
		}

		var name = facts.ShortName.AsSpan();
		// The short name says nothing about a folder.
		if (name.IsEmpty || condition.HasFolder)
		{
			return false;
		}

		if (name.Length < ShortNameLength)
		{
			return condition.Matches(name);
		}

		// Cut: all that can be said is that the name starts like this.
		var wanted = condition.ProcessName.AsSpan();
		wanted = wanted.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? wanted[..^4] : wanted;
		return wanted.StartsWith(name, StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>The name to show in a list of running programs. Empty for a thread of the kernel.</summary>
	public static ReadOnlySpan<char> Shown(in ProcessFacts facts)
	{
		if (WindowsProgram(facts) is { Length: > 0 } windows)
		{
			return FileName(windows);
		}

		if (FileOf(facts) is { Length: > 0 } file)
		{
			return file;
		}

		// The kernel's own threads have no command line and nothing to start a profile with.
		return facts.CommandLine.Length == 0 ? default : facts.ShortName;
	}

	private static ReadOnlySpan<char> PathOf(in ProcessFacts facts)
	{
		var path = facts.Executable.AsSpan();
		// The file was replaced while it runs, as after an update.
		return path.EndsWith(Deleted, StringComparison.Ordinal) ? path[..^Deleted.Length] : path;
	}

	private static ReadOnlySpan<char> FileOf(in ProcessFacts facts) => FileName(PathOf(facts));

	/// <summary>The .exe, as its command line has it, that Wine runs in this process. Empty for any other process.</summary>
	private static ReadOnlySpan<char> WindowsProgram(in ProcessFacts facts)
	{
		var isWine = FileOf(facts).StartsWith("wine", StringComparison.OrdinalIgnoreCase)
		             || facts.ShortName.StartsWith("wine", StringComparison.OrdinalIgnoreCase);
		var rest = facts.CommandLine.AsSpan();
		for (var index = 0; !rest.IsEmpty; index++)
		{
			var end = rest.IndexOf('\0');
			var argument = end < 0 ? rest : rest[..end];
			rest = end < 0 ? default : rest[(end + 1)..];
			if (argument.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && FileName(argument).Length > 4)
			{
				return argument;
			}

			// Wine names the process by the Windows program. Only its own loader has it as a later argument.
			if (!isWine)
			{
				break;
			}
		}

		return default;
	}

	/// <summary>After the last slash of either kind: Wine gives Windows paths.</summary>
	private static ReadOnlySpan<char> FileName(ReadOnlySpan<char> path) => path[(path.LastIndexOfAny('/', '\\') + 1)..];
}
