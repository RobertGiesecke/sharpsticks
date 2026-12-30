using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>Something that a profile has otherwise than the library.</summary>
public sealed record DeviceDifference
{
	/// <summary>The id of the device in the library.</summary>
	public required string Device { get; init; }

	/// <summary>
	/// What differs, by its place in the file: <c>name</c>, <c>identities.windows</c>, <c>axes.z.name</c>, <c>axes.z.neutral</c>,
	/// <c>buttons.12</c>, <c>hats.1.name</c>, <c>hats.1.directions.up</c>, <c>groups.hat2</c>, <c>ui.pictures.p1</c>, or another
	/// entry of the page's data such as <c>ui.order</c>.
	/// </summary>
	public required string Thing { get; init; }

	/// <summary>The library's value as JSON, for a name only the text. Null: the library has none.</summary>
	public string? Library { get; init; }

	/// <summary>The profile's. Null: the profile has removed it.</summary>
	public string? Own { get; init; }

	/// <summary>
	/// "Same as the library": the library has arrived at the profile's value. It stays the profile's own, so that a later
	/// change of the library doesn't alter what the profile does.
	/// </summary>
	public bool IsSame { get; init; }

	/// <summary>
	/// For a group: the ids of the library's groups that aren't in effect because they share an input with it. They come
	/// back when it is dropped, unless another group of the profile hides them too.
	/// </summary>
	public ImmutableArray<string> Hides { get; init; } = [];
}

/// <summary>The library and a profile after something was moved between them.</summary>
/// <param name="Library">The devices of the library. The same object if nothing changed there.</param>
/// <param name="Own">What the profile stores beside the name of the library's file.</param>
public sealed record LibraryAndOwn(ImmutableSortedDictionary<string, DeviceDto> Library, ImmutableSortedDictionary<string, DeviceDto>? Own);

/// <summary>One thing of a device in the library that somebody has changed, so that it can be taken back.</summary>
public sealed record LibraryChange
{
	public required string Device { get; init; }

	/// <summary>See <see cref="DeviceDifference.Thing"/>. Null for the device as a whole, which was added or removed.</summary>
	public string? Thing { get; init; }

	/// <summary>As JSON. Null: it wasn't there.</summary>
	public string? Before { get; init; }

	public string? After { get; init; }
}

/// <summary>
/// The devices that are true for the hardware of this PC, and a profile that follows them and can differ in single things
/// (<c>grouped-inputs-and-library-design</c>, section 3). "Own" is <see cref="ProfileDocument.Devices"/> beside
/// <see cref="ProfileDocument.DeviceFile"/>: an entry for each device of the profile, with only what differs. "Whole" are the
/// devices as they are in effect, which is what everything else works with.
/// </summary>
/// <remarks>
/// A device of the library is in the profile if that has an entry for it, so one that another profile saves to the library
/// is only offered. Without any map of entries, all are: that is a profile from before, and everything here that changes one
/// writes the entries. An empty map is no device, and must be stored as that. What a function here moves between the two
/// never changes the whole devices, except where it says so.
/// </remarks>
public static class DeviceLibrary
{
	/// <summary>How the app calls the library that it makes. On a PC with a device file from before, that is the library: <see cref="IProfileStore.LibraryFile"/>.</summary>
	public const string FileName = "library.devices.json";

	private static readonly ImmutableSortedDictionary<string, DeviceDto> None = ImmutableSortedDictionary<string, DeviceDto>.Empty;

	/// <summary>The devices as they are in effect.</summary>
	/// <param name="library">The devices of the file. Null for a profile without one.</param>
	/// <param name="own">What the profile has itself.</param>
	public static ImmutableSortedDictionary<string, DeviceDto> Whole(ImmutableSortedDictionary<string, DeviceDto>? library, ImmutableSortedDictionary<string, DeviceDto>? own)
	{
		if (library is null || own is null)
		{
			return library ?? WithoutIgnored(own);
		}

		var result = None.ToBuilder();
		foreach (var (alias, entry) in own)
		{
			if (entry.Ignored)
			{
				continue;
			}

			if (entry.From is DeviceOrigin.Profile)
			{
				result[alias] = Plain(entry);
			}
			else if (Key(library, alias) is { } key)
			{
				result[key] = DeviceThings.Merge(library[key], entry);
			}
		}

		return result.ToImmutable();
	}

	/// <summary>
	/// The devices that should come from the library and that it doesn't have, with what the profile has itself. They aren't
	/// among the whole devices. The profile was copied from another PC, or somebody has edited the library's file.
	/// </summary>
	public static ImmutableSortedDictionary<string, DeviceDto> Missing(ImmutableSortedDictionary<string, DeviceDto> library, ImmutableSortedDictionary<string, DeviceDto>? own) =>
		(own ?? None).Where(entry => IsMissing(library, entry.Key, entry.Value)).ToImmutableSortedDictionary();

	private static bool IsMissing(ImmutableSortedDictionary<string, DeviceDto> library, string alias, DeviceDto entry) =>
		entry is { From: null, Ignored: false } && Key(library, alias) is null;

	/// <summary>The devices that the profile ignores, with the names and identities by which they are known.</summary>
	public static ImmutableSortedDictionary<string, DeviceDto> Ignored(ImmutableSortedDictionary<string, DeviceDto>? library, ImmutableSortedDictionary<string, DeviceDto>? own)
	{
		var result = None;
		foreach (var (alias, entry) in own ?? None)
		{
			if (entry.Ignored)
			{
				var known = library?.GetValueOrDefault(Key(library, alias) ?? alias);
				result = result.SetItem(alias, new() { Name = entry.Name ?? known?.Name, Identities = entry.Identities ?? known?.Identities });
			}
		}

		return result;
	}

	/// <summary>The devices of the library that are neither in the profile nor ignored: "in the library", with "Add to profile".</summary>
	public static ImmutableSortedDictionary<string, DeviceDto> Offered(ImmutableSortedDictionary<string, DeviceDto> library, ImmutableSortedDictionary<string, DeviceDto>? own) =>
		own is null ? None : library.Where(device => Entry(own, device.Key) is null).ToImmutableSortedDictionary();

	/// <summary>Whether whatever the profile doesn't set for the device comes from the library.</summary>
	public static bool Follows(ImmutableSortedDictionary<string, DeviceDto>? library, ImmutableSortedDictionary<string, DeviceDto>? own, string alias) =>
		library is not null && Key(library, alias) is not null && (own is null || Entry(own, alias) is { Ignored: false, From: null });

	/// <summary>The same for one thing of the device, see <see cref="DeviceDifference.Thing"/>: the profile doesn't set it itself.</summary>
	/// <param name="thing">Null for the device as a whole.</param>
	public static bool Follows(ImmutableSortedDictionary<string, DeviceDto> library, ImmutableSortedDictionary<string, DeviceDto>? own, string alias, string? thing) =>
		Follows(library, own, alias)
		&& (thing is null || Entry(own, alias) is not { } entry || entry.Removed?.Contains(thing) != true && DeviceThings.Of(entry).Get(thing) is null);

	/// <summary>
	/// What is only in the profile, for the devices that follow the library. Everything that it doesn't take from there is
	/// listed, also what is the same by now.
	/// </summary>
	/// <param name="alias">Only this device. Null for all.</param>
	public static ImmutableArray<DeviceDifference> Differences(
		ImmutableSortedDictionary<string, DeviceDto>? library,
		ImmutableSortedDictionary<string, DeviceDto>? own,
		string? alias = null)
	{
		var result = ImmutableArray.CreateBuilder<DeviceDifference>();
		foreach (var (key, device) in library ?? None)
		{
			if (alias is not null && !ProfileIds.Comparer.Equals(key, alias) || Entry(own, key) is not { } entry || !Follows(library, own, key))
			{
				continue;
			}

			var (theirs, mine) = (DeviceThings.Of(device), DeviceThings.Of(entry));
			foreach (var path in mine.Values.Keys.Union(entry.Removed ?? []).Order(StringComparer.Ordinal))
			{
				var (inLibrary, inProfile) = (path == DeviceThings.PictureOrder ? theirs.Order : theirs.Get(path), mine.Get(path));
				result.Add(new()
				{
					Device = key,
					Thing = path,
					Library = inLibrary,
					Own = inProfile,
					IsSame = DeviceThings.IsSame(path, inLibrary, inProfile),
					Hides = [..DeviceThings.HiddenBy(device, entry, path)],
				});
			}
		}

		return result.ToImmutable();
	}

	// ---- Changes of the whole devices ------------------------------------------------------------

	/// <summary>
	/// What the profile stores so that these devices are in effect: "Changes go to: This profile". A device that is only
	/// in the profile stays that, one that is not among them is removed from the profile, and the ignored ones stay ignored.
	/// A thing that is set to the library's value is no difference anymore.
	/// </summary>
	/// <param name="own">What the profile has stored until now.</param>
	/// <param name="whole">The devices after the change.</param>
	public static ImmutableSortedDictionary<string, DeviceDto> Own(
		ImmutableSortedDictionary<string, DeviceDto> library,
		ImmutableSortedDictionary<string, DeviceDto>? own,
		ImmutableSortedDictionary<string, DeviceDto> whole)
	{
		var result = None.ToBuilder();
		foreach (var (alias, device) in library)
		{
			var entry = Entry(own, alias);
			if (Key(whole, alias) is { } key)
			{
				result[alias] = entry is { From: DeviceOrigin.Profile } ? Plain(whole[key]) with { From = DeviceOrigin.Profile }
					: DeviceThings.Difference(device, whole[key], entry is { Ignored: false } ? entry : null);
			}
			else if (entry is { Ignored: true })
			{
				result[alias] = entry;
			}
		}

		foreach (var (alias, device) in whole)
		{
			if (Key(library, alias) is null)
			{
				result[alias] = Plain(device) with { From = DeviceOrigin.Profile };
			}
		}

		// They aren't among the devices in effect, so nobody has removed them: the user has to say what becomes of their routes.
		foreach (var (alias, entry) in own ?? None)
		{
			if (Key(whole, alias) is null && (entry.Ignored && Key(library, alias) is null || IsMissing(library, alias, entry)))
			{
				result[alias] = entry;
			}
		}

		return result.ToImmutable();
	}

	/// <summary>
	/// The same with "Changes go to: Library". What differs from the devices that were in effect goes to the library, also
	/// where the profile had set it itself, and is no difference anymore. The other differences stay.
	/// </summary>
	/// <remarks>A device that the library doesn't have stays the profile's own until it is saved. Removing one only removes it from the profile.</remarks>
	/// <param name="whole">The devices after the change.</param>
	public static LibraryAndOwn Change(
		ImmutableSortedDictionary<string, DeviceDto> library,
		ImmutableSortedDictionary<string, DeviceDto>? own,
		ImmutableSortedDictionary<string, DeviceDto> whole)
	{
		var before = Whole(library, own);
		var changed = library;
		foreach (var alias in library.Keys)
		{
			if (!Follows(library, own, alias) || Key(before, alias) is not { } old || Key(whole, alias) is not { } now || ReferenceEquals(before[old], whole[now]))
			{
				continue;
			}

			var (was, wanted) = (DeviceThings.Of(before[old]), DeviceThings.Of(whole[now]));
			changed = Put(changed, alias, wanted, [..was.ChangedIn(wanted)], hasOrder: !was.HasSameOrder(wanted));
		}

		return new(changed, Own(changed, own, whole));
	}

	/// <summary>Puts pieces of a device into the library. One that the device doesn't have is taken away there.</summary>
	private static ImmutableSortedDictionary<string, DeviceDto> Put(ImmutableSortedDictionary<string, DeviceDto> library, string alias, DeviceThings from,
		ImmutableArray<string> paths, bool hasOrder)
	{
		if (paths.IsEmpty && !hasOrder)
		{
			return library;
		}

		var things = DeviceThings.Of(library[alias]);
		foreach (var path in paths)
		{
			if (from.Get(path) is { } value)
			{
				things.MakeRoomFor(path, value);
				things.Set(path, value);
			}
			else
			{
				things.Set(path, null);
			}
		}

		if (hasOrder)
		{
			things.SortLike(from);
		}

		return library.SetItem(alias, things.ToDevice());
	}

	// ---- The differences -------------------------------------------------------------------------

	/// <summary>"To the library", "All to the library", and "Save to the library" for a device that it doesn't have.</summary>
	/// <param name="thing">One of <see cref="Differences"/>. Null for all, and for the whole device.</param>
	public static LibraryAndOwn Save(
		ImmutableSortedDictionary<string, DeviceDto> library,
		ImmutableSortedDictionary<string, DeviceDto>? own,
		string alias,
		string? thing = null)
	{
		if (Entry(own, alias) is not { Ignored: false } entry || IsMissing(library, alias, entry))
		{
			return new(library, own);
		}

		if (Key(library, alias) is not { } key)
		{
			var added = Key(own!, alias)!;
			return new(library.Add(added, Plain(entry)), own!.SetItem(added, new()));
		}

		if (thing is null && entry.From is not null)
		{
			own = Follow(library, own, alias);
		}

		var whole = Whole(library, own);
		var things = DeviceThings.Of(whole[Key(whole, alias)!]);
		var paths = Differences(library, own, alias).Select(static difference => difference.Thing).Where(path => thing is null || path == thing).ToList();
		// A new picture goes to its place at once, unless the profile has the others in an order of its own.
		var hasOrder = paths.Remove(DeviceThings.PictureOrder)
		               || paths.Any(static path => path.StartsWith(DeviceThings.PicturesPrefix, StringComparison.Ordinal)) && DeviceThings.Of(library[key]).HasSameOrderOfCommon(things);
		var theirs = DeviceThings.Of(library[key]);
		var changed = Put(library, key, things, [..paths.Where(path => !DeviceThings.IsSame(path, theirs.Get(path), things.Get(path)))], hasOrder && !theirs.HasSameOrder(things));

		// Without them first, because what the profile has itself stays that also where the library has the same.
		var rest = paths.Aggregate(hasOrder ? Drop(library, own, alias, DeviceThings.PictureOrder) : own, (left, path) => Drop(library, left, alias, path));
		return new(changed, Own(changed, rest, whole));
	}

	/// <summary>"Drop": the profile follows the library again in this. That changes the devices in effect.</summary>
	/// <param name="thing">One of <see cref="Differences"/>. Null for all of the device.</param>
	/// <seealso cref="IsNameNeeded"/>
	public static ImmutableSortedDictionary<string, DeviceDto>? Drop(
		ImmutableSortedDictionary<string, DeviceDto> library,
		ImmutableSortedDictionary<string, DeviceDto>? own,
		string alias,
		string? thing = null)
	{
		if (Entry(own, alias) is not { } entry || !Follows(library, own, alias))
		{
			return own;
		}

		var key = Key(own!, alias)!;
		if (thing is null)
		{
			return own!.SetItem(key, new());
		}

		var things = DeviceThings.Of(entry);
		things.Set(thing, null);
		return own!.SetItem(key, things.ToDevice() with { Removed = entry.Removed?.Remove(thing) is { IsEmpty: false } removed ? removed : null });
	}

	/// <summary>
	/// Whether <see cref="Drop"/> has to be refused: it is the name of an input that has none in the library, and a route
	/// or anything else in the profile reads the input.
	/// </summary>
	public static bool IsNameNeeded(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto>? library, string alias, string thing)
	{
		if (!DeviceThings.IsInputName(thing) || library is null || Key(library, alias) is { } key && DeviceThings.Of(library[key]).Get(thing) is not null)
		{
			return false;
		}

		var isUsed = false;
		var (wanted, wholeHat) = (DeviceThings.InputOf(thing), DeviceThings.HatOf(thing));
		DeviceFileJoin.VisitSources(profile, (device, input) =>
			isUsed |= ProfileIds.Comparer.Equals(device, alias) && (input == wanted || wholeHat is not null && input.Hat == wholeHat));
		return isUsed;
	}

	// ---- Where a device comes from ---------------------------------------------------------------

	/// <summary>"Only in this profile": a copy of what is in effect. The library isn't read for the device anymore.</summary>
	public static ImmutableSortedDictionary<string, DeviceDto>? OnlyHere(
		ImmutableSortedDictionary<string, DeviceDto> library, ImmutableSortedDictionary<string, DeviceDto>? own, string alias)
	{
		var whole = Whole(library, own);
		return Key(whole, alias) is { } key ? Without(library, own, alias).SetItem(key, whole[key] with { From = DeviceOrigin.Profile }) : own;
	}

	/// <summary>
	/// "From the library": what both have and differs becomes the profile's own, and what the profile lacks comes from the library.
	/// It hasn't removed that: nobody can say so of a library that they didn't follow. A device that the library doesn't have needs
	/// <see cref="Save"/>.
	/// </summary>
	public static ImmutableSortedDictionary<string, DeviceDto>? Follow(
		ImmutableSortedDictionary<string, DeviceDto> library, ImmutableSortedDictionary<string, DeviceDto>? own, string alias) =>
		Entry(own, alias) is { From: DeviceOrigin.Profile } entry && Key(library, alias) is { } key
			? Without(library, own, alias).SetItem(key, DeviceThings.Difference(library[key], Plain(entry)) with { Removed = null })
			: own;

	/// <summary>"Add to profile", for a device of the library that isn't in the profile. It brings everything the library has.</summary>
	public static ImmutableSortedDictionary<string, DeviceDto>? Add(
		ImmutableSortedDictionary<string, DeviceDto> library, ImmutableSortedDictionary<string, DeviceDto>? own, string alias) =>
		own is not null && Entry(own, alias) is null or { Ignored: true } && Key(library, alias) is { } key ? Without(library, own, alias).SetItem(key, new()) : own;

	/// <summary>Takes a device out of the profile. The library keeps it. Only for one that nothing in the profile uses, see <see cref="DeviceFileJoin.Uses"/>.</summary>
	/// <param name="library">Null for a profile without one.</param>
	/// <returns>Empty after the last one of a profile with a library. That must be stored: null would be all devices.</returns>
	public static ImmutableSortedDictionary<string, DeviceDto>? Remove(
		ImmutableSortedDictionary<string, DeviceDto>? library, ImmutableSortedDictionary<string, DeviceDto>? own, string alias) =>
		Without(library, own, alias) is { IsEmpty: true } && library is null ? null : Without(library, own, alias);

	/// <summary>"Ignore". Only for a device that isn't in the profile: remove it first.</summary>
	/// <param name="alias">Its id in the library, or a free one for hardware that the library doesn't know.</param>
	/// <param name="hardware">Needed if the library doesn't know it: how it is recognized, by operating system. Null otherwise.</param>
	/// <param name="name">Shown in the list for hardware that the library doesn't know.</param>
	public static ImmutableSortedDictionary<string, DeviceDto> Ignore(ImmutableSortedDictionary<string, DeviceDto>? library, ImmutableSortedDictionary<string, DeviceDto>? own, string alias,
		ImmutableSortedDictionary<string, DeviceIdentityDto>? hardware = null, string? name = null) =>
		Without(library, own, alias).SetItem(alias, new() { Ignored = true, Name = name, Identities = hardware });

	/// <summary>"Stop ignoring": it is offered again, and still not in the profile.</summary>
	public static ImmutableSortedDictionary<string, DeviceDto>? StopIgnoring(
		ImmutableSortedDictionary<string, DeviceDto>? library, ImmutableSortedDictionary<string, DeviceDto>? own, string alias) =>
		Entry(own, alias) is { Ignored: true } ? Remove(library, own, alias) : own;

	// ---- A profile and its library ---------------------------------------------------------------

	/// <summary>
	/// A profile with its own devices follows a library from now on, without behaving differently. Paired devices get the
	/// library's ids, and what differs is the profile's own. A device that the library doesn't have stays the profile's own, and
	/// one that the profile didn't have is not in it. The library isn't changed.
	/// </summary>
	/// <param name="profile">With its own devices and no library.</param>
	/// <param name="pairs">From <see cref="DeviceFileJoin.Pair"/>, with the user's choices.</param>
	/// <param name="kinds">See <see cref="DeviceFileJoin.Rewrite"/>.</param>
	/// <returns>The profile, and the ids of its devices that are others now, old to new.</returns>
	public static (ProfileDocument Profile, ImmutableSortedDictionary<string, string> Renamed) Join(ProfileDocument profile, string fileName,
		ImmutableSortedDictionary<string, DeviceDto> library, ImmutableArray<DevicePair> pairs, CustomKinds? kinds = null)
	{
		var devices = Whole(null, WithoutIgnored(profile.Devices));
		var (whole, renamed) = (None, ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal));
		var added = new List<string>();
		foreach (var alias in devices.Keys)
		{
			if (pairs.FirstOrDefault(pair => pair.Alias == alias)?.FileAlias is { } wanted && Key(library, wanted) is { } target && !whole.ContainsKey(target))
			{
				whole = whole.Add(target, devices[alias]);
				Rename(alias, target);
			}
			else
			{
				added.Add(alias);
			}
		}

		// After all pairs. The ids of the library are other devices, also those that the profile doesn't have.
		foreach (var alias in added)
		{
			var id = DeviceFileJoin.FreeId([..library.Keys, ..whole.Keys], alias);
			whole = whole.Add(id, devices[alias]);
			Rename(alias, id);
		}

		var ignored = None;
		foreach (var (alias, entry) in profile.Devices ?? None)
		{
			if (entry.Ignored)
			{
				ignored = ignored.Add(DeviceFileJoin.FreeId([..library.Keys, ..whole.Keys, ..ignored.Keys], alias), entry);
			}
		}

		var own = Own(library, ignored, whole);
		return (DeviceFileJoin.Rewrite(profile with { DeviceFile = fileName, Devices = own }, renamed, kinds), renamed.ToImmutable());

		void Rename(string from, string to)
		{
			if (from != to)
			{
				renamed[from] = to;
			}
		}
	}

	/// <summary>
	/// What a profile from another PC lacks comes from the library, as after <see cref="Follow"/>. It has to do the same as there, so
	/// an axis that something in it reads stays without a resting position, which is listed as a difference like any other.
	/// </summary>
	/// <param name="profile">From <see cref="Join"/>, where everything that it lacks is removed.</param>
	internal static ProfileDocument WithWhatItLacks(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto> library)
	{
		var own = profile.Devices ?? None;
		foreach (var (alias, entry) in own.Where(entry => entry.Value.Removed is not null && Follows(library, own, entry.Key)).ToList())
		{
			var removed = entry.Removed!;
			var stays = removed.Where(thing => thing.EndsWith($".{DeviceThings.Neutral}", StringComparison.Ordinal)
				&& AxesThatRestElsewhere(Whole(library, own), Whole(library, own.SetItem(alias, entry with { Removed = removed.Remove(thing) }))) is { Count: > 0 } moved
				&& Reads(profile, moved)).ToImmutableSortedSet(removed.KeyComparer);
			own = own.SetItem(alias, entry with { Removed = stays.IsEmpty ? null : stays });
		}

		return profile with { Devices = own };
	}

	/// <summary>
	/// The same, but no device takes anything from the library yet: each is only in this profile until the user says otherwise.
	/// Only devices that are certainly the same get the library's ids.
	/// </summary>
	public static (ProfileDocument Profile, ImmutableSortedDictionary<string, string> Renamed) JoinApart(ProfileDocument profile, string fileName,
		ImmutableSortedDictionary<string, DeviceDto> library, CustomKinds? kinds = null)
	{
		var pairs = DeviceFileJoin.Pair(WithoutIgnored(profile.Devices), library).Select(static pair => pair.Kind == DevicePairKind.Certain ? pair : pair with { FileAlias = null });
		var (joined, renamed) = Join(profile, fileName, library, [..pairs], kinds);
		var own = joined.Devices!.Keys.Aggregate(joined.Devices, (left, alias) => Follows(library, left, alias) ? OnlyHere(library, left, alias)! : left);
		return (joined with { Devices = own }, renamed);
	}

	/// <summary>
	/// The device of the library that one is which is only in the profile: the one with its id, unless that is other hardware by
	/// now, or else one with its hardware that the profile doesn't have. Null if the library doesn't have it.
	/// </summary>
	public static DevicePair? Twin(ImmutableSortedDictionary<string, DeviceDto> library, ImmutableSortedDictionary<string, DeviceDto>? own, string alias)
	{
		if (Entry(own, alias) is not { From: DeviceOrigin.Profile } entry)
		{
			return null;
		}

		var free = library.Where(device => ProfileIds.Comparer.Equals(device.Key, alias) || Entry(own, device.Key) is null or { Ignored: true }).ToImmutableSortedDictionary();
		var pair = DeviceFileJoin.Pair(None.Add(alias, entry), free)[0];
		if (pair.Kind != DevicePairKind.Certain && Key(free, alias) is { } same
		    && (pair.Candidates.Contains(same) || entry.Identities is null or { IsEmpty: true } || library[same].Identities is null or { IsEmpty: true }))
		{
			return pair with { FileAlias = same, Kind = DevicePairKind.Certain };
		}

		return pair.FileAlias is null ? null : pair;
	}

	/// <summary>
	/// "From the library" for a device that is only in the profile, and "Save to the library" for one that the library doesn't
	/// have. What the profile lacks comes from there, see <see cref="Follow"/>.
	/// </summary>
	/// <param name="profile">As it is stored, with its library's name.</param>
	/// <param name="twin">What it is in the library, see <see cref="Twin"/>. Null: it is added there.</param>
	/// <param name="kinds">See <see cref="DeviceFileJoin.Rewrite"/>.</param>
	/// <returns>The id of the device is another one if the library has another for it.</returns>
	public static (ProfileDocument Profile, ImmutableSortedDictionary<string, DeviceDto> Library, string Alias) Attach(ProfileDocument profile,
		ImmutableSortedDictionary<string, DeviceDto> library, string alias, string? twin, CustomKinds? kinds = null)
	{
		if (Entry(profile.Devices, alias) is not { From: DeviceOrigin.Profile } entry)
		{
			return (profile, library, alias);
		}

		var id = twin ?? (Key(library, alias) is null ? alias : DeviceFileJoin.FreeId([..library.Keys, ..profile.Devices!.Keys], alias));
		if (id != alias)
		{
			// What the profile ignored until now is this device.
			var own = profile.Devices!.Remove(Key(profile.Devices, alias)!);
			own = (Key(own, id) is { } ignored ? own.Remove(ignored) : own).Add(id, entry);
			profile = DeviceFileJoin.Rewrite(profile with { Devices = own }, new Dictionary<string, string> { [alias] = id }, kinds);
		}

		if (twin is not null)
		{
			return (profile with { Devices = Follow(library, profile.Devices, id) }, library, id);
		}

		var saved = Save(library, profile.Devices, id);
		return (profile with { Devices = saved.Own }, saved.Library, id);
	}

	/// <summary>
	/// "Assign to another device" for one that the library doesn't have (<see cref="Missing"/>). It becomes one of the library
	/// that isn't in the profile, or, with hardware that the library doesn't know, one that is only in the profile. Its routes
	/// go along, and so does what the profile has itself.
	/// </summary>
	/// <param name="profile">As it is stored.</param>
	/// <param name="alias">The id of the missing one.</param>
	/// <param name="twin">The device of the library. Null for other hardware.</param>
	/// <param name="system">The operating system that the hardware is for.</param>
	/// <param name="hardware">Only without a twin.</param>
	/// <param name="kinds">See <see cref="DeviceFileJoin.Rewrite"/>.</param>
	/// <returns>The id that it has now. The same profile if it isn't missing.</returns>
	public static (ProfileDocument Profile, string Alias) Assign(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto> library, string alias, string? twin,
		string system, DeviceIdentityDto? hardware, CustomKinds? kinds = null)
	{
		if (Entry(profile.Devices, alias) is not { } entry || !IsMissing(library, alias, entry)
		    || twin is not null && (Key(library, twin) is null || Entry(profile.Devices, twin) is { Ignored: false }))
		{
			return (profile, alias);
		}

		var own = Without(library, profile.Devices, alias);
		if (twin is null)
		{
			var identities = hardware is null ? null : ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(system, hardware);
			return (profile with { Devices = own.SetItem(alias, Plain(entry) with { From = DeviceOrigin.Profile, Name = entry.Name ?? hardware?.ProductName, Identities = identities }) }, alias);
		}

		// The library knows its hardware. What the profile has removed is about the library of another PC.
		own = Without(library, own, twin).SetItem(twin, entry with { Identities = null, Removed = null });
		return (DeviceFileJoin.Rewrite(profile with { Devices = own }, new Dictionary<string, string> { [alias] = twin }, kinds), twin);
	}

	/// <summary>The profile has a copy of the devices in effect and follows no library anymore.</summary>
	public static ProfileDocument Leave(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto>? library)
	{
		var devices = Whole(library, profile.Devices);
		foreach (var (alias, device) in Ignored(library, profile.Devices))
		{
			devices = devices.SetItem(alias, device with { Ignored = true });
		}

		return profile with { DeviceFile = null, Devices = devices };
	}

	/// <summary>What a new profile stores beside the name of the library's file: none of its devices is in the profile until it is added.</summary>
	public static ImmutableSortedDictionary<string, DeviceDto> NoDevices => None;

	/// <summary>
	/// The same for a new profile that begins with the devices of another one: those that this one has from the library, and
	/// a copy of those that are only there. What the other profile has otherwise, or ignores, is its own affair.
	/// </summary>
	/// <param name="own">What the other profile stores beside the name of the same file. Null: all devices of the file.</param>
	public static ImmutableSortedDictionary<string, DeviceDto>? ForNewProfile(ImmutableSortedDictionary<string, DeviceDto>? own) =>
		own?.Where(static entry => !entry.Value.Ignored).ToImmutableSortedDictionary(static entry => entry.Key, static entry => entry.Value.From is null ? new() : entry.Value);

	/// <summary>
	/// The profile with an entry for each device. One from before the library names only the file, which means all of its
	/// devices, and what another profile saves there later must not get into it.
	/// </summary>
	public static ProfileDocument WithEntries(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto> library) =>
		profile is { DeviceFile: not null, Devices: null } ? profile with { Devices = Entries(library, null) } : profile;

	/// <summary>The devices of a profile without a library, without those that it ignores.</summary>
	internal static ImmutableSortedDictionary<string, DeviceDto> WithoutIgnored(ImmutableSortedDictionary<string, DeviceDto>? devices) =>
		devices is null ? None
		: devices.Values.Any(static device => device.Ignored) ? devices.RemoveRange(devices.Where(static device => device.Value.Ignored).Select(static device => device.Key))
		: devices;

	/// <summary>The devices with the ignored ones of another state, except for those whose ids are taken by now.</summary>
	internal static ImmutableSortedDictionary<string, DeviceDto>? WithIgnoredOf(ImmutableSortedDictionary<string, DeviceDto>? devices, ImmutableSortedDictionary<string, DeviceDto>? own)
	{
		foreach (var (alias, entry) in own ?? None)
		{
			if (entry.Ignored && Entry(devices, alias) is null)
			{
				devices = (devices ?? None).SetItem(alias, entry);
			}
		}

		return devices;
	}

	// ---- Changes of the library ------------------------------------------------------------------

	/// <summary>What was done to the library, thing by thing.</summary>
	public static ImmutableArray<LibraryChange> Changes(ImmutableSortedDictionary<string, DeviceDto> before, ImmutableSortedDictionary<string, DeviceDto> after)
	{
		var result = ImmutableArray.CreateBuilder<LibraryChange>();
		foreach (var alias in before.Keys.Union(after.Keys))
		{
			var (old, now) = (before.GetValueOrDefault(alias), after.GetValueOrDefault(alias));
			if (old is null || now is null)
			{
				result.Add(new() { Device = alias, Before = Text(old), After = Text(now) });
				continue;
			}

			if (ReferenceEquals(old, now))
			{
				continue;
			}

			var (was, wanted) = (DeviceThings.Of(old), DeviceThings.Of(now));
			foreach (var path in was.ChangedIn(wanted))
			{
				result.Add(new() { Device = alias, Thing = path, Before = was.Get(path), After = wanted.Get(path) });
			}

			if (!was.HasSameOrder(wanted))
			{
				result.Add(new() { Device = alias, Thing = DeviceThings.PictureOrder, Before = was.Order, After = wanted.Order });
			}
		}

		return result.ToImmutable();
	}

	/// <summary>What of a changed library has got into another state of it, on top of what both come from.</summary>
	/// <param name="library">The state that may have the changes, among others.</param>
	/// <param name="known">What both come from.</param>
	/// <param name="changed">The state with the changes.</param>
	public static ImmutableSortedDictionary<string, DeviceDto> Taken(
		ImmutableSortedDictionary<string, DeviceDto> library, ImmutableSortedDictionary<string, DeviceDto> known, ImmutableSortedDictionary<string, DeviceDto> changed)
	{
		var result = known;
		foreach (var alias in known.Keys.Union(changed.Keys))
		{
			var (old, now, there) = (known.GetValueOrDefault(alias), changed.GetValueOrDefault(alias), library.GetValueOrDefault(alias));
			if (ReferenceEquals(old, now))
			{
				continue;
			}

			if (now is null)
			{
				result = there is null ? result.Remove(alias) : result;
			}
			else if (there is null)
			{
				// Somebody has removed it since, or it never got there.
			}
			else if (old is null)
			{
				result = DeviceThings.IsSame(string.Empty, Text(now), Text(there)) ? result.SetItem(alias, now) : result;
			}
			else
			{
				var (was, wanted, has) = (DeviceThings.Of(old), DeviceThings.Of(now), DeviceThings.Of(there));
				result = Put(result, alias, wanted, [..was.ChangedIn(wanted).Where(path => DeviceThings.IsSame(path, wanted.Get(path), has.Get(path)))],
					hasOrder: !was.HasSameOrder(wanted) && has.HasSameOrder(wanted));
			}
		}

		return result;
	}

	/// <summary>
	/// What was changed in one state of the library, on top of another one that comes from the same state. Where both have
	/// changed the same, the first one's stays.
	/// </summary>
	/// <param name="known">What both come from.</param>
	/// <param name="changed">The state with the changes that are wanted.</param>
	public static ImmutableSortedDictionary<string, DeviceDto> Combine(
		ImmutableSortedDictionary<string, DeviceDto> library, ImmutableSortedDictionary<string, DeviceDto> known, ImmutableSortedDictionary<string, DeviceDto> changed)
	{
		foreach (var alias in known.Keys.Union(changed.Keys))
		{
			var (old, now) = (known.GetValueOrDefault(alias), changed.GetValueOrDefault(alias));
			if (ReferenceEquals(old, now))
			{
				continue;
			}

			if (now is null)
			{
				library = library.Remove(alias);
			}
			else if (old is null || !library.ContainsKey(alias))
			{
				// One that was removed in the other state and that nobody has changed here stays removed.
				library = old is not null && DeviceThings.IsSame(string.Empty, Text(old), Text(now)) ? library : library.SetItem(alias, now);
			}
			else
			{
				var (was, wanted) = (DeviceThings.Of(old), DeviceThings.Of(now));
				library = Put(library, alias, wanted, [..was.ChangedIn(wanted)], hasOrder: !was.HasSameOrder(wanted));
			}
		}

		return library;
	}

	/// <summary>Takes changes back. What somebody has changed again since stays, and is in <c>Left</c>, so that the user can be told.</summary>
	/// <param name="library">As it is now.</param>
	/// <param name="changes">From <see cref="Changes"/>.</param>
	public static (ImmutableSortedDictionary<string, DeviceDto> Library, ImmutableArray<LibraryChange> Left) Undo(
		ImmutableSortedDictionary<string, DeviceDto> library, ImmutableArray<LibraryChange> changes)
	{
		var left = ImmutableArray.CreateBuilder<LibraryChange>();

		// The order is looked at before a picture comes or goes, and restored after that.
		var orders = changes.Where(static change => change.Thing == DeviceThings.PictureOrder).ToList();
		foreach (var order in orders.Where(order => library.GetValueOrDefault(order.Device) is not { } device || DeviceThings.Of(device).Order != order.After).ToList())
		{
			left.Add(order);
			orders.Remove(order);
		}

		foreach (var change in changes.Where(static change => change.Thing != DeviceThings.PictureOrder))
		{
			var device = library.GetValueOrDefault(change.Device);
			if (change.Thing is not { } path)
			{
				if (!DeviceThings.IsSame(string.Empty, Text(device), change.After))
				{
					left.Add(change);
				}
				else
				{
					library = change.Before is null ? library.Remove(change.Device) : library.SetItem(change.Device, DeviceThings.Read(change.Before));
				}

				continue;
			}

			var things = device is null ? null : DeviceThings.Of(device);
			if (things is null || !DeviceThings.IsSame(path, things.Get(path), change.After))
			{
				left.Add(change);
				continue;
			}

			things.Set(path, change.Before);
			library = library.SetItem(change.Device, things.ToDevice());
		}

		foreach (var order in orders)
		{
			var things = DeviceThings.Of(library[order.Device]);
			things.Set(DeviceThings.PictureOrder, order.Before);
			things.Sort();
			library = library.SetItem(order.Device, things.ToDevice());
		}

		return (library, left.ToImmutable());
	}

	/// <summary>The axes with another neutral position than before, of devices that are in both.</summary>
	internal static HashSet<(string Device, Axis Axis)> AxesThatRestElsewhere(ImmutableSortedDictionary<string, DeviceDto> before, ImmutableSortedDictionary<string, DeviceDto> after)
	{
		var moved = new HashSet<(string Device, Axis Axis)>();
		foreach (var (alias, device) in after)
		{
			if (before.GetValueOrDefault(alias) is not { } was || ReferenceEquals(was, device))
			{
				continue;
			}

			foreach (var axis in Enum.GetValues<Axis>())
			{
				if (!DeviceFileJoin.IsSame(AxisReading.Entry(was, axis)?.Neutral, AxisReading.Entry(device, axis)?.Neutral))
				{
					moved.Add((ProfileIds.Normalize(alias), axis));
				}
			}
		}

		return moved;
	}

	/// <summary>
	/// What a profile has from the library, as a short text that is another one if something of it changes. It is kept with a
	/// version, because the library isn't part of that. When a device was seen last doesn't count, and neither does what the
	/// profile has itself.
	/// </summary>
	/// <param name="profile">As it is stored.</param>
	public static string Stamp(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto> library)
	{
		var own = WithEntries(profile, library).Devices;
		var devices = Whole(library, own).Where(device => Follows(library, own, device.Key)).ToImmutableSortedDictionary(static device => device.Key, static device => device.Value with
		{
			Identities = device.Value.Identities?.ToImmutableSortedDictionary(static identity => identity.Key, static identity => identity.Value with { LastSeen = null }),
		});
		var text = ProfileJson.Write(new DeviceFileDocument { FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = devices });
		return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16];
	}

	/// <summary>
	/// How many routes of a profile read an axis that rests elsewhere after a change of the library. What the profile sets
	/// itself hides the change, so this is about the devices in effect.
	/// </summary>
	public static int RoutesThatBehaveDifferently(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto> before, ImmutableSortedDictionary<string, DeviceDto> after)
	{
		return RoutesWithOtherDevices(profile, Whole(before, profile.Devices), Whole(after, profile.Devices));
	}

	/// <summary>
	/// The same for two states of the devices in effect. A route also reads what a shared modifier or a computed input reads
	/// that it uses, such as the lever of a shared blend. What reads the raw travel of the axis doesn't change.
	/// </summary>
	/// <param name="profile">Its own devices don't matter.</param>
	public static int RoutesWithOtherDevices(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto> before, ImmutableSortedDictionary<string, DeviceDto> after)
	{
		var moved = AxesThatRestElsewhere(before, after);
		return moved.Count == 0 ? 0
			: DeviceFileJoin.RoutesThatRead(profile, moved, (source, hasRouteSettings) => !Reading(before, source, hasRouteSettings).GivesTheSameAs(Reading(after, source, hasRouteSettings)));

		static AxisReading Reading(ImmutableSortedDictionary<string, DeviceDto> devices, DeviceAxisSourceDto source, bool hasRouteSettings) =>
			AxisReading.Of(devices, source with { Device = Key(devices, source.Device) ?? source.Device }, hasRouteSettings);
	}

	/// <summary>
	/// Whether anything in a profile reads an axis that rests elsewhere after a change of the library, also where no route uses it, such
	/// as a button that changes the mode. A source of the raw travel counts too: it reads the resting position while its device isn't
	/// connected.
	/// </summary>
	internal static bool BehavesDifferently(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto> before, ImmutableSortedDictionary<string, DeviceDto> after)
	{
		var moved = AxesThatRestElsewhere(Whole(before, profile.Devices), Whole(after, profile.Devices));
		return moved.Count > 0 && Reads(profile, moved);
	}

	private static bool Reads(ProfileDocument profile, HashSet<(string Device, Axis Axis)> axes)
	{
		var reads = false;
		DeviceFileJoin.VisitSources(profile, (device, input) => reads |= input.Axis is { } axis && axes.Contains((ProfileIds.Normalize(device), axis)));
		return reads;
	}

	// ----------------------------------------------------------------------------------------------

	private static string? Text(DeviceDto? device) => device is null ? null : DeviceThings.Write(device);

	private static DeviceDto? Entry(ImmutableSortedDictionary<string, DeviceDto>? own, string alias) =>
		own is not null && Key(own, alias) is { } key ? own[key] : null;

	private static ImmutableSortedDictionary<string, DeviceDto> Entries(ImmutableSortedDictionary<string, DeviceDto>? library, ImmutableSortedDictionary<string, DeviceDto>? own) =>
		own ?? (library ?? None).ToImmutableSortedDictionary(static device => device.Key, static _ => new DeviceDto());

	private static ImmutableSortedDictionary<string, DeviceDto> Without(
		ImmutableSortedDictionary<string, DeviceDto>? library, ImmutableSortedDictionary<string, DeviceDto>? own, string alias)
	{
		var entries = Entries(library, own);
		return Key(entries, alias) is { } key ? entries.Remove(key) : entries;
	}

	// The runtime compares aliases without regard to case.
	private static string? Key(ImmutableSortedDictionary<string, DeviceDto> devices, string alias) =>
		devices.ContainsKey(alias) ? alias : devices.Keys.FirstOrDefault(key => ProfileIds.Comparer.Equals(key, alias));

	private static DeviceDto Plain(DeviceDto device) =>
		device is { From: null, Ignored: false, Removed: null } ? device : device with { From = null, Ignored = false, Removed = null };
}
