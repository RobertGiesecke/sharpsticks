using System.Text.Json;

namespace SharpSticks.Profiles;

// Newer versions of the packages of others (app design, "Newer versions of an extension"). The app only says that there is
// one. Going over to it is up to the user, whose click also lets the code of that version run.
public sealed partial class EditorSession
{
	private const string FromFile = "file";
	private const string FromFeed = "nuget";

	/// <summary>A version that a package can go over to.</summary>
	/// <param name="Version">The version.</param>
	/// <param name="Origin"><see cref="FromFile"/> or <see cref="FromFeed"/>.</param>
	/// <param name="About">What it says about itself.</param>
	/// <param name="IsOurs">See <see cref="FoundPackage.IsOurs"/>. Never for a file.</param>
	private sealed record NewerVersion(string Version, string Origin, PackageAbout About, bool IsOurs = false);

	private PackageNews News() => Services.News ?? throw Refused("feed.unavailable", "Extensions on nuget.org can’t be searched from here.");

	private static LocalPackage[] VersionsOf(ImmutableArray<LocalPackage> local, string packageId) => [..local.Where(known => ProfileIds.Comparer.Equals(known.Id, packageId))];

	/// <summary>Where a version is from. One that nobody knows anything about could only be from nuget.org.</summary>
	/// <param name="versions">Those of the package in the folders of the user, and those that were made here.</param>
	private static string OriginOf(IExtensionPackages packages, LocalPackage[] versions, string packageId, string version) =>
		versions.Any(known => ProfileIds.Comparer.Equals(known.Version, version)) ? FromFile
		: packages.IsFromFeed(packageId, version) || versions.Length == 0 ? FromFeed
		: FromFile;

	/// <summary>Whoever uses releases only hears of releases. A debug version is never for others.</summary>
	private static bool Fits(IExtensionPackages packages, string version, string used) =>
		!packages.IsDebug(version) && (PackageLook.IsPreview(used) || !PackageLook.IsPreview(version));

	/// <summary>More than anybody would choose from.</summary>
	private const int MaxOnline = 50;

	/// <summary>What nuget.org has for somebody with this version, as far as it was asked. The newest first.</summary>
	private ImmutableArray<string> OnlineOf(IExtensionPackages packages, LocalPackage[] versions, PackageDto package) =>
		OriginOf(packages, versions, package.Id, package.Version) == FromFeed && Services.News?.Of(package.Id)?.Package is { } found
			? [..found.Versions.Where(version => Fits(packages, version, package.Version)).Take(MaxOnline)]
			: [];

	/// <summary>The newest version that comes after the one in the list. Null if there is none, or for code that is here itself.</summary>
	private NewerVersion? NewerOf(ICustomCode custom, IExtensionPackages packages, LocalPackage[] versions, PackageDto package)
	{
		if (package.Follow || package.Global || package.Version == PackageDto.NothingBuilt || SolutionOf(custom, package.Id) is not null || packages.ScriptOf(package.Id) is not null)
		{
			return null;
		}

		// One that is still being copied can't be read yet. It is looked at again when that is done.
		var here = versions.Where(known => !known.IsDebug && IsNewer(known.Version)).Select(known => (known.Version, About: packages.AboutOf(package.Id, known.Version))).FirstOrDefault(static known => known.About is not null);
		var online = OnlineOf(packages, versions, package).FirstOrDefault(IsNewer);
		if (online is null || here.Version is not null && !packages.IsNewer(online, here.Version))
		{
			return here.Version is null ? null : new(here.Version, FromFile, here.About!);
		}

		var look = Services.News!.Of(package.Id)!;
		// Anybody can write any author into a package. The accounts are checked.
		return new(online, FromFeed, (look.About.GetValueOrDefault(online) ?? new()) with { By = look.Package!.Maker }, look.Package.IsOurs);

		bool IsNewer(string version) => packages.IsNewer(version, package.Version) && Fits(packages, version, package.Version);
	}

	/// <summary>It was made for a newer SharpSticks than this one, so it can't be built in.</summary>
	private static bool IsTooNew(IExtensionPackages packages, PackageAbout? about) => about?.Needs is { } needs && packages.IsNewer(needs, packages.Library);

	/// <summary>The versions that can't be chosen. Of those on nuget.org, only the newest say what they need.</summary>
	private void WriteTooNew(Utf8JsonWriter json, IExtensionPackages packages, LocalPackage[] versions, PackageDto package)
	{
		var look = Services.News?.Of(package.Id);
		json.WriteStartArray("tooNew");
		foreach (var version in versions.Where(known => !known.IsDebug && IsTooNew(packages, packages.AboutOf(package.Id, known.Version))).Select(static known => known.Version)
			         .Concat(OnlineOf(packages, versions, package).Where(version => IsTooNew(packages, look?.About.GetValueOrDefault(version)))).Distinct(ProfileIds.Comparer))
		{
			json.WriteStringValue(version);
		}

		json.WriteEndArray();
	}

	private static void WriteNewer(Utf8JsonWriter json, IExtensionPackages packages, NewerVersion? newer)
	{
		if (newer is null)
		{
			return;
		}

		json.WriteStartObject("update");
		json.WriteString("version", newer.Version);
		json.WriteString("origin", newer.Origin);
		json.WriteString("by", newer.About.By);
		json.WriteBoolean("ours", newer.IsOurs);
		json.WriteString("notes", newer.About.Notes);
		json.WriteBoolean("tooNew", IsTooNew(packages, newer.About));
		json.WriteEndObject();
	}

	/// <summary>
	/// Asks nuget.org at once about a package that is from there. The list says then what there is. The answer has the
	/// <c>newer</c> version, or null, and whether the package is there at all.
	/// </summary>
	private string LookForNewer(ICustomCode custom, IExtensionPackages packages, JsonElement root, long? id)
	{
		var news = News();
		var package = Listed(packages, root).Package;
		if (OriginOf(packages, VersionsOf(packages.Local(), package.Id), package.Id, package.Version) != FromFeed)
		{
			throw Refused("package.file", $"{package.Id} is from a file on this PC, so nuget.org isn’t asked about it.");
		}

		return Later(id, async cancellation =>
		{
			var look = await news.LookAsync(package.Id, cancellation).ConfigureAwait(false);
			TellExtensions();
			return Reply(id, json =>
			{
				json.WriteBoolean("isThere", look.Package is not null);
				json.WriteString("newer", NewerOf(custom, packages, VersionsOf(packages.Local(), package.Id), package)?.Version);
			});
		});
	}

	/// <summary>
	/// Goes over to a newer version. The request names the <c>version</c> and its <c>origin</c>, which the user has just read, so
	/// nothing else is taken, and the code of this version may run.
	/// </summary>
	private string UpdateExtension(ICustomCode custom, ICustomBuilds builds, IExtensionPackages packages, JsonElement root, long? id)
	{
		var (package, profileId, branch, isOwn) = Listed(packages, root);
		if (NewerOf(custom, packages, VersionsOf(packages.Local(), package.Id), package) is not { } newer || newer.Version != Text(root, "version") || newer.Origin != Text(root, "origin"))
		{
			TellExtensions();
			throw Refused("package.version", $"This version of {package.Id} isn’t the newest one any more. Look at it again.");
		}

		if (IsTooNew(packages, newer.About))
		{
			throw Refused("package.tooNew", $"{package.Id} {newer.Version} needs a newer SharpSticks.");
		}

		var next = package with { Version = newer.Version, Follow = false };
		builds.Agree([new() { Id = next.Id, Version = next.Version }]);
		return Changed(next, isOwn, profileId, branch, id);
	}

	/// <summary>Whether this page is the <c>first</c> to tell the user about a version. All others keep quiet then, today and later.</summary>
	private string TellNewer(JsonElement root, long? id)
	{
		var isFirst = Services.News?.Tell(PackageId(root), PathOf(root, "version")) ?? false;
		return Reply(id, json => json.WriteBoolean("first", isFirst));
	}
}
