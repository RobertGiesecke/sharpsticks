using System.Text.RegularExpressions;

namespace SharpSticks.Profiles;

/// <summary>
/// The lines of a script that name its packages. Some are only in a folder of this PC, such as those of a test build of
/// the app, and a build of the script looks there only if the script says so.
/// </summary>
public static partial class ScriptPackages
{
	/// <summary>The property of a build that adds folders to the ones that NuGet knows already.</summary>
	public const string SourcesProperty = "RestoreAdditionalProjectSources";

	/// <summary>MSBuild finds the folder of whoever builds, on each system. So the script has no name of a user in it.</summary>
	private const string Home = "$([System.Environment]::GetFolderPath(SpecialFolder.UserProfile))";

	/// <summary>
	/// Exactly this version. NuGet takes the next one that it finds otherwise, with a warning that is easy to miss, and
	/// "debug27" can become "linux05".
	/// </summary>
	public static string Line(string id, string version) => $"#:package {id}@[{version}]";

	/// <summary>The version that a line names, whether it asks for exactly that one or not.</summary>
	public static string VersionIn(string text) => text is ['[', .. var exact, ']'] && !exact.Contains(',') ? exact.Trim() : text;

	/// <summary>What a script has to say about where its packages are. Nothing if nuget.org has all of them.</summary>
	/// <param name="packages">Those that the script names.</param>
	/// <param name="folderOf">The folder of a package that this PC has itself, by id and version. Null for any other package.</param>
	/// <param name="before">What the script has in <see cref="SourcesProperty"/> already. It is kept.</param>
	/// <param name="home">The folder of the user. Null: the one of who runs this.</param>
	/// <returns>Whole lines. The property is among them only if it says something new.</returns>
	public static ImmutableArray<string> SourceLines(IEnumerable<(string Id, string Version)> packages, Func<string, string, string?>? folderOf,
		string? before = null, string? home = null)
	{
		home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		var local = packages.Select(package => (package.Id, package.Version, Folder: folderOf?.Invoke(package.Id, package.Version)))
			.Where(static package => package.Folder is not null)
			.Select(package => (Name: $"{package.Id} {package.Version}", Folder: InHome(package.Folder!, home)))
			.ToArray();
		string[] known = [..(before ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
		string[] added = [..local.Select(static package => package.Folder).OfType<string>().Distinct(StringComparer.Ordinal).Except(known, StringComparer.Ordinal)];
		var lines = ImmutableArray.CreateBuilder<string>();
		if (added.Length > 0)
		{
			lines.Add($"// Not on nuget.org: {Names(local.Where(static package => package.Folder is not null))}. The SharpSticks app keeps that in the folder below, and only a PC that has it there can build this script.");
			lines.Add($"#:property {SourcesProperty}={string.Join(';', known.Concat(added))}");
		}

		if (local.Any(static package => package.Folder is null))
		{
			lines.Add($"// Not on nuget.org: {Names(local.Where(static package => package.Folder is null))}. Name the folder that has them when you build: -p:{SourcesProperty}=<folder>");
		}

		return lines.ToImmutable();

		static string Names(IEnumerable<(string Name, string? Folder)> packages) => string.Join(", ", packages.Select(static package => package.Name).Distinct());
	}

	/// <summary>Null for a folder that isn't below the one of the user: its path would be true on one PC only, and can say more than a script should.</summary>
	private static string? InHome(string folder, string home)
	{
		if (home.Length == 0)
		{
			return null;
		}

		var path = Path.GetRelativePath(home, folder).Replace('\\', '/');
		return !Path.IsPathRooted(path) && path != ".." && !path.StartsWith("../", StringComparison.Ordinal) && PlainPath.IsMatch(path) ? $"{Home}/{path}" : null;
	}

	/// <summary>Nothing that means something to MSBuild, or that ends the line.</summary>
	[GeneratedRegex(@"^[\w .\-/]+\z")]
	private static partial Regex PlainPath { get; }
}