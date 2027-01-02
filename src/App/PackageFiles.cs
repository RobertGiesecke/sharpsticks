using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// The folders with package files. Releases are in the user's own folder. The debug versions are in a folder
/// below it, which belongs to the app.
/// </summary>
/// <param name="folder">The user's packages, a source of NuGet.</param>
/// <param name="nugetCache">Where NuGet keeps what it has unpacked.</param>
internal sealed class PackageFiles(string folder, string nugetCache)
{
	private const string Extension = ".nupkg";

	/// <summary>NUGET_PACKAGES names another folder, as it does for NuGet.</summary>
	public static string DefaultNuGetCache { get; } =
		Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } other
			? Path.GetFullPath(other)
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

	/// <summary>Next to the solutions with the user's code, whose NuGet.Config names it too.</summary>
	public static string DefaultFolder { get; } = Path.GetFullPath(Path.Combine(CustomCode.DefaultRoot, "..", "packages"));

	public string Folder => folder;
	public string DebugFolder { get; } = Path.Combine(folder, "dev");

	/// <summary>Folders that the user has added. Nothing is written there. Asked each time, so a change counts at once.</summary>
	public Func<IEnumerable<string>> Others { get; init; } = static () => [];

	/// <summary>NuGet refuses to restore if one of its folders is missing, such as one on a drive that is not connected.</summary>
	public IEnumerable<string> FoundOthers => Others().Where(Directory.Exists);

	/// <summary>NuGet refuses to restore if a folder of its configuration is missing.</summary>
	public void EnsureFolders() => Directory.CreateDirectory(DebugFolder);

	/// <summary>All packages, the newest version of each first.</summary>
	public ImmutableArray<LocalPackage> All() =>
	[
		..In(folder).Concat(In(DebugFolder)).Concat(FoundOthers.SelectMany(static other => In(other)).Where(static package => !package.IsDebug))
			.DistinctBy(static package => (package.Id.ToLowerInvariant(), package.Version.ToLowerInvariant())).OrderBy(static package => package.Id, StringComparer.OrdinalIgnoreCase)
			.ThenByDescending(static package => package.Version, PackageVersion.Comparer),
	];

	public static ImmutableArray<LocalPackage> In(string folder)
	{
		try
		{
			return
			[
				..new DirectoryInfo(folder).EnumerateFiles("*" + Extension)
					.Select(static file => (File: file, Name: PackageVersion.FileName().Match(file.Name)))
					.Where(static file => file.Name.Success)
					.Select(static file => new LocalPackage
					{
						Id = file.Name.Groups["id"].Value, Version = file.Name.Groups["version"].Value, At = file.File.LastWriteTimeUtc,
						IsDebug = PackageVersion.NumberOf(file.Name.Groups["version"].Value) is not null,
					}),
			];
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return [];
		}
	}

	private static string NameOf(string id, string version) => $"{id}.{version}{Extension}";

	/// <summary>The app has made this version of the user's code.</summary>
	public bool HasDebug(string id, string version) =>
		PackageVersion.IsVersion(version) && ExtensionId.WhyNot(id) is null && File.Exists(Path.Combine(DebugFolder, NameOf(id, version)));

	public bool HasRelease(string id, string version) => ReleaseOf(id, version) is not null;

	/// <summary>In the app's folder first. What is in it was chosen for the app.</summary>
	private string? ReleaseOf(string id, string version) =>
		FoundOthers.Prepend(folder).Select(from => Path.Combine(from, NameOf(id, version))).FirstOrDefault(File.Exists);

	/// <summary>The file of a package. Null if there is none.</summary>
	public string? PathOf(string id, string version) =>
		HasDebug(id, version) ? Path.Combine(DebugFolder, NameOf(id, version))
		: PackageVersion.IsId(id) && PackageVersion.IsVersion(version) ? ReleaseOf(id, version)
		: null;

	/// <summary>See <see cref="EditorServices.PackageFolder"/>.</summary>
	public string? FolderOf(string id, string version) => PathOf(id, version) is { } path ? Path.GetDirectoryName(path) : null;

	/// <summary>NuGet has unpacked this version once, and would use that again.</summary>
	public bool IsCached(string id, string version) => Directory.Exists(CacheOf(id, version));

	/// <summary>The file that NuGet has downloaded once. Null if there is none.</summary>
	public string? CachedPathOf(string id, string version) =>
		PackageVersion.IsId(id) && PackageVersion.IsVersion(version) && Path.Combine(CacheOf(id, PackageVersion.Release(version)), NameOf(id, PackageVersion.Release(version)).ToLowerInvariant()) is var path && File.Exists(path)
			? path
			: null;

	/// <summary>See <see cref="IExtensionPackages.IsFromFeed"/>. NuGet notes in its own folder where it has got a package from.</summary>
	public bool IsFromFeed(string id, string version)
	{
		if (!PackageVersion.IsId(id) || !PackageVersion.IsVersion(version) || PathOf(id, version) is not null)
		{
			return false;
		}

		var note = Path.Combine(CacheOf(id, PackageVersion.Release(version)), ".nupkg.metadata");
		try
		{
			if (!File.Exists(note))
			{
				return false;
			}

			using var json = JsonDocument.Parse(File.ReadAllBytes(note));
			return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String
			       && Uri.TryCreate(source.GetString(), UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps && address.Host == "api.nuget.org";
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			return false;
		}
	}

	private string CacheOf(string id, string version) => Path.Combine(nugetCache, id.ToLowerInvariant(), version.ToLowerInvariant());

	/// <summary>
	/// The highest number of a debug version that is anywhere on this PC. The app knows the last number itself;
	/// this is for the case that somebody has deleted its record.
	/// </summary>
	public int HighestNumber(string id) => Seen(id, DebugFolder).Select(static version => PackageVersion.NumberOf(version) ?? 0).DefaultIfEmpty().Max();

	/// <summary>The highest last number of a release that starts like this, such as <c>1.0.</c>, anywhere on this PC. 0 if there is none.</summary>
	public int HighestPatch(string id, string start) => Seen(id, folder).Select(version => PatchOf(version, start)).DefaultIfEmpty().Max();

	/// <summary>The number after the start. 0 if it is another version.</summary>
	public static int PatchOf(string version, string start) =>
		version.StartsWith(start, StringComparison.Ordinal) && int.TryParse(version.AsSpan(start.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

	/// <summary>The versions of a package in a folder and in NuGet's own.</summary>
	private IEnumerable<string> Seen(string id, string from)
	{
		string[] cached;
		try
		{
			cached = [..new DirectoryInfo(Path.Combine(nugetCache, id.ToLowerInvariant())).EnumerateDirectories().Select(static version => version.Name)];
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			cached = [];
		}

		return In(from).Where(package => string.Equals(package.Id, id, StringComparison.OrdinalIgnoreCase)).Select(static package => package.Version).Concat(cached);
	}

	/// <summary>Moves the package that a build has left in a folder of its own.</summary>
	/// <exception cref="IOException">There is none, or this version is there already.</exception>
	public void Add(string from, bool isDebug)
	{
		var file = Directory.EnumerateFiles(from, "*" + Extension).FirstOrDefault() ?? throw new IOException("The build has made no package.");
		EnsureFolders();
		File.Move(file, Path.Combine(isDebug ? DebugFolder : folder, Path.GetFileName(file)));
	}

	/// <summary>Which package a file of the user is.</summary>
	/// <param name="path">Where it is.</param>
	/// <param name="name">See <see cref="IExtensionPackages.ReadFile"/>.</param>
	/// <exception cref="ProfileException">It isn't a package, or can't be read.</exception>
	public static PackageDto ReadFile(string path, string? name = null)
	{
		// A path to another PC would send the user's name there.
		if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
		    || !path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
		{
			throw Failure("package.file", "Choose a .nupkg file on this PC.");
		}

		try
		{
			var (id, version) = ReadName(path);
			return new() { Id = id, Version = version };
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or XmlException or NotSupportedException)
		{
			throw Unusable(exception, path, name, "opened");
		}
	}

	/// <summary>Copies a file of the user.</summary>
	/// <param name="path">Where it is.</param>
	/// <param name="name">See <see cref="IExtensionPackages.ReadFile"/>.</param>
	/// <exception cref="ProfileException">It isn't a package, or can't be copied.</exception>
	public LocalPackage AddFile(string path, string? name = null)
	{
		var package = ReadFile(path, name);
		try
		{
			var (id, version) = (package.Id, package.Version);
			var target = Path.Combine(folder, NameOf(id, version));
			EnsureFolders();
			if (!string.Equals(Path.GetFullPath(path), target, StringComparison.OrdinalIgnoreCase))
			{
				if (File.Exists(target))
				{
					if (!File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(path)))
					{
						throw Failure("package.exists", $"There is another {id} {version} in your packages already. A new package needs a new version.");
					}
				}
				else
				{
					File.Copy(path, target);
				}
			}

			return new() { Id = id, Version = version, At = File.GetLastWriteTimeUtc(target) };
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unusable(exception, path, name, "copied to your packages");
		}
	}

	/// <summary>Says it in words for the user. Those of .NET are for the log.</summary>
	private static ProfileException Unusable(Exception exception, string path, string? name, string done)
	{
		// The browser may be on another system than the app, and name the file as that one does.
		var whole = name ?? path;
		var shown = $"“{PackageText.Short(whole[(whole.LastIndexOfAny(['\\', '/']) + 1)..], 100)}”";
		if (exception is FileNotFoundException or DirectoryNotFoundException)
		{
			// Asked while the user types the path, so it is nothing for the log.
			return Failure("package.file", $"There is no {shown} in this folder.");
		}

		Console.Error.WriteLine($"Can't use the package {path}: {exception.Message}");
		return Failure("package.file", exception is InvalidDataException or XmlException or NotSupportedException or EndOfStreamException
			? $"{shown} is not a package, or it is damaged."
			: $"{shown} can’t be {done}.");
	}

	/// <summary>See <see cref="IExtensionPackages.AboutOf"/>.</summary>
	public PackageAbout? AboutOf(string id, string version)
	{
		if (PathOf(id, version) is not { } path)
		{
			return null;
		}

		try
		{
			var (foundId, foundVersion, about) = Describe(path);
			return string.Equals(foundId, id, StringComparison.OrdinalIgnoreCase) && foundVersion is not null && PackageVersion.Comparer.Compare(foundVersion, version) == 0 ? about : null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or XmlException)
		{
			return null;
		}
	}

	private static (string? Id, string? Version, PackageAbout About) Describe(string path)
	{
		using var zip = ZipFile.OpenRead(path);
		var description = zip.Entries.FirstOrDefault(static entry => !entry.FullName.Contains('/') && entry.Name.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase))
		                  ?? throw new InvalidDataException("It has no description.");
		using var stream = description.Open();
		return PackageDescription.Read(stream);
	}

	/// <summary>From the description in the package, because the file can have any name.</summary>
	private static (string Id, string Version) ReadName(string path)
	{
		var (id, version, _) = Describe(path);
		// Both become part of a path.
		return id is not null && version is not null && PackageVersion.IsId(id) && PackageVersion.IsVersion(version)
			? (id, version)
			: throw new InvalidDataException("Its id or version is unusual.");
	}

	/// <summary>Removes a debug version, also from NuGet's own folder.</summary>
	public void DeleteDebug(LocalPackage package)
	{
		try
		{
			File.Delete(Path.Combine(DebugFolder, NameOf(package.Id, package.Version)));
			if (IsCached(package.Id, package.Version))
			{
				Directory.Delete(CacheOf(package.Id, package.Version), recursive: true);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Next time.
		}
	}

	private static ProfileException Failure(string code, string message) =>
		new(new ProfileProblem { Severity = ProblemSeverity.Error, Code = code, Path = string.Empty, Message = message });
}

/// <summary>The parts of NuGet's versions that the app needs.</summary>
internal static partial class PackageVersion
{
	/// <summary>In NuGet's order: 1.0.0-debug.2, 1.0.0-debug.10, 1.0.0.</summary>
	public static IComparer<string> Comparer { get; } = Comparer<string>.Create(Compare);

	public static bool IsId(string text) => text.Length <= 100 && Id().IsMatch(text);
	public static bool IsVersion(string text) => text.Length <= 100 && Version().IsMatch(text);

	/// <summary>The number of a debug version. Null for all others.</summary>
	public static int? NumberOf(string version) =>
		DebugEnd().Match(version) is { Success: true } match && int.TryParse(match.Groups["number"].Value, CultureInfo.InvariantCulture, out var number) ? number : null;

	/// <summary>1.0.0 gives 1.0.0-debug.7, and 1.0.0-beta gives 1.0.0-beta.debug.7.</summary>
	public static string Debug(string version, int number)
	{
		version = Release(version);
		return $"{version}{(version.Contains('-') ? '.' : '-')}debug.{number.ToString(CultureInfo.InvariantCulture)}";
	}

	/// <summary>As NuGet writes it in the name of the file: 1.0 is 1.0.0, and what comes after a + is only a comment.</summary>
	public static string Release(string version)
	{
		version = version.Split('+')[0].Trim();
		var end = version.IndexOf('-') is var dash and >= 0 ? dash : version.Length;
		var numbers = version[..end].Split('.').ToList();
		if (!numbers.TrueForAll(static part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
		{
			// NuGet says what is wrong with it.
			return version;
		}

		while (numbers.Count < 3)
		{
			numbers.Add("0");
		}

		if (numbers is [_, _, _, var revision] && int.Parse(revision, CultureInfo.InvariantCulture) == 0)
		{
			numbers.RemoveAt(3);
		}

		return string.Join('.', numbers.Select(static part => int.Parse(part, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture))) + version[end..];
	}

	private static int Compare(string? one, string? other)
	{
		var (first, second) = (Split(one ?? string.Empty), Split(other ?? string.Empty));
		for (var index = 0; index < Math.Max(first.Numbers.Length, second.Numbers.Length); index++)
		{
			if (Part(first.Numbers, index).CompareTo(Part(second.Numbers, index)) is var order and not 0)
			{
				return order;
			}
		}

		// A release comes after its previews.
		if (first.Labels.Length == 0 || second.Labels.Length == 0)
		{
			return second.Labels.Length.CompareTo(first.Labels.Length);
		}

		for (var index = 0; index < Math.Min(first.Labels.Length, second.Labels.Length); index++)
		{
			var isNumber = long.TryParse(first.Labels[index], CultureInfo.InvariantCulture, out var left);
			var isOtherNumber = long.TryParse(second.Labels[index], CultureInfo.InvariantCulture, out var right);
			var order = isNumber && isOtherNumber ? left.CompareTo(right)
				: isNumber != isOtherNumber ? isNumber ? -1 : 1
				: string.Compare(first.Labels[index], second.Labels[index], StringComparison.OrdinalIgnoreCase);
			if (order != 0)
			{
				return order;
			}
		}

		return first.Labels.Length.CompareTo(second.Labels.Length);

		static long Part(string[] numbers, int index) =>
			index < numbers.Length && long.TryParse(numbers[index], CultureInfo.InvariantCulture, out var number) ? number : 0;

		static (string[] Numbers, string[] Labels) Split(string version)
		{
			var parts = Release(version).Split('-', 2);
			return (parts[0].Split('.'), parts.Length > 1 ? parts[1].Split('.') : []);
		}
	}

	[GeneratedRegex(@"[-.]debug\.(?<number>\d+)\z", RegexOptions.IgnoreCase)]
	private static partial Regex DebugEnd();

	/// <summary>Everything in a text that looks like a debug version.</summary>
	[GeneratedRegex(@"\d[0-9A-Za-z.\-]*debug\.\d+", RegexOptions.IgnoreCase)]
	public static partial Regex DebugAnywhere();

	[GeneratedRegex(@"^(?<id>[A-Za-z0-9_.\-]+?)\.(?<version>\d+(\.\d+){1,3}(-[0-9A-Za-z.\-]+)?)\.nupkg\z", RegexOptions.IgnoreCase)]
	public static partial Regex FileName();

	[GeneratedRegex(@"^[A-Za-z0-9_]+([.-][A-Za-z0-9_]+)*\z")]
	private static partial Regex Id();

	[GeneratedRegex(@"^\d+(\.\d+){1,3}(-[0-9A-Za-z]([0-9A-Za-z.\-]*[0-9A-Za-z])?)?\z")]
	private static partial Regex Version();
}
