using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace SharpSticks.App;

/// <summary>A program on this PC that can open a solution for the user's own code.</summary>
internal sealed record InstalledProgram
{
	public required string Id { get; init; }
	public required string Name { get; init; }
	public required string Path { get; init; }

	/// <summary>It opens the solution file. The others open the folder.</summary>
	public bool OpensSolution { get; init; }

	/// <summary>For the user's own command: its arguments, with {solution}, {file} and {line} in them.</summary>
	public ImmutableArray<string> Arguments { get; init; } = [];

	/// <summary>The user wants this one, whichever was used last.</summary>
	public bool IsChosen { get; init; }
}

/// <summary>Looks in the places where the installers put the programs, and in PATH. Starts nothing to find out.</summary>
internal static partial class CodePrograms
{
	/// <summary>Shows folders.</summary>
	public const string Files = "files";

	/// <summary>Whatever the system opens such a file with.</summary>
	public const string Default = "default";

	/// <summary>The one from <see cref="HostSettings.CodeCommand"/>.</summary>
	public const string Own = "own";

	/// <summary>Instead of a path: Windows itself opens the file.</summary>
	private const string Shell = "shell:open";

	/// <summary>Null for an empty one, and for one that doesn't start with the whole path of a program that is there.</summary>
	internal static InstalledProgram? FromCommand(string? command)
	{
		string[] parts = [..CommandPart().Matches(command ?? string.Empty).Select(static match => match.Value.Replace("\"", string.Empty))];
		if (parts is not [var path, .. var arguments] || !System.IO.Path.IsPathFullyQualified(path) || !File.Exists(path))
		{
			return null;
		}

		return new()
		{
			Id = Own, Name = System.IO.Path.GetFileNameWithoutExtension(path), Path = path, OpensSolution = true, Arguments = [..arguments],
		};
	}

	[GeneratedRegex("""(?:[^\s"]|"[^"]*")+""")]
	private static partial Regex CommandPart();

	public static ImmutableArray<InstalledProgram> Find()
	{
		var isWindows = OperatingSystem.IsWindows();
		(string Id, string Name, string? Path, bool OpensSolution)[] known =
		[
			("vscode", "VS Code", isWindows ? WindowsCode() : OnPath("code"), false),
			("rider", "Rider", isWindows ? WindowsRider() : LinuxRider(), true),
			("passenger", "Passenger", isWindows ? Existing(Local("PassengerIDE", "current", "bin", "passenger-ide.exe")) : LinuxPassenger(), true),
			("zed", "Zed", isWindows ? Existing(Local("Programs", "Zed", "bin", "zed.exe")) ?? OnPath("zed.exe") : OnPath("zed") ?? OnPath("zeditor"), false),
			(Default, "Default program", isWindows ? Shell : OnPath("xdg-open"), true),
			(Files, isWindows ? "File Explorer" : "File manager", isWindows
				? Existing(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
				: OnPath("xdg-open"), false),
		];
		return
		[
			..known.Where(static program => program.Path is not null)
				.Select(static program => new InstalledProgram
				{
					Id = program.Id, Name = program.Name, Path = program.Path!, OpensSolution = program.OpensSolution,
				}),
		];
	}

	/// <summary>Opens the solution and shows a line in a file, or as much of that as the program can. Null if it can only open the solution.</summary>
	public static IReadOnlyList<string>? ArgumentsFor(InstalledProgram program, string solution, string file, int line) => program.Id switch
	{
		Own when program.Arguments.IsEmpty => null,
		Own =>
		[
			..program.Arguments.Select(argument => argument.Replace("{solution}", solution).Replace("{line}", line.ToString(CultureInfo.InvariantCulture)).Replace("{file}", file)),
		],
		Files => [Path.GetDirectoryName(file)!],
		// The system would run a file of another kind, such as a script.
		Default => Path.GetExtension(file).ToLowerInvariant() is ".cs" or ".csproj" or ".props" ? [file] : null,
		// "code --help": -g file:line, after other paths.
		"vscode" => [solution, "-g", $"{file}:{line.ToString(CultureInfo.InvariantCulture)}"],
		// The help of Rider has --line and the file. That the solution can come first is how it behaves, not what its help says.
		"rider" => [solution, "--line", line.ToString(CultureInfo.InvariantCulture), file],
		// The readme of Passenger: passenger-ide . --file Program.cs --caret 12:5, with a file of that folder.
		"passenger" when Path.GetDirectoryName(solution) is { } folder =>
			[folder, "--file", Path.GetRelativePath(folder, file), "--caret", $"{line.ToString(CultureInfo.InvariantCulture)}:1"],
		// "zed --help": any number of paths, each with path:line:column.
		"zed" => [solution, $"{file}:{line.ToString(CultureInfo.InvariantCulture)}"],
		// One that opens C# files, but no solutions.
		_ => program.OpensSolution ? null : [file],
	};

	/// <summary>Whether <see cref="ArgumentsFor"/> also tells it the line.</summary>
	public static bool ShowsLine(InstalledProgram program) =>
		program.Id is "vscode" or "rider" or "passenger" or "zed" || program.Arguments.Any(static argument => argument.Contains("{line}"));

	/// <summary>Shows a folder in the file manager.</summary>
	/// <exception cref="InvalidOperationException">There is none.</exception>
	public static void Show(string folder) =>
		Start(Find().FirstOrDefault(static program => program.Id == Files)?.Path ?? throw new InvalidOperationException("No file manager was found."), folder);

	/// <summary>Shows a file in the file manager. Nothing opens it.</summary>
	/// <exception cref="InvalidOperationException">There is none.</exception>
	public static void ShowFile(string file)
	{
		if (!OperatingSystem.IsWindows())
		{
			// Not every file manager can select one.
			Show(Path.GetDirectoryName(file)!);
			return;
		}

		var program = Find().FirstOrDefault(static program => program.Id == Files)?.Path ?? throw new InvalidOperationException("No file manager was found.");
		// The Explorer reads its command line itself: a comma ends the path if there are no quotes around it. A path has no quotes.
		using var _ = Process.Start(new ProcessStartInfo(program, SelectArguments(file)) { UseShellExecute = false });
	}

	internal static string SelectArguments(string file) => $"/select,\"{file}\"";

	public static void Start(string program, string argument) => Start(program, [argument]);

	/// <param name="program">Its path.</param>
	/// <param name="arguments">If the first one is a folder or a file, it works there.</param>
	public static void Start(string program, IReadOnlyList<string> arguments)
	{
		var argument = arguments[0];
		if (program == Shell)
		{
			// A file of the user's code, see ArgumentsFor, or their solution.
			using var opened = Process.Start(new ProcessStartInfo(argument) { UseShellExecute = true });
			return;
		}

		// No shell in between, so nothing in the path is ever read as a command.
		var start = new ProcessStartInfo(program)
		{
			UseShellExecute = false,
			// Zed's launcher is a console program.
			CreateNoWindow = true,
			WorkingDirectory = Directory.Exists(argument) ? argument : File.Exists(argument) ? Path.GetDirectoryName(Path.GetFullPath(argument))! : string.Empty,
		};
		foreach (var each in arguments)
		{
			start.ArgumentList.Add(each);
		}

		using var _ = Process.Start(start);
	}

	private static string? WindowsCode() =>
		Existing(Local("Programs", "Microsoft VS Code", "Code.exe"))
		?? Existing(Path.Combine(ProgramFiles, "Microsoft VS Code", "Code.exe"))
		// PATH has its bin folder, with a script that needs a shell. The program is one level up.
		?? PathFolders().Where(static folder => File.Exists(Path.Combine(folder, "code.cmd")))
			.Select(static folder => Existing(Path.GetFullPath(Path.Combine(folder, "..", "Code.exe")))).FirstOrDefault(static path => path is not null);

	// The Toolbox and the installer name the folder after the product, some with the version.
	private static string? WindowsRider() =>
		RiderIn(Local("Programs"), "Rider*") ?? RiderIn(Path.Combine(ProgramFiles, "JetBrains"), "*Rider*") ?? OnPath("rider64.exe");

	private static string? RiderIn(string folder, string pattern) =>
		Directory.Exists(folder)
			? Directory.EnumerateDirectories(folder, pattern).OrderDescending(StringComparer.OrdinalIgnoreCase)
				.Select(static rider => Existing(Path.Combine(rider, "bin", "rider64.exe"))).FirstOrDefault(static path => path is not null)
			: null;

	// Its install.sh puts it there, and a login may not have that folder in PATH.
	private static string? LinuxPassenger() =>
		OnPath("passenger-ide") ?? Existing(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "passenger-ide"));

	private static string? LinuxRider() =>
		OnPath("rider") ?? Existing(Local("JetBrains", "Toolbox", "scripts", "rider"));

	private static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

	private static string Local(params ReadOnlySpan<string> parts) =>
		Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ..parts]);

	private static string? Existing(string path) => File.Exists(path) ? path : null;

	private static string? OnPath(string name) =>
		PathFolders().Select(folder => Existing(Path.Combine(folder, name))).FirstOrDefault(static path => path is not null);

	// A relative entry would mean another program in every folder.
	private static IEnumerable<string> PathFolders() =>
		(Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
		.Select(static folder => folder.Trim('"')).Where(Path.IsPathFullyQualified);
}
