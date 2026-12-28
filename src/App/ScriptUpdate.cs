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

	/// <summary>Where NuGet keeps the packages of this user.</summary>
	public static string DefaultPackages =>
		Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } folder
			? folder
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

	/// <summary>What would be changed, or null if this can't be done.</summary>
	/// <param name="isMissing">No version is installed that can export and has all packages of the script.</param>
	/// <exception cref="IOException">The script can't be read.</exception>
	/// <exception cref="UnauthorizedAccessException">The script can't be read.</exception>
	public ScriptUpdate? Find(string script, out bool isMissing)
	{
		var text = ScriptText.Read(script);
		isMissing = false;
		if (Names(text) is not { } names)
		{
			return null;
		}

		var version = Versions(names).FirstOrDefault();
		isMissing = version is null;
		return version is not null && Change(script, text, version) is { Changes.IsEmpty: false } change
			? new() { Version = version, Lines = change.Changes }
			: null;
	}

	/// <summary>Writes the script with this version.</summary>
	/// <param name="version">As <see cref="Find"/> gave it.</param>
	/// <exception cref="ProfileException">Nothing was changed.</exception>
	public void Apply(string script, string version)
	{
		try
		{
			// Looked up again: the version comes from the page, and time has passed.
			var text = ScriptText.Read(script);
			if (Names(text) is not { } names || !Versions(names).Contains(version, StringComparer.OrdinalIgnoreCase)
			    || Change(script, text, version) is not { Changes.IsEmpty: false } change)
			{
				throw Failure($"The script can’t be updated to {version} anymore. It was not changed. Import it again.");
			}

			text.Write(script, change.Text);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Failure($"The script can’t be changed, so nothing was imported: {exception.Message}");
		}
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

	/// <summary>The installed versions that can export and have all these packages, the newest first.</summary>
	// By the folder's time, because the versions of test builds ("debug19", "preview.3") don't sort by age.
	//TODO: prefer the version of this app, and search online if none is installed (handover, step 5).
	private IEnumerable<string> Versions(List<string> names)
	{
		var folder = new DirectoryInfo(PackageFolder(Library));
		return !folder.Exists
			? []
			: folder.EnumerateDirectories()
				.Where(static version => VersionName().IsMatch(version.Name))
				.OrderByDescending(static version => version.LastWriteTimeUtc)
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

	private (string Text, ImmutableArray<ScriptLineChange> Changes) Change(string script, ScriptText text, string version)
	{
		var lines = text.Lines;
		var directives = Directives(lines);

		// A package may be named only once. Lines that have the version already stay as they are.
		var named = directives.Select(static line => Package().Match(line.Text))
			.Where(match => match.Success && match.Groups["version"].Value.Equals(version, StringComparison.OrdinalIgnoreCase))
			.Select(static match => match.Groups["id"].Value)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		var newLine = lines.Select(static line => line.End).FirstOrDefault(static end => end.Length > 0) ?? Environment.NewLine;
		var changes = ImmutableArray.CreateBuilder<ScriptLineChange>();
		var result = new StringBuilder();
		foreach (var line in lines)
		{
			if (!directives.Contains(line) || NewPackage(script, line.Text, version) is not { } id)
			{
				result.Append(line.Text).Append(line.End);
				continue;
			}

			var added = named.Add(id) ? $"#:package {id}@{version}" : null;
			result.Append("//").Append(line.Text);
			if (added is not null)
			{
				result.Append(line.End.Length > 0 ? line.End : newLine).Append(added);
			}

			result.Append(line.End);
			changes.Add(new() { Old = line.Text, New = added });
		}

		return (result.ToString(), changes.ToImmutable());
	}

	/// <summary>The package that takes the place of what the line names, or null if the line stays.</summary>
	private string? NewPackage(string script, string line, string version)
	{
		if (Package().Match(line) is { Success: true } package)
		{
			return package.Groups["version"].Value.Equals(version, StringComparison.OrdinalIgnoreCase) ? null : package.Groups["id"].Value;
		}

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
		       && Prefix + Path.GetFileNameWithoutExtension(path) is var id && HasPackage(id, version)
			? id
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

	[GeneratedRegex(@"^\s*#:project\s+(?<path>.+?)\s*$", RegexOptions.IgnoreCase)]
	private static partial Regex Project();

	[GeneratedRegex(@"^[0-9][0-9A-Za-z.+-]*$")]
	private static partial Regex VersionName();

	private static ProfileException Failure(string message) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error,
		Code = "script.update",
		Path = string.Empty,
		Message = message,
	});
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
