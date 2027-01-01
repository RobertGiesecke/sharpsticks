using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Knows the #: lines of a script. For an import, it says what the build has to replace so that the script gets the
/// library of this app, which leaves the script alone. It can also write that version into the script. The old lines
/// stay as comments then, and nothing else in the file changes, not even its encoding or line endings.
/// </summary>
/// <param name="packages">NuGet's global packages folder.</param>
/// <param name="own">The version of this app's own packages. A script gets no other, so that the script and the app agree.</param>
internal sealed partial class ScriptUpdater(string packages, string own)
{
	private const string UpdateCode = "script.update";

	/// <summary>Where NuGet keeps the packages of this user.</summary>
	public static string DefaultPackages =>
		Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } folder
			? folder
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

	public string Version => own;

	/// <summary>Whether a build could download a version of a package. Only asked if it isn't on this PC.</summary>
	/// <remarks>It throws a <see cref="ProfileException"/> if that can't be found out.</remarks>
	public Func<string, string, CancellationToken, Task<bool>>? IsOnline { get; init; }

	/// <summary>See <see cref="EditorServices.PackageFolder"/>.</summary>
	public Func<string, string, string?>? FolderOf { get; init; }

	/// <summary>What a build has to replace so that all of the library is of this app's version.</summary>
	/// <remarks>What this version doesn't have stays as the script says it. If that doesn't fit, the build says so.</remarks>
	/// <exception cref="IOException">The script can't be read.</exception>
	/// <exception cref="UnauthorizedAccessException">The script can't be read.</exception>
	public async Task<ScriptLibrary> LibraryAsync(string script, CancellationToken cancellation)
	{
		var text = ScriptText.Read(script);
		var projects = Projects(script, text);
		string[] ids = [..Names(text) ?? [], ..projects.Select(static project => project.Id)];
		HashSet<string> found;
		try
		{
			found = await AvailableAsync(ids, cancellation).ConfigureAwait(false);
		}
		catch (ProfileException)
		{
			// Without the internet. What is on this PC may still be enough.
			found = new(ids.Where(IsHere), StringComparer.OrdinalIgnoreCase);
		}

		return new()
		{
			Version = own,
			Packages = [..found.Order(StringComparer.OrdinalIgnoreCase)],
			Projects = [..projects.Where(project => found.Contains(project.Id))],
		};
	}

	/// <summary>What would be changed. Null if there is nothing to change, or nothing to change it to.</summary>
	/// <exception cref="IOException">The script can't be read.</exception>
	/// <exception cref="UnauthorizedAccessException">The script can't be read.</exception>
	/// <exception cref="ProfileException">It can't be found out.</exception>
	public async Task<ScriptUpdate?> FindAsync(string script, CancellationToken cancellation)
	{
		var text = ScriptText.Read(script);
		return await ChangeAsync(script, text, cancellation).ConfigureAwait(false) is { } change ? new() { Version = own, Lines = change.Changes } : null;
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
			if (!version.Equals(own, StringComparison.OrdinalIgnoreCase)
			    || await ChangeAsync(script, text, cancellation).ConfigureAwait(false) is not { } change)
			{
				throw Failure($"The script can’t be updated to {version} anymore. It was not changed. Import it again.");
			}

			text.Write(script, change.Text);
		}
		catch (ProfileException exception) when (exception.Problems[0].Code != UpdateCode)
		{
			throw Failure($"The script can’t be updated to {version} right now, so it was not changed: {exception.Reason}");
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Failure($"The script can’t be changed, so nothing was imported: {exception.Message}");
		}
	}

	/// <returns>Null if nothing changes, or if a package that the script names isn't there in this version.</returns>
	private async Task<(string Text, ImmutableArray<ScriptLineChange> Changes)?> ChangeAsync(string script, ScriptText text, CancellationToken cancellation)
	{
		if (Names(text) is not { } names)
		{
			return null;
		}

		var found = await AvailableAsync([..names, ..Projects(script, text).Select(static project => project.Id)], cancellation).ConfigureAwait(false);
		return names.TrueForAll(found.Contains) && Change(script, text, found.Contains) is { Changes.IsEmpty: false } change ? change : null;
	}

	/// <summary>Those that a build can get in this app's version. Not each project of the library is a package.</summary>
	private async Task<HashSet<string>> AvailableAsync(IEnumerable<string> ids, CancellationToken cancellation)
	{
		var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
		{
			if (IsHere(id) || IsOnline is not null && await IsOnline(id, VersionFor(id), cancellation).ConfigureAwait(false))
			{
				found.Add(id);
			}
		}

		return found;
	}

	/// <summary>The version that goes with this app. Packages that have left the library have their own.</summary>
	private string VersionFor(string id) => LibraryPackages.FirstOwnVersion(id) ?? own;

	/// <summary>Whether the version of a package has to fit this app. One that has left the library only has to if it is from before that.</summary>
	private static bool Follows(string id, string version) => LibraryPackages.Has(id)
		|| LibraryPackages.FirstOwnVersion(id) is { } first && PackageVersion.IsVersion(ScriptPackages.VersionIn(version)) && PackageVersion.Comparer.Compare(ScriptPackages.VersionIn(version), first) < 0;

	/// <summary>In a folder of the app, or NuGet has unpacked it before.</summary>
	// NuGet writes both in small letters.
	private bool IsHere(string id) =>
		FolderOf?.Invoke(id, VersionFor(id)) is not null || Directory.Exists(Path.Combine(packages, id.ToLowerInvariant(), VersionFor(id).ToLowerInvariant()));

	/// <summary>The projects of the library that the script names, with what they are called as packages.</summary>
	private static ImmutableArray<ScriptProject> Projects(string script, ScriptText text) =>
		[..text.Lines.Where(Directives(text.Lines).Contains).Select(line => ProjectPackage(script, line.Text)).OfType<ScriptProject>()];

	/// <summary>The packages of the library that the script names, or null if one has its version somewhere else.</summary>
	private static List<string>? Names(ScriptText text)
	{
		var names = new List<string>();
		foreach (var line in Directives(text.Lines))
		{
			if (Package().Match(line.Text) is { Success: true } package)
			{
				// An extension with such a name has versions of its own.
				if (Follows(package.Groups["id"].Value, package.Groups["version"].Value))
				{
					names.Add(package.Groups["id"].Value);
				}
			}
			else if (AnyPackage().Match(line.Text) is { Success: true } any && LibraryPackages.Has(any.Groups["id"].Value))
			{
				// Without a version here, such as with a Directory.Packages.props. That file isn't ours to change.
				return null;
			}
		}

		return names;
	}

	private (string Text, ImmutableArray<ScriptLineChange> Changes) Change(string script, ScriptText text, Func<string, bool> has)
	{
		var lines = text.Lines;
		var directives = Directives(lines);

		// A package may be named only once. Lines that have the version already stay as they are.
		var named = directives.Select(static line => Package().Match(line.Text))
			.Where(match => match.Success && !IsOther(match))
			.Select(static match => match.Groups["id"].Value)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		var newLine = lines.Select(static line => line.End).FirstOrDefault(static end => end.Length > 0) ?? Environment.NewLine;

		// What each line becomes. No line: another one names the package already.
		var replaced = new Dictionary<ScriptLine, List<string>>(ReferenceEqualityComparer.Instance);
		var added = new List<string>();
		foreach (var line in lines.Where(directives.Contains))
		{
			if (NewPackage(script, line.Text, has) is not { } id)
			{
				continue;
			}

			replaced[line] = [];
			if (named.Add(id))
			{
				added.Add(id);
				replaced[line].Add(ScriptPackages.Line(id, VersionFor(id)));
			}
		}

		// A property may be there only once too, so one that names other folders gets this one in addition.
		var sources = lines.Where(directives.Contains).FirstOrDefault(static line => Sources().IsMatch(line.Text));
		var about = ScriptPackages.SourceLines(added.Select(id => (id, VersionFor(id))), FolderOf, sources is null ? null : Sources().Match(sources.Text).Groups["value"].Value);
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

	/// <summary>Whether a line names another version than the one that goes with this app.</summary>
	private bool IsOther(Match package) => package.Groups["id"].Value is var id && package.Groups["version"].Value is var version
		&& (Follows(id, version) ? !ScriptPackages.VersionIn(version).Equals(VersionFor(id), StringComparison.OrdinalIgnoreCase) : LibraryPackages.FirstOwnVersion(id) is null);

	/// <summary>The package that takes the place of what the line names, or null if the line stays.</summary>
	/// <param name="has">Whether there is a package in the version that goes with this app. Only asked for one that takes the place of a project.</param>
	private string? NewPackage(string script, string line, Func<string, bool> has)
	{
		if (Package().Match(line) is { Success: true } package)
		{
			return package.Groups["id"].Value is var id && Follows(id, package.Groups["version"].Value) && IsOther(package) ? id : null;
		}

		return ProjectPackage(script, line) is { Id: var name } && has(name) ? name : null;
	}

	/// <summary>What a project of the library would be called as a package. Null for any other line.</summary>
	private static ScriptProject? ProjectPackage(string script, string line)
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
			? new(LibraryPackages.Prefix + Path.GetFileNameWithoutExtension(path), path)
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

	[GeneratedRegex(@"^\s*#:package\s+(?<id>SharpSticks\.[\w.-]+)", RegexOptions.IgnoreCase)]
	private static partial Regex AnyPackage();

	[GeneratedRegex(@"^\s*#:property\s+" + ScriptPackages.SourcesProperty + @"\s*=\s*(?<value>.*?)\s*$", RegexOptions.IgnoreCase)]
	private static partial Regex Sources();

	[GeneratedRegex(@"^\s*#:project\s+(?<path>.+?)\s*$", RegexOptions.IgnoreCase)]
	private static partial Regex Project();

	private static ProfileException Failure(string message) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error,
		Code = UpdateCode,
		Path = string.Empty,
		Message = message,
	});
}

/// <summary>What <see cref="ScriptUpdater.LibraryAsync"/> has found.</summary>
internal sealed record ScriptLibrary
{
	public required string Version { get; init; }

	/// <summary>The packages of the library that the script needs and that this version has.</summary>
	public required ImmutableArray<string> Packages { get; init; }

	/// <summary>Those of <see cref="Packages"/> that the script names as a project.</summary>
	public required ImmutableArray<ScriptProject> Projects { get; init; }
}

/// <param name="Id">What it is called as a package.</param>
/// <param name="Path">Of the project file.</param>
internal sealed record ScriptProject(string Id, string Path);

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
