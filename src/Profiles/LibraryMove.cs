namespace SharpSticks.Profiles;

/// <summary>A state of a profile that follows another device file than before.</summary>
internal sealed record MovedProfile
{
	/// <summary>As it is stored.</summary>
	public required ProfileDocument Document { get; init; }

	/// <summary>What it has now and didn't have before, see <see cref="DeviceDifference.Thing"/>. A thing is there once for each device.</summary>
	public ImmutableArray<string> Gains { get; init; } = [];

	/// <summary>How many things are its own now because the library has another value.</summary>
	public int Differs { get; init; }

	/// <summary>How many of its routes read an axis differently, because it rests elsewhere. Without those of <see cref="Choices"/>.</summary>
	public int Routes { get; init; }

	/// <summary>
	/// How many routes have settings of their own for such an axis, also in a shared modifier, so that the user has to say how they read it.
	/// Until then the profile has errors.
	/// </summary>
	public int Choices { get; init; }
}

/// <summary>
/// One device file takes the place of another one: when two libraries become one, and when an older version of a profile names a
/// file that is gone or was joined since. The devices are paired by hardware, as when a profile begins to follow the library.
/// </summary>
/// <remarks>
/// What a profile lacks comes from the library, and what both have and differs becomes the profile's own. Only what somebody has
/// removed in the profile stays removed. Of a file that is gone nobody knows what it had, so the entries stay as they are.
/// </remarks>
internal sealed record LibraryMove
{
	private static readonly ImmutableSortedDictionary<string, DeviceDto> None = ImmutableSortedDictionary<string, DeviceDto>.Empty;

	/// <summary>The devices that the profiles have followed. Null if the file is gone.</summary>
	private ImmutableSortedDictionary<string, DeviceDto>? From { get; init; }

	/// <summary>What is known of their hardware.</summary>
	private ImmutableSortedDictionary<string, DeviceDto> Known { get; init; } = None;

	/// <summary>The file that they follow from now on.</summary>
	public required string File { get; init; }

	/// <summary>Its devices.</summary>
	public required ImmutableSortedDictionary<string, DeviceDto> Library { get; init; }

	/// <summary>The ids of the devices in <see cref="Library"/> by those in the other file. One that is only there isn't among them.</summary>
	private ImmutableDictionary<string, string> Ids { get; init; } = ImmutableDictionary<string, string>.Empty;

	/// <summary>The library stays as it is. A device that it doesn't have is copied into the profile.</summary>
	/// <param name="from">The devices of the other file. Null if it is gone.</param>
	/// <param name="known">What is known of its devices then: names and hardware. Null if nothing is.</param>
	public static LibraryMove To(string file, ImmutableSortedDictionary<string, DeviceDto> library, ImmutableSortedDictionary<string, DeviceDto>? from, ImmutableSortedDictionary<string, DeviceDto>? known = null) =>
		new() { File = file, Library = library, From = from, Known = from ?? known ?? None, Ids = Pairs(from ?? known ?? None, library) };

	/// <summary>
	/// The library also gets what only the other file has. None of the profiles that follow it already may behave differently, so a
	/// resting position that would change one of them stays with the profiles that had it.
	/// </summary>
	/// <param name="followers">The profiles that follow the library already, as they are stored.</param>
	public static LibraryMove Joining(string file, ImmutableSortedDictionary<string, DeviceDto> library, ImmutableSortedDictionary<string, DeviceDto> from, IReadOnlyCollection<ProfileDocument> followers)
	{
		var ids = Pairs(from, library);
		foreach (var (alias, device) in from)
		{
			if (ids.GetValueOrDefault(alias) is { } id)
			{
				library = Filled(library, id, device, followers);
			}
			else
			{
				id = DeviceFileJoin.FreeId([..library.Keys], alias);
				library = library.Add(id, device);
				ids = ids.Add(alias, id);
			}
		}

		return new() { File = file, Library = library, From = from, Known = from, Ids = ids };
	}

	private static ImmutableSortedDictionary<string, DeviceDto> Filled(ImmutableSortedDictionary<string, DeviceDto> library, string id, DeviceDto other, IReadOnlyCollection<ProfileDocument> followers)
	{
		foreach (var (path, value) in DeviceThings.Of(other).Values)
		{
			var things = DeviceThings.Of(library[id]);
			if (path == DeviceThings.PictureOrder || things.Get(path) is not null)
			{
				continue;
			}

			things.Set(path, value);
			var changed = things.ToDevice();
			// An input is in one group.
			if (path.StartsWith("groups.", StringComparison.Ordinal) && DeviceThings.HiddenGroups(changed, library[id]).Contains(path))
			{
				continue;
			}

			var next = library.SetItem(id, changed);
			if (path.EndsWith($".{DeviceThings.Neutral}", StringComparison.Ordinal) && followers.Any(profile => DeviceLibrary.BehavesDifferently(profile, library, next)))
			{
				continue;
			}

			library = next;
		}

		return library;
	}

	/// <summary>
	/// Certain is the same hardware, or the same id if the hardware doesn't speak against it. Of others nobody is asked, so they are
	/// another device: two of the same model must not become one.
	/// </summary>
	private static ImmutableDictionary<string, string> Pairs(ImmutableSortedDictionary<string, DeviceDto> from, ImmutableSortedDictionary<string, DeviceDto> library)
	{
		var pairs = DeviceFileJoin.Pair(from, library);
		var ids = pairs.Where(static pair => pair.Kind == DevicePairKind.Certain).ToImmutableDictionary(static pair => pair.Alias, static pair => pair.FileAlias!, ProfileIds.Comparer);
		foreach (var pair in pairs.Where(static pair => pair.Kind != DevicePairKind.Certain))
		{
			if (Key(library, pair.Alias) is { } same && !ids.ContainsValue(same) && CanBeSame(from[pair.Alias], library[same]))
			{
				ids = ids.Add(pair.Alias, same);
			}
		}

		return ids;
	}

	private static bool CanBeSame(DeviceDto one, DeviceDto other) =>
		one.Identities is null or { IsEmpty: true } || other.Identities is null or { IsEmpty: true }
		|| DeviceFileJoin.Pair(None.Add("one", one), None.Add("other", other))[0].Kind != DevicePairKind.Added;

	/// <summary>Devices of the other file, by the ids that they have now.</summary>
	private ImmutableSortedDictionary<string, DeviceDto> Renamed(ImmutableSortedDictionary<string, DeviceDto> devices) =>
		devices.GroupBy(device => Ids.GetValueOrDefault(Key(Known, device.Key) ?? device.Key, device.Key)).ToImmutableSortedDictionary(static device => device.Key, static device => device.First().Value);

	/// <param name="profile">As it is stored. It follows the other file.</param>
	/// <param name="kinds">See <see cref="DeviceFileJoin.Rewrite"/>.</param>
	public MovedProfile Apply(ProfileDocument profile, CustomKinds? kinds = null)
	{
		var entries = From is not null ? DeviceLibrary.WithEntries(profile, From).Devices : profile.Devices ?? Named(profile);
		if (entries is null)
		{
			return new() { Document = profile with { DeviceFile = File } };
		}

		var (own, before) = (None.ToBuilder(), None.ToBuilder());
		var renamed = new Dictionary<string, string>();
		var gains = ImmutableArray.CreateBuilder<string>();
		var differs = 0;
		foreach (var (alias, entry) in entries.OrderBy(static entry => entry.Value.Ignored ? 3 : entry.Value.From is null ? 0 : 2).ThenBy(static entry => entry.Key, StringComparer.Ordinal))
		{
			// The id in the library, if that has the device and nothing else in the profile is it.
			var known = Key(Known, alias);
			var target = known is not null ? Ids.GetValueOrDefault(known) : Key(Library, alias) is { } same && CanBeSame(entry, Library[same]) ? same : null;
			target = target is not null && own.ContainsKey(target) ? null : target;
			var id = target ?? DeviceFileJoin.FreeId([..Library.Keys, ..own.Keys], alias);
			if (id != alias)
			{
				renamed[alias] = id;
			}

			if (entry.Ignored)
			{
				var device = known is null ? null : Known[known];
				own[id] = target is not null || device is null ? entry : entry with { Name = entry.Name ?? device.Name, Identities = entry.Identities ?? device.Identities };
			}
			else if (entry.From is not null || From is null || known is null)
			{
				// Its own, or one that waits for the user to say which device it is.
				own[id] = entry;
				if (entry.From is not null)
				{
					before[id] = entry;
				}
			}
			else
			{
				var whole = DeviceThings.Merge(From[known], entry);
				before[id] = whole;
				if (target is null)
				{
					own[id] = whole with { From = DeviceOrigin.Profile };
					continue;
				}

				var next = DeviceThings.Difference(Library[target], whole, entry);
				next = next with { Removed = next.Removed?.Intersect(entry.Removed ?? []) is { IsEmpty: false } removed ? removed : null };
				own[id] = next;
				gains.AddRange(DeviceThings.Of(DeviceThings.Merge(Library[target], next)).Values.Keys.Except(DeviceThings.Of(whole).Values.Keys));
				differs += DeviceThings.Of(next).Values.Keys.Except(DeviceThings.Of(entry).Values.Keys).Count();
			}
		}

		var moved = DeviceFileJoin.Rewrite(profile with { DeviceFile = File, Devices = own.ToImmutable() }, renamed, kinds);
		if (From is null)
		{
			return new() { Document = moved };
		}

		var (was, now) = (before.ToImmutable(), DeviceLibrary.Whole(Library, moved.Devices));
		var routes = DeviceLibrary.RoutesWithOtherDevices(moved, was, now);
		var choices = routes == 0 ? 0 : RoutesWith([..ChoicesIn(now).Except(ChoicesIn(was))]);
		return new() { Document = moved, Gains = gains.ToImmutable(), Differs = differs, Routes = Math.Max(0, routes - choices), Choices = choices };

		IEnumerable<string> ChoicesIn(ImmutableSortedDictionary<string, DeviceDto> devices) =>
			ProfileValidator.Validate(new LoadedProfile { Document = moved, Devices = devices }, kinds ?? CustomKinds.Empty)
				.Where(static problem => problem.Code == "source.base.missing").Select(static problem => problem.Path);

		// The place of a problem begins with the route, or with the shared modifier that routes use.
		int RoutesWith(ImmutableArray<string> places)
		{
			var all = moved.Routes.OrEmpty();
			var others = all.Where((_, index) => !places.Any(place => place.StartsWith($"routes[{index}].", StringComparison.Ordinal))).ToImmutableArray();
			var curves = (moved.Curves?.Keys ?? []).Where(id => places.Any(place => place.StartsWith($"curves.{id}.", StringComparison.Ordinal)));
			return all.Length - others.Length + DeviceFileJoin.RoutesThatRead(moved with { Routes = others }, [], static (_, _) => false, curves);
		}
	}

	/// <summary>A profile from before the library names only the file, which is gone. What it needs of that is what it uses.</summary>
	/// <returns>Null if it uses nothing.</returns>
	private ImmutableSortedDictionary<string, DeviceDto>? Named(ProfileDocument profile)
	{
		var names = new HashSet<string>(Known.Keys, ProfileIds.Comparer);
		DeviceFileJoin.VisitSources(profile, (device, _) => names.Add(device));
		return names.Count == 0 ? null : names.ToImmutableSortedDictionary(static name => name, static _ => new DeviceDto());
	}

	private static string? Key(ImmutableSortedDictionary<string, DeviceDto> devices, string alias) =>
		devices.ContainsKey(alias) ? alias : devices.Keys.FirstOrDefault(key => ProfileIds.Comparer.Equals(key, alias));

	// ---- What is stored --------------------------------------------------------------------------

	/// <summary>
	/// A stored state as it is now. If it names a device file that is gone, or that was joined to the library since, it follows the
	/// library. Everything that shows or brings back a version goes through this. The file of the version stays as it is.
	/// </summary>
	/// <param name="used">The devices of the file that the version has used, see <see cref="VersionInfo.Devices"/>. Null if nobody knows.</param>
	/// <param name="kinds">See <see cref="DeviceFileJoin.Rewrite"/>.</param>
	/// <returns>The same document if nothing is to be done.</returns>
	public static (ProfileDocument Document, ImmutableSortedDictionary<string, DeviceDto>? Used) Now(IProfileStore store, ProfileDocument document,
		ImmutableSortedDictionary<string, DeviceDto>? used = null, Func<ProfileDocument, CustomKinds?>? kinds = null)
	{
		if (document.DeviceFile is not { } name)
		{
			return (document, used);
		}

		try
		{
			var file = store.LibraryFile();
			var files = store.DeviceFiles();
			var isThere = files.Contains(name, StringComparer.OrdinalIgnoreCase);
			if (string.Equals(name, file, StringComparison.OrdinalIgnoreCase) || !files.Contains(file, StringComparer.OrdinalIgnoreCase)
			    || isThere && !store.JoinedLibraries().Contains(name, StringComparer.OrdinalIgnoreCase))
			{
				return (document, used);
			}

			var library = store.ReadDeviceFile(file).Devices ?? None;
			var move = To(file, library, isThere ? store.ReadDeviceFile(name).Devices ?? None : null, used);
			return (move.Apply(document, kinds?.Invoke(document)).Document, used is null ? null : move.Renamed(used));
		}
		catch (ProfileException)
		{
			// One of the files can't be read. The version waits for it, as a profile does.
			return (document, used);
		}
	}
}
