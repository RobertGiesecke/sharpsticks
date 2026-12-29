using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace SharpSticks.App;

/// <summary>
/// The files that projects and scripts name in other folders. Only what is written there as a path: reading it doesn't
/// run MSBuild, so paths with other properties than those for the file's own folder are left out.
/// </summary>
internal static partial class SourceReferences
{
	/// <summary>A pattern can mean a whole drive.</summary>
	private const int MostFiles = 5000;

	private static readonly StringComparer _Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

	/// <summary>What the files refer to, and what that refers to, in an order that is always the same.</summary>
	/// <param name="files">Projects, files that they import, and other source files, which refer to nothing.</param>
	/// <param name="folder">What is in it is left out.</param>
	/// <exception cref="IOException">A file can't be read.</exception>
	/// <exception cref="UnauthorizedAccessException">A file can't be read.</exception>
	public static IReadOnlyList<string> Outside(IEnumerable<string> files, string folder) =>
		Follow(files.Where(IsProject).SelectMany(OfProject), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar);

	/// <summary>The same for what a script names in its <c>#:project</c> and <c>#:include</c> lines.</summary>
	/// <inheritdoc cref="Outside" path="/exception"/>
	public static IReadOnlyList<string> OfScript(string path, string text) => Follow(
		Directive().Matches(text).SelectMany(line => Resolve(path, line.Groups["path"].Value, isProject: line.Groups["kind"].Value == "project"))
			.Where(file => !_Paths.Equals(file, Path.GetFullPath(path))), null);

	private static List<string> Follow(IEnumerable<string> first, string? without)
	{
		var seen = new HashSet<string>(_Paths);
		var found = new List<string>();
		var waiting = new Queue<string>(first);
		while (found.Count < MostFiles && waiting.TryDequeue(out var file))
		{
			if ((without is not null && file.StartsWith(without, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
			    || !seen.Add(file))
			{
				continue;
			}

			found.Add(file);
			if (IsProject(file))
			{
				foreach (var other in OfProject(file))
				{
					waiting.Enqueue(other);
				}
			}
		}

		found.Sort(StringComparer.Ordinal);
		return found;
	}

	private static bool IsProject(string file) => Path.GetExtension(file).ToLowerInvariant() is ".csproj" or ".props" or ".targets";

	private static IEnumerable<string> OfProject(string file)
	{
		XDocument project;
		try
		{
			using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			project = XDocument.Load(stream);
		}
		catch (XmlException)
		{
			// The build says what is wrong with it.
			return [];
		}

		return project.Descendants().SelectMany(element => element.Name.LocalName switch
		{
			"ProjectReference" => Resolve(file, element.Attribute("Include")?.Value, isProject: true),
			"Import" => Resolve(file, element.Attribute("Project")?.Value),
			"HintPath" => Resolve(file, element.Value),
			"PackageReference" or "PackageVersion" or "FrameworkReference" or "Using" or "InternalsVisibleTo" => [],
			_ => Resolve(file, element.Attribute("Include")?.Value),
		});
	}

	/// <summary>The files that are there for a path or a pattern, or for several with semicolons between them.</summary>
	/// <param name="from">The file that says it.</param>
	/// <param name="paths">As it is written there.</param>
	/// <param name="isProject">Stands for all source files beside the project too.</param>
	private static IEnumerable<string> Resolve(string from, string? paths, bool isProject = false)
	{
		var folder = Path.GetDirectoryName(Path.GetFullPath(from))!;
		foreach (var part in (paths ?? string.Empty).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
		{
			var path = OwnFolder().Replace(part, _ => folder + "/").Replace('\\', '/');
			if (path.Contains("$(") || path.Contains("@(") || path.Contains("%(") || path.Contains("://") || path.Contains('\0'))
			{
				continue;
			}

			var pattern = path.IndexOfAny(['*', '?']);
			if (pattern >= 0)
			{
				var start = path.LastIndexOf('/', pattern) + 1;
				var below = Path.GetFullPath(Path.Combine(folder, path[..start]));
				foreach (var file in Directory.Exists(below)
					         ? Below(below, Path.GetFileName(path), isDeep: path.IndexOf('/', pattern) >= 0)
					         : [])
				{
					yield return file;
				}

				continue;
			}

			var full = Path.GetFullPath(Path.Combine(folder, path));
			// A script may name the folder of a project.
			if (isProject && Directory.Exists(full))
			{
				foreach (var file in Below(full, "*", isDeep: true))
				{
					yield return file;
				}
			}
			else if (File.Exists(full))
			{
				yield return full;
				foreach (var file in isProject ? Below(Path.GetDirectoryName(full)!, "*", isDeep: true) : [])
				{
					yield return file;
				}
			}
		}
	}

	private static IEnumerable<string> Below(string folder, string pattern, bool isDeep) =>
		Directory.EnumerateFiles(folder, pattern).Where(static file => Path.GetExtension(file) is not (".md" or ".user"))
			.Concat(isDeep
				? Directory.EnumerateDirectories(folder).Where(static sub => IsSource(Path.GetFileName(sub))).SelectMany(sub => Below(sub, pattern, isDeep: true))
				: [])
			.Take(MostFiles);

	/// <summary>Not what a build has made, and not what other programs keep there.</summary>
	public static bool IsSource(string folderName) => !folderName.StartsWith('.') && folderName.ToLowerInvariant() is not ("bin" or "obj");

	[GeneratedRegex(@"^#:(?<kind>project|include)[ \t]+(?<path>[^\r\n]+?)[ \t]*\r?$", RegexOptions.Multiline)]
	private static partial Regex Directive();

	[GeneratedRegex(@"\$\((MSBuildThisFileDirectory|MSBuildProjectDirectory)\)[\\/]?", RegexOptions.IgnoreCase)]
	private static partial Regex OwnFolder();
}
