using System.Text.Json;

namespace SharpSticks.Profiles;

// Extensions that fit the devices and games of this PC (app design, "Suggested extensions"). The app gives the page all that
// could fit anything, and the page finds what fits its profile. nuget.org is only ever asked for the whole list.
public sealed partial class EditorSession
{
	/// <summary>The user wants suggestions. Without settings, nobody has said no.</summary>
	private bool Suggests => Services.Settings?.SuggestsExtensions ?? true;

	/// <summary>What nuget.org has for some device or game, as far as it can be used here.</summary>
	private void WriteSuggestions(Utf8JsonWriter json, IExtensionPackages packages)
	{
		json.WriteStartObject("suggestions");
		json.WriteBoolean("on", Suggests);
		json.WriteStartArray("hidden");
		foreach (var package in Services.Settings?.NotSuggested ?? [])
		{
			json.WriteStringValue(package);
		}

		json.WriteEndArray();
		json.WriteStartArray("online");
		if (Suggests && Services.Catalog is { } catalog && catalog.IsOn())
		{
			var needs = catalog.Needs;
			foreach (var package in catalog.Known)
			{
				// One that hasn't been read yet comes a moment later.
				if (LibraryPackages.IsNoExtension(package.Id) || !needs.TryGetValue(PackageCatalog.KeyOf(package), out var need)
				    || need.Length > 0 && packages.IsNewer(need, packages.Library) || PackageFit.Of(package.Tags) is { IsForDevices: false, IsForGames: false })
				{
					continue;
				}

				// Its details ask for it once it is added.
				_Found.TryAdd(package.Id, package);
				WriteFound(json, package);
			}
		}

		json.WriteEndArray();
		json.WriteEndObject();
	}

	private static void WriteFound(Utf8JsonWriter json, FoundPackage package)
	{
		json.WriteStartObject();
		json.WriteString("package", package.Id);
		json.WriteString("version", package.Versions[0]);
		json.WriteString("by", package.By);
		json.WriteString("about", package.About);
		json.WriteString("title", package.Title);
		json.WriteBoolean("verified", package.IsVerified);
		json.WriteNumber("downloads", package.Downloads);
		WriteTags(json, package.Tags);
		json.WriteStartArray("versions");
		foreach (var known in package.Versions)
		{
			json.WriteStringValue(known);
		}

		json.WriteEndArray();
		json.WriteEndObject();
	}

	private static void WriteTags(Utf8JsonWriter json, ImmutableArray<string> tags)
	{
		json.WriteStartArray("tags");
		foreach (var tag in tags.OrEmpty())
		{
			json.WriteStringValue(tag);
		}

		json.WriteEndArray();
	}

	/// <summary>
	/// What fits the text, the most used first. The list is compared here. Only if nothing in it fits is the text sent, as the
	/// user has typed it: nuget.org also knows what this list doesn't say, and packages that are newer than it.
	/// </summary>
	private async Task<ImmutableArray<FoundPackage>> SearchAsync(IPackageFeed feed, string text, CancellationToken cancellation)
	{
		if (Services.Catalog is not { } catalog)
		{
			return await feed.SearchAsync(text, cancellation).ConfigureAwait(false);
		}

		var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(static word => word.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? word[..^4] : word).ToArray();
		ImmutableArray<FoundPackage> found = [..(await catalog.AllAsync(cancellation).ConfigureAwait(false)).Where(Fits)];
		if (found.IsEmpty && words.Length > 0)
		{
			found = await feed.SearchAsync(text, cancellation).ConfigureAwait(false);
		}

		return [..found.Where(static package => !LibraryPackages.IsNoExtension(package.Id)).OrderByDescending(static package => package.Downloads).ThenBy(static package => package.Id, ProfileIds.Comparer)];

		bool Fits(FoundPackage package)
		{
			var fit = PackageFit.Of(package.Tags);
			string[] texts = [package.Id, package.Title, package.About, package.By, ..fit.Makers, ..fit.Games, ..fit.Games.Select(static game => game.Replace('-', ' '))];
			return words.All(word => texts.Any(known => known.Contains(word, StringComparison.OrdinalIgnoreCase)));
		}
	}

	/// <summary>This package is never suggested again on this PC. It can still be added by hand.</summary>
	private string DontSuggest(JsonElement root, long? id)
	{
		var packageId = PackageId(root);
		if (Services.Settings is not { } settings)
		{
			throw Refused("settings.unavailable", "The settings can’t be changed from here.");
		}

		settings.Suggest(packageId, false);
		TellExtensions();
		return Reply(id, static _ => { });
	}

	/// <summary>Who adds a package wants it, so a no from before no longer counts.</summary>
	private void WantsAgain(string packageId)
	{
		if (Services.Settings is { } settings && settings.NotSuggested.Contains(packageId, ProfileIds.Comparer))
		{
			try
			{
				settings.Suggest(packageId, true);
			}
			catch (ProfileException)
			{
				// It is added anyway, and can still be taken off the list in the settings.
			}
		}
	}

	/// <summary>The tags that would help others to find a package that was just packed.</summary>
	private static ImmutableArray<string> MissingTags(IExtensionPackages packages, string packageId, string version) => packages.AboutOf(packageId, version) is not { } about ? []
		: ExtensionTags.Missing(about.Tags, packages.OffersOf(packageId, version).OrEmpty().SelectMany(static type => type.Properties)
			.Where(static setting => setting.Vendor is not null).Select(static setting => (setting.Vendor!.Value, setting.Products)));
}
