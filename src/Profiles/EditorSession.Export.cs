using System.Text.Json;

namespace SharpSticks.Profiles;

// A profile that goes to another PC, and one that comes from there (library design, section 4, and ProfileExport).
public sealed partial class EditorSession
{
	/// <summary>How long an export waits for nuget.org. After that, where this PC has a package from decides.</summary>
	private static readonly TimeSpan _FeedTime = TimeSpan.FromSeconds(3);

	/// <summary>
	/// The <c>document</c>, which is what the page shows or an older version, with all of its devices. Nothing is stored. The page
	/// puts the pictures into the file itself. <c>packages</c> are those that only this PC has.
	/// </summary>
	private string ExportProfile(JsonElement root, long? id)
	{
		if (!root.TryGetProperty("document", out var element) || element.ValueKind != JsonValueKind.Object)
		{
			return Error(id, "request.invalid", "profile.export needs a document.");
		}

		var document = ProfileJson.Parse(element.GetRawText());
		ImmutableSortedDictionary<string, DeviceDto>? library = null;
		if (document.DeviceFile is { } file)
		{
			if (!LoadedProfile.IsPlainFileName(file))
			{
				throw Invalid("The device file of a profile is a plain name.");
			}

			try
			{
				library = store.ReadDeviceFile(file).Devices ?? DeviceLibrary.NoDevices;
			}
			catch (ProfileException exception)
			{
				// Nobody knows then what the devices are, and the profile would do something else there.
				var name = string.Equals(file, store.LibraryFile(), StringComparison.OrdinalIgnoreCase) ? "The device library" : file;
				return Error(id, "devices.unreadable", $"{name} can’t be read, so devices would be missing in the file.", exception.Problems);
			}
		}

		// Before the packages: what is set for all profiles of this PC can be for a type from one of them.
		document = SharedSettingUses.WithThisPc(document, DefaultsOfThisPc(), KindsOf(document) ?? CustomKinds.Empty);
		var packages = PackagesOf(document);
		var exported = ProfileExport.ForAnotherPc(document, library, packages);
		var pictures = ProfileExport.PicturesOf(exported).Select(name => (Name: name, Size: Services.PictureSize?.Invoke(name))).Where(static picture => picture.Size is not null).ToArray();

		var sounds = ProfileSounds.Of(exported).Select(name => (Name: name, Size: Services.Sounds?.SizeOf(name))).Where(static sound => sound.Size is not null).ToArray();
		var debug = Services.Builds?.Packages?.Local().Where(static package => package.IsDebug).Select(static package => (package.Id.ToLowerInvariant(), package.Version.ToLowerInvariant())).ToHashSet() ?? [];
		var local = packages.Where(package => package.Version == PackageDto.NothingBuilt || Services.PackageFolder?.Invoke(package.Id, package.Version) is not null).ToArray();
		// What the app has built itself is nowhere else, so nobody has to be asked.
		var asked = Services.Feed is null ? [] : local.Where(package => package.Version != PackageDto.NothingBuilt && !debug.Contains((package.Id.ToLowerInvariant(), package.Version.ToLowerInvariant()))).ToArray();
		return asked.Length == 0 ? Answer(local) : Later(id, async cancellation =>
		{
			var online = await Task.WhenAll(asked.Select(package => IsOnlineAsync(Services.Feed!, package, cancellation))).ConfigureAwait(false);
			return Answer([..local.Where(package => Array.IndexOf(asked, package) is var at && (at < 0 || !online[at]))]);
		});

		string Answer(PackageDto[] onlyHere) => Reply(id, json =>
		{
			json.WriteString("file", ProfileFileName.For(exported.Name ?? string.Empty));
			json.WriteString("text", ProfileJson.Write(exported));
			WriteFiles(json, "pictures", pictures);
			WriteFiles(json, "sounds", sounds);
			json.WriteStartArray("packages");
			foreach (var package in onlyHere)
			{
				json.WriteStartObject();
				json.WriteString("package", package.Id);
				// Never built: there is no package that could go along.
				json.WriteString("version", package.Version == PackageDto.NothingBuilt ? null : package.Version);
				json.WriteEndObject();
			}

			json.WriteEndArray();
		});
	}

	private static void WriteFiles(Utf8JsonWriter json, string property, (string Name, long? Size)[] files)
	{
		json.WriteStartArray(property);
		foreach (var (name, size) in files)
		{
			json.WriteStartObject();
			json.WriteString("file", name);
			json.WriteNumber("size", size!.Value);
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	private static async Task<bool> IsOnlineAsync(IPackageFeed feed, PackageDto package, CancellationToken cancellation)
	{
		using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
		time.CancelAfter(_FeedTime);
		try
		{
			return await feed.HasVersionAsync(package.Id, package.Version, time.Token).ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is ProfileException or OperationCanceledException && !cancellation.IsCancellationRequested)
		{
			// Nobody can say. It is in a folder of this PC, so the user should hear of it.
			return false;
		}
	}

	/// <summary>The packages of the profile, and those for all profiles that it uses something of: the other PC doesn't have them for all.</summary>
	private ImmutableArray<PackageDto> PackagesOf(ProfileDocument document)
	{
		var own = OwnPackages(document);
		if (Services.Builds is not { Packages: { } packages } builds)
		{
			return own;
		}

		var json = ProfileJson.Write(document);
		var restored = document.Packages.OrEmpty().Where(static package => package.Global);
		var kinds = KindsOf(document) ?? CustomKinds.Empty;
		return
		[
			..own,
			..(packages.GlobalsOf(json) ?? []).Concat(restored).Concat(packages.Global).DistinctBy(static package => package.Id, ProfileIds.Comparer)
				.Where(package => !own.Any(other => other.Is(package.Id)) && !UsesIn(json, package.Id, TypesOf(kinds, package.Id)).IsEmpty),
		];
	}

	/// <summary>Shows where a package is, so that the user can pass it on. The page names it, and never a path.</summary>
	private string ShowPackage(JsonElement root, long? id)
	{
		if (Services.ShowFolder is not { } show)
		{
			return Error(id, "package.show", "Folders can’t be opened from here.");
		}

		if (Text(root, "package") is not { } package || Text(root, "version") is not { } version || Services.PackageFolder?.Invoke(package, version) is not { } folder)
		{
			return Error(id, "package.missing", "This package is gone.");
		}

		try
		{
			show(folder);
			return Reply(id, static _ => { });
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
		{
			return Error(id, "package.show", $"The folder can’t be opened: {exception.Message}");
		}
	}

	// ---- On the other PC ------------------------------------------------------------------------

	/// <summary>
	/// An imported profile follows the library of this PC with each device that is certainly the same, and does what it did before:
	/// what differs is its own, and what it lacks comes from there, see <see cref="DeviceLibrary.WithWhatItLacks"/>. All others are only in the profile. The library stays as it is.
	/// </summary>
	/// <returns>Also how many devices follow the library, and how many don't.</returns>
	private (ProfileDocument Profile, int Following, int Own) WithLibrary(ProfileDocument document)
	{
		var devices = DeviceLibrary.WithoutIgnored(document.Devices);
		var file = store.LibraryFile();
		if (TryReadLibrary() is { } library)
		{
			var kinds = KindsOf(document);
			// A type that isn't here yet may name a device in its settings, and nobody could change that to another id.
			var guessed = devices.Keys.Where(alias => DeviceFileJoin.Uses(document, alias, kinds, guesses: true) != DeviceFileJoin.Uses(document, alias, kinds)).ToHashSet(StringComparer.Ordinal);
			var pairs = DeviceFileJoin.Pair(devices, library).Select(pair =>
				pair.Kind == DevicePairKind.Certain && (pair.FileAlias == pair.Alias || !guessed.Contains(pair.Alias)) ? pair : pair with { FileAlias = null }).ToImmutableArray();
			var sameHardware = pairs.Where(static pair => pair.FileAlias is not null)
				.Aggregate(document.Devices!, (left, pair) => left.SetItem(pair.Alias, WithHardwareOf(left[pair.Alias], library[pair.FileAlias!])));
			var (joined, renamed) = DeviceLibrary.Join(document with { Devices = sameHardware }, file, library, pairs, kinds);
			if (!renamed.Keys.Any(guessed.Contains))
			{
				var following = joined.Devices!.Keys.Count(alias => DeviceLibrary.Follows(library, joined.Devices, alias));
				return (DeviceLibrary.WithWhatItLacks(joined, library), following, devices.Count - following);
			}
		}

		return (document, 0, devices.Count);

		// What this PC knows of the same hardware is no difference of the profile, such as the other system or the place where it is plugged in.
		static DeviceDto WithHardwareOf(DeviceDto device, DeviceDto known) => known.Identities is not { } hardware ? device : device with
		{
			Identities = hardware.Aggregate(device.Identities ?? ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty, static (left, system) =>
				left.GetValueOrDefault(system.Key) is { } own && (own.ProductGuid, own.InstanceGuid) != (system.Value.ProductGuid, system.Value.InstanceGuid) ? left : left.SetItem(system.Key, system.Value)),
		};

		ImmutableSortedDictionary<string, DeviceDto>? TryReadLibrary()
		{
			try
			{
				return store.DeviceFiles().Contains(file, StringComparer.OrdinalIgnoreCase) ? store.ReadDeviceFile(file).Devices ?? DeviceLibrary.NoDevices : null;
			}
			catch (ProfileException)
			{
				// Broken by hand. The page says so where the user can do something about it.
				return null;
			}
		}
	}
}
