using System.Collections.Immutable;

namespace SharpSticks.App;

/// <summary>What the system knows about the programs that are installed. All paths are whole ones, and they may be gone.</summary>
internal interface IInstalledPrograms
{
	/// <summary>The programs that the Start menu starts.</summary>
	IEnumerable<string> Shortcuts();

	/// <summary>The programs that open such files, the one that the user has chosen first.</summary>
	/// <param name="extension">With its dot.</param>
	IEnumerable<string> OpenersOf(string extension);

	bool Exists(string path);

	/// <summary>As the program calls itself.</summary>
	string NameOf(string path);
}

/// <summary>The program that the user has chosen on the Settings page.</summary>
internal sealed record ChosenProgram
{
	public required string Id { get; init; }
	public string Name { get; init; } = string.Empty;

	/// <summary>So that nothing has to be searched to open it. Empty for one that has none.</summary>
	public string Path { get; init; } = string.Empty;

	public bool OpensSolution { get; init; }
}

/// <summary>
/// Finds the programs that can open the user's code: those that the app knows, wherever they are installed, and those that
/// open solutions or C# files. It only looks when it is told to; until then there are the ones in the usual places.
/// </summary>
/// <param name="system">Null where the app can't ask.</param>
/// <param name="usual">Finds those in the usual places. Quick.</param>
//TODO: Linux: the same choice from the .desktop files (Exec, and MimeType for C# files and solutions).
internal sealed class CodeSearch(IInstalledPrograms? system, Func<ImmutableArray<InstalledProgram>> usual)
{
	/// <summary>In front of the path, for a program that the app doesn't know.</summary>
	private const string OtherPrefix = "app:";

	/// <summary>The path of the program, and of the one beside it that takes a command line.</summary>
	private static readonly ImmutableArray<(string Id, string Name, string File, string? Launcher, bool OpensSolution)> _Known =
	[
		("vscode", "VS Code", "Code.exe", null, false),
		("rider", "Rider", "rider64.exe", null, true),
		("passenger", "Passenger", "Passenger.exe", @"bin\passenger-ide.exe", true),
		("zed", "Zed", "Zed.exe", @"bin\zed.exe", false),
	];

	/// <summary>It only looks which Visual Studio is meant for a solution, as the default program does.</summary>
	private const string Selector = "VSLauncher.exe";

	private ImmutableArray<InstalledProgram> _Found = [];

	/// <summary>Looks at the Start menu and at what opens solutions and C# files. Takes a moment.</summary>
	public void Search()
	{
		if (system is null)
		{
			return;
		}

		var found = new List<InstalledProgram>();
		foreach (var path in system.Shortcuts())
		{
			AddKnown(path);
		}

		foreach (var extension in (string[])[".slnx", ".sln", ".cs"])
		{
			foreach (var path in system.OpenersOf(extension))
			{
				if (!AddKnown(path) && !IsNamed(path, Selector) && IsThere(path) && !found.Any(other => IsSame(other.Path, path)))
				{
					found.Add(new() { Id = OtherPrefix + path, Name = system.NameOf(path), Path = path, OpensSolution = extension != ".cs" });
				}
			}
		}

		_Found = [..found];

		// The first one of each counts: a shortcut leads to the version that the user starts, and old ones can still be registered.
		bool AddKnown(string path)
		{
			if (_Known.FirstOrDefault(known => IsNamed(path, known.File)) is not { Id: not null } program)
			{
				return false;
			}

			if (IsThere(path) && found.All(other => other.Id != program.Id))
			{
				var launcher = program.Launcher is null ? path : Path.Combine(FolderOf(path), program.Launcher);
				found.Add(new() { Id = program.Id, Name = program.Name, Path = IsThere(launcher) ? launcher : path, OpensSolution = program.OpensSolution });
			}

			return true;
		}
	}

	/// <summary>All that are there now. The chosen one comes first, and what the system itself offers last.</summary>
	public ImmutableArray<InstalledProgram> All(HostSettings settings)
	{
		var all = new List<InstalledProgram>();
		if (CodePrograms.FromCommand(settings.CodeCommand) is { } own)
		{
			all.Add(own);
		}

		all.AddRange(_Found.Where(program => IsThere(program.Path)));
		// Without a search, the chosen one is still known. After one, where it is now counts.
		if (settings.CodeProgram is { Path.Length: > 0 } stored && all.All(program => program.Id != stored.Id) && IsThere(stored.Path))
		{
			all.Add(new() { Id = stored.Id, Name = stored.Name, Path = stored.Path, OpensSolution = stored.OpensSolution });
		}

		all.AddRange(usual().Where(program => all.All(other => other.Id != program.Id)));
		return
		[
			..all.Select(program => program with { IsChosen = program.Id == settings.CodeProgram?.Id })
				.OrderBy(static program => program.IsChosen ? 0 : program.Id is CodePrograms.Default or CodePrograms.Files ? 2 : 1),
		];
	}

	/// <summary>A path to another PC would send the user's name there.</summary>
	private bool IsThere(string path) => system is not null && !path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal) && system.Exists(path);

	private static bool IsNamed(string path, string file) => IsSame(path[(path.LastIndexOf('\\') + 1)..], file);

	private static string FolderOf(string path) => path[..Math.Max(0, path.LastIndexOf('\\'))];

	private static bool IsSame(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);
}
