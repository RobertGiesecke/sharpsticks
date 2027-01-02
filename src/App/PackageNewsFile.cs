using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Where <see cref="PackageNews"/> and the <see cref="PackageCatalog"/> are kept, so that nuget.org isn't asked again after each start of the app.</summary>
internal static class PackageNewsFile
{
	/// <summary>In the cache: without it, everything is only asked once more.</summary>
	private static string DefaultPath => Path.Combine(CustomBuilds.DefaultCache, "package-news.json");

	private static string CatalogPath => Path.Combine(CustomBuilds.DefaultCache, "package-list.json");

	public static PackageNews Open(IPackageFeed feed, HostSettingsFile settings) => Open(feed, settings, DefaultPath);

	public static PackageNews Open(IPackageFeed feed, HostSettingsFile settings, string path) => new(feed)
	{
		IsOn = () => settings.Current.LooksForNewer,
		Kept = () => SafeRead.TextOrNull(path),
		Keep = text => Keep(path, text),
	};

	public static PackageCatalog OpenCatalog(IPackageFeed feed, HostSettingsFile settings) => new(feed)
	{
		// One setting for both: whether the app asks nuget.org by itself.
		IsOn = () => settings.Current.LooksForNewer,
		Kept = static () => SafeRead.TextOrNull(CatalogPath),
		Keep = static text => Keep(CatalogPath, text),
	};

	private static void Keep(string path, string text)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		SafeWrite.Replace(path, text);
	}
}
