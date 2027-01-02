using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// The folder with the user's own code. Each solution in it makes one package. After a solution is created it
/// is the user's: only the file with the versions of our packages is ever written again.
/// </summary>
/// <param name="root">Holds one folder per solution.</param>
/// <param name="version">The version of our packages that the solutions use.</param>
/// <param name="programs">Finds the programs that can open a solution.</param>
/// <param name="start">Starts a program with what it opens, a folder or a file.</param>
/// <param name="startAt">Starts it with other arguments, to show a line in a file. Without this, only the solution opens.</param>
internal sealed partial class CustomCode(
	string root,
	string version,
	Func<ImmutableArray<InstalledProgram>> programs,
	Action<string, string> start,
	Action<string, IReadOnlyList<string>>? startAt = null) : ICustomCode
{
	/// <summary>In the folder of a solution from before they were packages: the id of the profile it was for.</summary>
	public const string OwnerFile = ".sharpsticks-profile";

	/// <summary>The one for all profiles from that time.</summary>
	public const string OldGlobal = "globals";

	/// <summary>The program that was used last.</summary>
	private const string ChoiceFile = ".open-with";

	private const string TemporaryPrefix = ".new-";

	private readonly Lock _Gate = new();
	private readonly ExtensionFile _File = new(Path.GetFullPath(Path.Combine(root, "..", ExtensionFile.Name)));

	/// <summary>SHARPSTICKS_CUSTOM names another folder, for trying things without touching the real one.</summary>
	public static string DefaultRoot { get; } =
		Environment.GetEnvironmentVariable("SHARPSTICKS_CUSTOM") is { Length: > 0 } folder
			? Path.GetFullPath(folder)
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "sharpsticks", "custom");

	/// <summary>The packages of the user, next to the root. The NuGet.Config of each solution names it relative to itself.</summary>
	private string PackageFolder => Path.GetFullPath(Path.Combine(root, "..", "packages"));

	public ImmutableArray<CodeProgram> Programs()
	{
		var last = LastChoice();
		return [..programs().OrderByDescending(static program => program.IsChosen).ThenByDescending(program => program.Id == last).Select(static program => new CodeProgram { Id = program.Id, Name = program.Name })];
	}

	public ImmutableArray<CodeSolution> Solutions() => Try<ImmutableArray<CodeSolution>>(() =>
	{
		var record = _File.Read();
		return
		[
			// One that may run wins over a copy of it.
			..Folders().Select(folder => Read(folder, record)).OfType<CodeSolution>().OrderByDescending(static solution => solution.IsTrusted),
		];
	});

	/// <summary>Null if there is no project for profiles in the folder.</summary>
	private static CodeSolution? Read(string folder, ExtensionRecord record)
	{
		var project = ProjectOf(folder);
		if (!File.Exists(project))
		{
			return null;
		}

		var owner = Path.Combine(folder, OwnerFile);
		var ownerId = File.Exists(owner) ? File.ReadAllText(owner).Trim() : null;
		// The project's own settings come after those for all projects.
		var values = Properties(Path.Combine(folder, "Directory.Build.props")).Concat(Properties(project))
			.GroupBy(static property => property.Name).ToDictionary(static group => group.Key, static group => group.Last().Value);
		var assembly = Value("AssemblyName") ?? CustomCodeTemplate.ExtensionsProject;
		var isTrusted = record.Sources.Values.Any(source => source.IsTrusted(folder));
		var id = Value("PackageId") ?? assembly;
		return new()
		{
			Folder = folder,
			Id = id,
			Script = isTrusted ? ScriptOf(folder, id) : null,
			Version = Value("Version") ?? Value("VersionPrefix") ?? "1.0.0",
			IsTrusted = isTrusted,
			OldOwner = isTrusted ? null : ownerId,
			IsOld = !isTrusted && (ownerId is not null || Path.GetFileName(folder) == OldGlobal || !values.ContainsKey("PackageId")),
		};

		string? Value(string name) => values.GetValueOrDefault(name)?.Replace("$(MSBuildProjectName)", CustomCodeTemplate.ExtensionsProject);
	}

	private static IEnumerable<(string Name, string Value)> Properties(string file)
	{
		if (!File.Exists(file))
		{
			return [];
		}

		try
		{
			using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			return
			[
				..XDocument.Load(stream).Root!.Elements().Where(static group => group.Name.LocalName == "PropertyGroup").Elements()
					.Select(static property => (property.Name.LocalName, property.Value.Trim())).Where(static property => property.Item2.Length > 0),
			];
		}
		catch (XmlException)
		{
			// The build says what is wrong with it.
			return [];
		}
	}

	public static string ProjectOf(string solution) =>
		Path.Combine(solution, CustomCodeTemplate.ExtensionsProject, CustomCodeTemplate.ExtensionsProject + ".csproj");

	public string Suggest(string? name)
	{
		return ExtensionId.Suggest(name, Solutions().Where(static solution => !solution.IsOld).Select(static solution => solution.Id), id => WhyNot(id) is null);
	}

	public string? WhyNot(string id) => ExtensionId.WhyNot(id) ?? Try(() => IsInUse(id) ? "There is an extension with this id already." : null);

	private bool IsInUse(string id) =>
		!IsMissing(Path.Combine(root, id.ToLowerInvariant()))
		|| Solutions().Any(solution => IsSame(solution.Id, id) && !solution.IsOld)
		|| PackageFiles.In(PackageFolder).Any(package => IsSame(package.Id, id));

	private static bool IsSame(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

	public CodeSolution Create(string id) => Create(id, () => CustomCodeTemplate.Files(id, version));

	/// <param name="files">Only asked for once the id is known to be good.</param>
	private CodeSolution Create(string id, Func<IEnumerable<(string Name, string Text)>> files) => Try(() =>
	{
		lock (_Gate)
		{
			if (WhyNot(id) is { } reason)
			{
				throw Failure("package.id", reason);
			}

			EnsurePackageFolders();
			var folder = Path.Combine(root, id.ToLowerInvariant());
			// First, so that nobody who sees the folder has to ask about it.
			Trust(id, folder);
			WriteFiles(folder, files());
			return Read(folder, _File.Read())!;
		}
	});

	/// <summary>"soft centre" gives SoftCentre. Empty if there is nothing in it that a name can have.</summary>
	public static string ClassNameOf(string text) => text.Normalize(NormalizationForm.FormD).Any(char.IsAsciiLetter) ? ExtensionId.StemFor(text) : string.Empty;

	public string? WhyNotClass(string? folder, CustomClassKind kind, string name) => Try(() =>
	{
		var project = folder is null ? null : Path.GetDirectoryName(ProjectOf(folder));
		return CustomCodeTemplate.WhyNotClass(kind, ClassNameOf(name),
			project is null ? null : Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
				.Where(file => Path.GetRelativePath(project, file).Split('\\', '/')[0] is not ("bin" or "obj")).Select(File.ReadAllText));
	});

	public CustomCodePlace AddClass(string folder, CustomClassKind kind, string name) => Try(() =>
	{
		lock (_Gate)
		{
			if (WhyNotClass(folder, kind, name) is { } reason)
			{
				throw Failure("custom.class", reason);
			}

			var solution = Read(folder, _File.Read()) ?? throw Failure("custom.folder", "This folder has no code.");
			var className = ClassNameOf(name);
			var file = Path.Combine(Path.GetDirectoryName(ProjectOf(folder))!, $"{className}.cs");
			var tests = Path.Combine(folder, CustomCodeTemplate.TestsProject);
			var test = Path.Combine(tests, $"{className}Tests.cs");
			if (File.Exists(file) || File.Exists(test))
			{
				throw Failure("custom.class", $"There is a file {className}.cs or {className}Tests.cs already.");
			}

			var (code, testCode) = CustomCodeTemplate.NewClass(kind, className, solution.Id);
			// The user may have removed the tests.
			if (File.Exists(Path.Combine(tests, $"{CustomCodeTemplate.TestsProject}.csproj")))
			{
				File.WriteAllText(test, testCode);
			}

			// Last, because saving it starts a build.
			File.WriteAllText(file, code);
			return new CustomCodePlace { File = Path.GetRelativePath(root, file).Replace('\\', '/') };
		}
	});

	public void Trust(string id, string folder) =>
		_File.Update(record => record.With(id, record.Source(id) with { Folder = Path.GetFileName(folder) }));

	public CodeSolution Convert(string folder, string id) => Try(() =>
	{
		lock (_Gate)
		{
			if (Solutions().FirstOrDefault(solution => IsSame(solution.Folder, folder)) is not { IsOld: true } old)
			{
				throw Failure("custom.folder", "This folder has no code that needs an id.");
			}

			// The user may have given it one already, and packed it by hand.
			if ((IsSame(old.Id, id) ? ExtensionId.WhyNot(id) : WhyNot(id)) is { } reason)
			{
				throw Failure("package.id", reason);
			}

			EnsurePackageFolders();
			KeepVersions(folder);
			var project = ProjectOf(folder);
			SafeWrite.Replace(project, WithId(File.ReadAllText(project), id));
			Trust(id, folder);
			return Read(folder, _File.Read())!;
		}
	});

	public void FinishConversion(CodeSolution solution, string? restore) => Try(() =>
	{
		if (restore is null)
		{
			File.Delete(Path.Combine(solution.Folder, OwnerFile));
			return true;
		}

		SafeWrite.Replace(ProjectOf(solution.Folder), restore);
		_File.Update(record => record.With(solution.Id, record.Source(solution.Id) with { Folder = null }));
		return true;
	});

	public string ReadProject(string folder) => Try(() => File.ReadAllText(ProjectOf(folder)));

	/// <summary>As text, so that everything else in the project stays as the user has written it.</summary>
	private static string WithId(string project, string id)
	{
		if (PackageIdElement().Match(project) is { Success: true } known)
		{
			return $"{project[..known.Index]}<PackageId>{id}</PackageId>{project[(known.Index + known.Length)..]}";
		}

		var version = project.Contains("<Version>", StringComparison.Ordinal) ? string.Empty : "\n    <Version>1.0.0</Version>";
		var lines = $"\n    <!-- The id and the version of the package. -->\n    <PackageId>{id}</PackageId>{version}";
		var lineEnd = project.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
		if (PropertyGroup().Match(project) is { Success: true } group)
		{
			return project.Insert(group.Index + group.Length, lines.ReplaceLineEndings(lineEnd));
		}

		var start = ProjectElement().Match(project);
		return start.Success
			? project.Insert(start.Index + start.Length, $"\n  <PropertyGroup>{lines}\n  </PropertyGroup>\n".ReplaceLineEndings(lineEnd))
			: throw Failure("custom.folder", $"The project {CustomCodeTemplate.ExtensionsProject}.csproj can’t be changed.");
	}

	[GeneratedRegex("<PackageId>.*?</PackageId>")]
	private static partial Regex PackageIdElement();

	[GeneratedRegex(@"<PropertyGroup\s*>")]
	private static partial Regex PropertyGroup();

	[GeneratedRegex(@"<Project\b[^>]*>")]
	private static partial Regex ProjectElement();

	/// <summary>NuGet refuses to restore if a folder of its configuration is missing.</summary>
	private void EnsurePackageFolders()
	{
		Directory.CreateDirectory(root);
		Directory.CreateDirectory(PackageFolder);
	}

	/// <summary>The full path of a file in the solution.</summary>
	/// <exception cref="ProfileException">It isn't there, or isn't in this solution.</exception>
	private string FileIn(string folder, string file)
	{
		var path = Path.GetFullPath(Path.Combine(root, file));
		var inFolder = Path.GetRelativePath(folder, path);
		return Path.IsPathRooted(inFolder) || inFolder.StartsWith("..", StringComparison.Ordinal) || !File.Exists(path)
			? throw Failure("custom.file", $"The file {file} was not found in your code.")
			: path;
	}

	public string? Open(string folder, string program, CustomCodePlace? place = null)
	{
		var file = place is null ? null : FileIn(folder, place.File);
		if (programs().FirstOrDefault(known => known.Id == program) is not { } found)
		{
			throw Failure("custom.program", "This program was not found on this PC. Choose another one.");
		}

		Try(() =>
		{
			EnsurePackageFolders();
			KeepVersions(folder);
			return true;
		});
		try
		{
			var solution = found.OpensSolution ? Solution(folder) ?? folder : folder;
			if (file is not null && startAt is not null && CodePrograms.ArgumentsFor(found, solution, file, place!.Line ?? 1) is { } arguments)
			{
				startAt(found.Path, arguments);
			}
			else
			{
				start(found.Path, solution);
			}
		}
		catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException)
		{
			throw Failure("custom.start", $"{found.Name} doesn’t start: {exception.Message}");
		}

		try
		{
			File.WriteAllText(Path.Combine(root, ChoiceFile), found.Id);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Only the order of the list depends on it.
		}

		return file is null || CodePrograms.ShowsLine(found) ? null : $"{file}{(place!.Line is { } line ? $":{line}" : null)}";
	}

	private string? LastChoice()
	{
		try
		{
			return File.ReadAllText(Path.Combine(root, ChoiceFile)).Trim();
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	private static string? Solution(string folder) =>
		Directory.EnumerateFiles(folder, "*.slnx").Concat(Directory.EnumerateFiles(folder, "*.sln")).FirstOrDefault();

	private IEnumerable<string> Folders() =>
		Directory.Exists(root)
			? Directory.EnumerateDirectories(root).Where(static folder => !Path.GetFileName(folder).StartsWith('.')).Order(StringComparer.Ordinal)
			: [];

	private static bool IsMissing(string folder) =>
		!Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any();

	private void WriteFiles(string folder, IEnumerable<(string Name, string Text)> files)
	{
		// Written elsewhere and then moved: a folder that exists is taken as complete.
		var temporary = Path.Combine(root, $"{TemporaryPrefix}{Guid.NewGuid():N}");
		try
		{
			foreach (var (name, text) in files)
			{
				var path = Path.Combine(temporary, name);
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				File.WriteAllText(path, text);
			}

			if (Directory.Exists(folder))
			{
				// It is empty. This fails if it no longer is.
				Directory.Delete(folder);
			}

			Directory.Move(temporary, folder);
		}
		catch
		{
			if (Directory.Exists(temporary))
			{
				Directory.Delete(temporary, recursive: true);
			}

			throw;
		}
	}

	public void KeepVersions(string folder)
	{
		// Without this file, the user has arranged the versions in some other way.
		if (!File.Exists(Path.Combine(folder, CustomCodeTemplate.CentralVersionsFile)))
		{
			return;
		}

		var path = Path.Combine(folder, CustomCodeTemplate.OurVersionsFile);
		var text = CustomCodeTemplate.OurVersions(version);
		if (!File.Exists(path) || File.ReadAllText(path) != text)
		{
			SafeWrite.Replace(path, text);
		}
	}

	private static T Try<T>(Func<T> action)
	{
		try
		{
			return action();
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Failure("custom.folder", $"The folder for your own code can’t be used: {exception.Message}");
		}
	}

	private static ProfileException Failure(string code, string message) =>
		new(new ProfileProblem { Severity = ProblemSeverity.Error, Code = code, Path = string.Empty, Message = message });
}

/// <summary>The id of a package with the user's own code, and the names in that code that come from it.</summary>
internal static partial class ExtensionId
{
	private const int MaxLength = 100;
	private const int MaxStem = 40;

	/// <summary>In an id of somebody else, between their name and what the extension is for.</summary>
	private const string Ours = ".SharpSticks.";

	/// <summary>Until the user has said who they are.</summary>
	private const string Nobody = "YourName";

	/// <summary>For texts that say how an id looks.</summary>
	public const string Example = $"{Nobody}{Ours}ButtonBox";

	/// <summary>Why nobody can make an extension with this id, whatever there is on this PC. Null if it is fine.</summary>
	public static string? WhyNot(string id)
	{
		if (id.Length == 0)
		{
			return $"An extension needs an id, such as {Example}.";
		}

		if (id.Length > MaxLength)
		{
			return $"An id has at most {MaxLength} characters.";
		}

		if (!Valid().IsMatch(id))
		{
			return "An id has letters from A to Z, digits and underscores, with single dots or dashes between them.";
		}

		if (id.StartsWith("SharpSticks.", StringComparison.OrdinalIgnoreCase) || id.Equals("SharpSticks", StringComparison.OrdinalIgnoreCase))
		{
			return $"Ids that start with SharpSticks are for the packages of SharpSticks itself. Put a name of yours before it, such as {Example}.";
		}

		// The folder has the name of the id, and Windows opens a device for these, whatever comes after the dot.
		var first = id.Split('.')[0].ToLowerInvariant();
		return first is "con" or "prn" or "aux" or "nul" || first.Length == 4 && first[..3] is "com" or "lpt" && char.IsDigit(first[^1])
			? $"Windows doesn’t allow a folder that starts with {id.Split('.')[0]}."
			: null;
	}

	/// <summary>
	/// An id for a new extension. All extensions have the same form: who has made it, SharpSticks, and what it is for. So it is at home
	/// beside those of others on nuget.org, and nobody takes it for one of SharpSticks itself.
	/// </summary>
	/// <param name="name">What it is for. Null if nobody has said that.</param>
	/// <param name="own">The ids of the user's own code. A name that was used in them before is used again.</param>
	/// <param name="isFree">Whether nothing has an id yet.</param>
	public static string Suggest(string? name, IEnumerable<string> own, Func<string, bool> isFree)
	{
		var maker = own.Select(static id => id.IndexOf(Ours, StringComparison.OrdinalIgnoreCase) is > 0 and var at ? id[..at] : null).FirstOrDefault(static before => before is not null) ?? Nobody;
		var stem = name?.Normalize(NormalizationForm.FormD).Any(char.IsAsciiLetterOrDigit) == true ? StemFor(name) : "Extensions";
		return Enumerable.Range(1, int.MaxValue).Select(number => $"{maker}{Ours}{stem}{(number > 1 ? number.ToString(CultureInfo.InvariantCulture) : string.Empty)}").First(isFree);
	}

	/// <summary>"In The Black" gives InTheBlack.</summary>
	public static string StemFor(string name)
	{
		var stem = new StringBuilder();
		var isStart = true;
		// Without accents, which an id can't have.
		foreach (var letter in name.Normalize(NormalizationForm.FormD))
		{
			if (char.IsAsciiLetterOrDigit(letter))
			{
				stem.Append(isStart ? char.ToUpperInvariant(letter) : letter);
				isStart = false;
			}
			else if (CharUnicodeInfo.GetUnicodeCategory(letter) is not UnicodeCategory.NonSpacingMark)
			{
				isStart = true;
			}
		}

		return stem.Length == 0 ? "My" : stem.ToString(0, Math.Min(stem.Length, MaxStem));
	}

	/// <summary>The id as a namespace: <c>4-axes.Extensions</c> gives <c>_4_axes.Extensions</c>.</summary>
	public static string NamespaceOf(string id)
	{
		var parts = id.Replace('-', '_').Split('.').Select(static part => char.IsDigit(part[0]) || _Keywords.Contains(part) ? "_" + part : part).ToArray();
		// Each of them is looked at before the names that the code gets from somewhere else.
		return string.Join('.', parts.Select(static part => _Hiding.Contains(part) ? part + "_" : part));
	}

	/// <summary>In front of the names that profiles store: <c>Hunternet2.Extensions</c> gives hunternet2, and <c>Acme.SharpSticks.ButtonBox</c> gives acme.buttonbox.</summary>
	public static string PrefixOf(string id)
	{
		const string usual = ".Extensions";
		return (id.EndsWith(usual, StringComparison.OrdinalIgnoreCase) ? id[..^usual.Length] : id).ToLowerInvariant().Replace(Ours.ToLowerInvariant(), ".");
	}

	[GeneratedRegex(@"^[A-Za-z0-9_]+([.-][A-Za-z0-9_]+)*\z")]
	private static partial Regex Valid();

	/// <summary>A namespace with one of these names would hide what the code in it needs.</summary>
	private static readonly ImmutableHashSet<string> _Hiding =
		ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "System", "Microsoft", "Xunit", "Mouse", "Keyboard", "Axis");

	private static readonly ImmutableHashSet<string> _Keywords =
	[
		"abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default",
		"delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto",
		"if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out",
		"override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc",
		"static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using",
		"virtual", "void", "volatile", "while",
	];
}
