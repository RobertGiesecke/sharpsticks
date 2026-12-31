using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Where <see cref="PackageNews"/> are kept, so that nuget.org isn't asked again after each start of the app.</summary>
internal static class PackageNewsFile
{
	/// <summary>In the cache: without it, everything is only asked once more.</summary>
	private static string DefaultPath => Path.Combine(CustomBuilds.DefaultCache, "package-news.json");

	public static PackageNews Open(IPackageFeed feed, HostSettingsFile settings) => Open(feed, settings, DefaultPath);

	public static PackageNews Open(IPackageFeed feed, HostSettingsFile settings, string path) => new(feed)
	{
		IsOn = () => settings.Current.LooksForNewer,
		Kept = () => SafeRead.TextOrNull(path),
		Keep = text =>
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			SafeWrite.Replace(path, text);
		},
	};
}
