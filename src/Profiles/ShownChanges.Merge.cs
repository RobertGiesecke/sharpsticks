using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

// Taking over from another branch what the lists of changes say of it.
public static partial class ShownChanges
{
	/// <summary>
	/// What another branch did, as <see cref="ProfileMerge.Compare"/> says it, but with the devices as they are in effect: one that
	/// comes from somewhere else in one of the three states is one change, which makes it as it is there.
	/// </summary>
	/// <param name="start">The last state that both had in common.</param>
	/// <returns>What there is to take over. A device that follows a library here needs <see cref="WithLibrary"/> too.</returns>
	public static ImmutableArray<MergeChange> Merge(ProfileDocument start, ProfileDocument theirs, ProfileDocument ours)
	{
		var whole = Moved(start, theirs).Union(Moved(start, ours), ProfileIds.Comparer).Union(Moved(ours, theirs), ProfileIds.Comparer).ToHashSet(ProfileIds.Comparer);
		var result = ImmutableArray.CreateBuilder<MergeChange>();
		foreach (var change in ProfileMerge.Compare(start, theirs, ours, withOwn: false))
		{
			var isOffered = change.Theirs.Path switch
			{
				// A library comes along with the devices that follow it. Only another one is something of its own.
				["deviceFile"] => theirs.DeviceFile is not null && ours.DeviceFile is not null && !FollowedDevices.IsSameFile(ours, theirs),
				[Devices, var alias, ..] => !whole.Contains(alias),
				[Devices] => whole.Count == 0,
				_ => true,
			};
			if (isOffered)
			{
				result.Add(change);
			}
		}

		foreach (var alias in whole.Order(StringComparer.Ordinal))
		{
			if (OfDevice(start, theirs, alias).Any() && OfDevice(ours, theirs, alias).Any())
			{
				result.Add(new() { Theirs = ToTake(ours, theirs, alias), Ours = [..OfDevice(start, ours, alias)] });
			}
		}

		return result.ToImmutable();
	}

	/// <summary>The device as the other branch stores it, so that it follows the library if it does there.</summary>
	private static ProfileChange ToTake(ProfileDocument ours, ProfileDocument theirs, string alias)
	{
		var (stored, devices) = (FollowedDevices.Stored(ours), OwnOf(ours));
		var own = Find(OwnOf(theirs), alias);
		var entry = SourceOf(theirs, alias) switch
		{
			Source.None => null,
			Source.Library => own ?? new(),
			// The library here may not know the hardware.
			Source.Ignored when !IsSameFile(ours, theirs) => (Find(DeviceLibrary.Ignored(theirs.Followed?.Library, OwnOf(theirs)), alias) ?? new()) with { Ignored = true },
			Source.Ignored => own,
			_ => own! with { From = ours.DeviceFile is null ? null : DeviceOrigin.Profile, Removed = null },
		};
		var key = devices.Keys.FirstOrDefault(known => ProfileIds.Comparer.Equals(known, alias)) ?? alias;
		ImmutableArray<string> path = [Devices, key];
		return new() { Path = path, Before = ProfileDiff.Value(stored, path), After = entry is null ? null : ProfileDiff.Value(stored with { Devices = devices.SetItem(key, entry) }, path) };
	}

	/// <summary>
	/// False for a device that follows a library which can't be read, if this profile would have to get that library with it, or
	/// has a library itself that can't be read and says nothing of its devices. Nobody knows what the device would be then.
	/// </summary>
	/// <param name="change">From <see cref="Merge"/>.</param>
	public static bool CanTake(ProfileDocument ours, ProfileDocument theirs, ProfileChange change) => change.Path is not [Devices, var alias, ..]
		|| (ours.DeviceFile is null ? theirs.Followed?.Library is not null || SourceOf(theirs, alias) != Source.Library : FollowedDevices.Stored(ours).Devices is not null);

	/// <summary>
	/// The changes, and the library if one of the devices among them follows it and the profile has none yet. All its other
	/// devices are only in the profile then, as they were.
	/// </summary>
	/// <param name="changes">From <see cref="Merge"/>.</param>
	public static ImmutableArray<ProfileChange> WithLibrary(ProfileDocument ours, ProfileDocument theirs, ImmutableArray<ProfileChange> changes)
	{
		var taken = changes.Where(static change => change.Path is [Devices, _]).Select(static change => change.Path[1]).ToHashSet(ProfileIds.Comparer);
		if (ours.DeviceFile is not null || theirs.DeviceFile is null || !taken.Any(alias => SourceOf(theirs, alias) == Source.Library))
		{
			return changes;
		}

		var stays = OwnOf(ours).Keys.Where(alias => !taken.Contains(alias) && SourceOf(ours, alias) == Source.Profile)
			.Concat(changes.Where(change => change.Path is [Devices, var alias] && SourceOf(theirs, alias) == Source.Profile).Select(static change => change.Path[1]));
		return
		[
			new() { Path = ["deviceFile"], After = JsonValue.Create(theirs.DeviceFile).ToJsonString() },
			..changes,
			..stays.Select(static alias => new ProfileChange { Path = [Devices, alias, From], After = Origin(Source.Profile) }),
		];
	}

	/// <summary>The value of a third state at the path of a change that <see cref="Compare"/> has found between two, in the same terms.</summary>
	/// <returns>The value before the change if nobody knows it.</returns>
	internal static string? Value(ProfileDocument document, ProfileDocument before, ProfileDocument after, ProfileChange change)
	{
		// From the same place in all three, only what the profile has itself is compared.
		if (change.Path is not [Devices, var alias, _, ..] || SourceOf(document, alias) is var source && source == SourceOf(before, alias) && source == SourceOf(after, alias))
		{
			return ProfileDiff.Value(document, change.Path);
		}

		if (source is Source.Library or Source.Profile && change.Path is [_, _, From])
		{
			return Origin(source);
		}

		if (InEffect(document, alias) is not { } device)
		{
			return change.Before;
		}

		JsonNode? node = Node(device);
		foreach (var part in change.Path.Skip(2))
		{
			node = (node as JsonObject)?[part];
		}

		return node?.ToJsonString();
	}
}
