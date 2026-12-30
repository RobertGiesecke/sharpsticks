using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Changes the #: lines of a script to a version of the library that can export. The old lines stay as
/// comments, and nothing else in the file changes, not even its encoding or line endings.
/// </summary>
/// <param name="packages">NuGet's global packages folder.</param>
internal sealed partial class ScriptUpdater(string packages)
{
	private const string Prefix = "SharpSticks.";
	private const string Library = "SharpSticks.Console";
	private const string UpdateCode = "script.update";

	/// <summary>Where NuGet keeps the packages of this user.</summary>
	public static string DefaultPackages =>
		Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } folder
			? folder
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

	/// <summary>The version of this app's own packages, which can export. It is preferred, so that a script and the app agree.</summary>
	public string? Own { get; init; }

	/// <summary>Whether a build could download a version of a package. Only asked if no version is installed that would do.</summary>
	/// <remarks>It throws a <see cref="ProfileException"/> if that can't be found out.</remarks>
	public Func<string, string, CancellationToken, Task<bool>>? IsOnline { get; init; }

	/// <summary>See <see cref="EditorServices.PackageFolder"/>.</summary>
	public Func<string, string, string?>? FolderOf { get; init; }

	/// <summary>What would be changed. Nothing if this can't be done.</summary>
	/// <exception cref="IOException">The script can't be read.</exception>
	/// <exception cref="UnauthorizedAccessException">The script can't be read.</exception>
	public async Task<FoundScriptUpdate> FindAsync(string script, CancellationToken cancellation)
	{
		var text = ScriptText.Read(script);
		if (Names(text) is not { } names)
		{
			return new();
		}

		if (Versions(names).FirstOrDefault() is { } installed)
		{
			return Found(installed, HasPackage);
		}

		const string missing = "No version that can export a setup is installed on this PC";
		if (Own is not { } own || IsOnline is null)
		{
			return new() { Missing = $"{missing}." };
		}

		try
		{
			return await OnlineAsync(script, text, names, own, cancellation).ConfigureAwait(false) is { } online
				? Found(own, (id, _) => online.Contains(id))
				: new() { Missing = $"{missing}, and nuget.org doesn’t have the one of this app, {own}." };
		}
		catch (ProfileException exception)
		{
			return new() { Missing = $"{missing}. {exception.Message}" };
		}

		FoundScriptUpdate Found(string version, Func<string, string, bool> has) => Change(script, text, version, has) is { Changes.IsEmpty: false } change
			? new() { Update = new() { Version = version, Lines = change.Changes } }
			: new();
	}

	/// <summary>Writes the script with this version.</summary>
	/// <param name="script">The path of the script.</param>
	/// <param name="version">As <see cref="FindAsync"/> gave it.</param>
	/// <param name="cancellation">Ends a search online. Nothing was changed then.</param>
	/// <exception cref="ProfileException">Nothing was changed.</exception>
	public async Task ApplyAsync(string script, string version, CancellationToken cancellation)
	{
		try
		{
			// Looked up again: the version comes from the page, and time has passed.
			var text = ScriptText.Read(script);
			Func<string, string, bool>? has = null;
			if (Names(text) is { } names)
			{
				if (Versions(names).Contains(version, StringComparer.OrdinalIgnoreCase))
				{
					has = HasPackage;
				}
				else if (version.Equals(Own, StringComparison.OrdinalIgnoreCase)
				         && await OnlineAsync(script, text, names, version, cancellation).ConfigureAwait(false) is { } online)
				{
					has = (id, _) => online.Contains(id);
				}
			}

			if (has is null || Change(script, text, version, has) is not { Changes.IsEmpty: false } change)
			{
				throw Failure($"The script can’t be updated to {version} anymore. It was not changed. Import it again.");
			}

			text.Write(script, change.Text);
		}
		catch (ProfileException exception) when (exception.Problems[0].Code != UpdateCode)
		{
			throw Failure($"The script can’t be updated to {version} right now, so it was not changed: {exception.Message}");
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Failure($"The script can’t be changed, so nothing was imported: {exception.Message}");
		}
	}

	/// <summary>
	/// The packages that the script would need and that nuget.org has in the version of this app. No other version is looked
	/// for: whether it can export, nobody could say without downloading it.
	/// </summary>
	/// <returns>Null if one is missing that the script can't do without, or if it names nothing of the library.</returns>
	private async Task<HashSet<string>?> OnlineAsync(string script, ScriptText text, List<string> names, string own, CancellationToken cancellation)
	{
		string[] projects = [..Directives(text.Lines).Select(line => ProjectPackage(script, line.Text)).OfType<string>()];
		if (IsOnline is not { } isOnline || names.Count + projects.Length == 0)
		{
			return null;
		}

		var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var id in names.Append(Library).Distinct(StringComparer.OrdinalIgnoreCase))
		{
			if (!await isOnline(id, own, cancellation).ConfigureAwait(false))
			{
				return null;
			}

			found.Add(id);
		}

		// Not each project of the library is a package.
		foreach (var id in projects.Except(found, StringComparer.OrdinalIgnoreCase).ToArray())
		{
			if (await isOnline(id, own, cancellation).ConfigureAwait(false))
			{
				found.Add(id);
			}
		}

		return found;
	}

	/// <summary>The packages of the library that the script names, or null if one has its version somewhere else.</summary>
	private static List<string>? Names(ScriptText text)
	{
		var names = new List<string>();
		foreach (var line in Directives(text.Lines))
		{
			if (Package().Match(line.Text) is { Success: true } package)
			{
				names.Add(package.Groups["id"].Value);
			}
			else if (AnyPackage().IsMatch(line.Text))
			{
				// Without a version here, such as with a Directory.Packages.props. That file isn't ours to change.
				return null;
			}
		}

		return names;
	}

	/// <summary>The installed versions that can export and have all these packages: the one of this app, then the newest first.</summary>
	// By the folder's time, because the versions of test builds ("debug19", "preview.3") don't sort by age.
	private IEnumerable<string> Versions(List<string> names)
	{
		var folder = new DirectoryInfo(PackageFolder(Library));
		return !folder.Exists
			? []
			: folder.EnumerateDirectories()
				.Where(static version => VersionName().IsMatch(version.Name))
				.OrderByDescending(version => version.Name.Equals(Own, StringComparison.OrdinalIgnoreCase))
				.ThenByDescending(static version => version.LastWriteTimeUtc)
				.Where(version => names.TrueForAll(name => HasPackage(name, version.Name)) && CanExport(version))
				.Select(static version => version.Name);
	}

	private static bool CanExport(DirectoryInfo version)
	{
		var lib = Path.Combine(version.FullName, "lib");
		return Directory.Exists(lib)
		       && Directory.EnumerateFiles(lib, Library + ".dll", SearchOption.AllDirectories).Any(ScriptImporter.KnowsExport);
	}

	// NuGet writes both in small letters.
	private string PackageFolder(string id) => Path.Combine(packages, id.ToLowerInvariant());

	private bool HasPackage(string id, string version) => Directory.Exists(Path.Combine(PackageFolder(id), version.ToLowerInvariant()));

	private (string Text, ImmutableArray<ScriptLineChange> Changes) Change(string script, ScriptText text, string version, Func<string, string, bool> has)
	{
		var lines = text.Lines;
		var directives = Directives(lines);

		// A package may be named only once. Lines that have the version already stay as they are.
		var named = directives.Select(static line => Package().Match(line.Text))
			.Where(match => match.Success && IsVersion(match, version))
			.Select(static match => match.Groups["id"].Value)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		var newLine = lines.Select(static line => line.End).FirstOrDefault(static end => end.Length > 0) ?? Environment.NewLine;

		// What each line becomes. No line: another one names the package already.
		var replaced = new Dictionary<ScriptLine, List<string>>(ReferenceEqualityComparer.Instance);
		var added = new List<string>();
		foreach (var line in lines.Where(directives.Contains))
		{
			if (NewPackage(script, line.Text, version, has) is not { } id)
			{
				continue;
			}

			replaced[line] = [];
			if (named.Add(id))
			{
				added.Add(id);
				replaced[line].Add(ScriptPackages.Line(id, version));
			}
		}

		// A property may be there only once too, so one that names other folders gets this one in addition.
		var sources = lines.Where(directives.Contains).FirstOrDefault(static line => Sources().IsMatch(line.Text));
		var about = ScriptPackages.SourceLines(added.Select(id => (id, version)), FolderOf, sources is null ? null : Sources().Match(sources.Text).Groups["value"].Value);
		if (!about.IsEmpty)
		{
			if (sources is not null && about.Any(static line => Sources().IsMatch(line)))
			{
				replaced[sources] = [..about];
			}
			else
			{
				replaced.First(static entry => entry.Value.Count > 0).Value.InsertRange(0, about);
			}
		}

		var changes = ImmutableArray.CreateBuilder<ScriptLineChange>();
		var result = new StringBuilder();
		foreach (var line in lines)
		{
			if (!replaced.TryGetValue(line, out var now))
			{
				result.Append(line.Text).Append(line.End);
				continue;
			}

			result.Append("//").Append(line.Text);
			foreach (var next in now)
			{
				result.Append(line.End.Length > 0 ? line.End : newLine).Append(next);
			}

			result.Append(line.End);
			changes.Add(new() { Old = line.Text, New = now.Count == 0 ? null : string.Join('\n', now) });
		}

		return (result.ToString(), changes.ToImmutable());
	}

	private static bool IsVersion(Match package, string version) => ScriptPackages.VersionIn(package.Groups["version"].Value).Equals(version, StringComparison.OrdinalIgnoreCase);

	/// <summary>The package that takes the place of what the line names, or null if the line stays.</summary>
	/// <param name="has">Whether there is a package in a version. Only asked for one that takes the place of a project.</param>
	private static string? NewPackage(string script, string line, string version, Func<string, string, bool> has)
	{
		if (Package().Match(line) is { Success: true } package)
		{
			return IsVersion(package, version) ? null : package.Groups["id"].Value;
		}

		return ProjectPackage(script, line) is { } id && has(id, version) ? id : null;
	}

	/// <summary>What a project of the library would be called as a package. Null for any other line.</summary>
	private static string? ProjectPackage(string script, string line)
	{
		if (Project().Match(line) is not { Success: true } project)
		{
			return null;
		}

		var path = Path.GetFullPath(project.Groups["path"].Value.Replace('\\', '/'), Path.GetDirectoryName(script)!);
		if (Directory.Exists(path))
		{
			// The line may name the folder of the project.
			path = Directory.GetFiles(path, "*.csproj") is [var only] ? only : path;
		}

		// A project of the user can have the same name, such as Shared. The library's projects are next to its Console.
		return File.Exists(path)
		       && Path.GetDirectoryName(Path.GetDirectoryName(path)) is { } source && File.Exists(Path.Combine(source, "Console", "Console.csproj"))
			? Prefix + Path.GetFileNameWithoutExtension(path)
			: null;
	}

	/// <summary>The #: lines. They are above all code, so the same text in a string further down isn't one.</summary>
	private static HashSet<ScriptLine> Directives(ImmutableArray<ScriptLine> lines)
	{
		var found = new HashSet<ScriptLine>(ReferenceEqualityComparer.Instance);
		var isComment = false;
		foreach (var line in lines)
		{
			var text = line.Text.Trim();
			if (isComment || text.StartsWith("/*", StringComparison.Ordinal))
			{
				isComment = !text.Contains("*/", StringComparison.Ordinal);
			}
			else if (text.StartsWith("#:", StringComparison.Ordinal))
			{
				found.Add(line);
			}
			else if (text.Length > 0 && !text.StartsWith("//", StringComparison.Ordinal) && !text.StartsWith('#'))
			{
				break;
			}
		}

		return found;
	}

	[GeneratedRegex(@"^\s*#:package\s+(?<id>SharpSticks\.[\w.-]+)\s*@\s*(?<version>\S+)\s*$", RegexOptions.IgnoreCase)]
	private static partial Regex Package();

	[GeneratedRegex(@"^\s*#:package\s+SharpSticks\.", RegexOptions.IgnoreCase)]
	private static partial Regex AnyPackage();

	[GeneratedRegex(@"^\s*#:property\s+" + ScriptPackages.SourcesProperty + @"\s*=\s*(?<value>.*?)\s*$", RegexOptions.IgnoreCase)]
	private static partial Regex Sources();

	[GeneratedRegex(@"^\s*#:project\s+(?<path>.+?)\s*$", RegexOptions.IgnoreCase)]
	private static partial Regex Project();

	[GeneratedRegex(@"^[0-9][0-9A-Za-z.+-]*$")]
	private static partial Regex VersionName();

	private static ProfileException Failure(string message) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error,
		Code = UpdateCode,
		Path = string.Empty,
		Message = message,
	});
}

/// <summary>What <see cref="ScriptUpdater.FindAsync"/> has found.</summary>
internal sealed record FoundScriptUpdate
{
	/// <summary>Null if there is nothing to change, or nothing to change it to.</summary>
	public ScriptUpdate? Update { get; init; }

	/// <summary>That there is no version to change to, as a sentence for the user. Null if that isn't the reason.</summary>
	public string? Missing { get; init; }
}

/// <param name="End">The line ending, empty for the last line if it has none.</param>
internal sealed record ScriptLine(string Text, string End);

/// <summary>The text of a script, and how to write another one in the same encoding.</summary>
internal sealed partial class ScriptText
{
	private readonly byte[] _Mark;
	private readonly Encoding _Encoding;

	private ScriptText(byte[] mark, Encoding encoding, string text)
	{
		(_Mark, _Encoding) = (mark, encoding);
		Lines = [..Line().Matches(text).Where(static line => line.Length > 0).Select(static line => new ScriptLine(line.Groups[1].Value, line.Groups[2].Value))];
	}

	public ImmutableArray<ScriptLine> Lines { get; }

	public static ScriptText Read(string path)
	{
		var bytes = File.ReadAllBytes(path);
		foreach (var encoding in (ReadOnlySpan<Encoding>)[Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode])
		{
			var mark = encoding.GetPreamble();
			if (bytes.AsSpan().StartsWith(mark))
			{
				return new(mark, encoding, encoding.GetString(bytes.AsSpan(mark.Length)));
			}
		}

		try
		{
			var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
			return new([], strict, strict.GetString(bytes));
		}
		catch (DecoderFallbackException)
		{
			// An old code page. Which one doesn't matter: Latin-1 gives every byte back as it was.
			return new([], Encoding.Latin1, Encoding.Latin1.GetString(bytes));
		}
	}

	/// <summary>Replaces the file in one step, so that a crash leaves the old or the new one whole.</summary>
	public void Write(string path, string text)
	{
		// A link stays a link.
		var target = File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;

		// Replacing needs rights to the folder only. A file that is protected must stay as it is.
		File.Open(target, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite).Dispose();
		var temporary = $"{target}.{Guid.NewGuid():N}.new";
		try
		{
			File.WriteAllBytes(temporary, [.._Mark, .._Encoding.GetBytes(text)]);
			if (!OperatingSystem.IsWindows())
			{
				// A script can be executable.
				File.SetUnixFileMode(temporary, File.GetUnixFileMode(target));
			}

			File.Replace(temporary, target, null);
		}
		finally
		{
			File.Delete(temporary);
		}
	}

	[GeneratedRegex(@"([^\r\n]*)(\r\n|\r|\n|\z)")]
	private static partial Regex Line();
}
