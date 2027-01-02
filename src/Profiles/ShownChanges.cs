using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// What of the changes between two states of a profile somebody sees, in the lists and counts of versions. <see cref="ProfileDiff"/>
/// compares what is stored, which merging and saving need. A device that moves to the library is stored in another way then,
/// and still is the same device.
/// </summary>
public static partial class ShownChanges
{
	private const string Devices = "devices";
	private const string From = "from";

	/// <summary>
	/// The changes, with the devices as they are in effect where they come from somewhere else than before. The first change of
	/// such a device is that of its source. Without the names that nobody has given, and without choices that change nothing.
	/// </summary>
	public static ImmutableArray<ProfileChange> Compare(ProfileDocument before, ProfileDocument after)
	{
		var result = ImmutableArray.CreateBuilder<ProfileChange>();
		var moved = Moved(before, after);
		foreach (var change in ProfileDiff.Compare(before, after))
		{
			var isShown = change.Path switch
			{
				// Where the devices are says each of them, except for one library instead of another.
				["deviceFile"] => before.DeviceFile is not null && after.DeviceFile is not null && !FollowedDevices.IsSameFile(before, after),
				[Devices, var alias, ..] => !moved.Contains(alias, ProfileIds.Comparer) && !IsHidden(before, after, change),
				[Devices] => moved.IsEmpty,
				_ => !IsHidden(before, after, change),
			};
			if (isShown)
			{
				result.Add(change);
			}
		}

		foreach (var alias in moved)
		{
			result.AddRange(OfDevice(before, after, alias).Where(change => !IsHidden(before, after, change)));
		}

		return result.ToImmutable();
	}

	// ---- Devices ---------------------------------------------------------------------------------

	private enum Source
	{
		None,
		Ignored,
		Profile,
		Library,
	}

	private static ImmutableSortedDictionary<string, DeviceDto> OwnOf(ProfileDocument document) =>
		FollowedDevices.Stored(document).Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;

	private static DeviceDto? Find(ImmutableSortedDictionary<string, DeviceDto>? devices, string alias) =>
		devices is null ? null : devices.GetValueOrDefault(alias) ?? devices.FirstOrDefault(device => ProfileIds.Comparer.Equals(device.Key, alias)).Value;

	private static Source SourceOf(ProfileDocument document, string alias) => Find(OwnOf(document), alias) switch
	{
		// Beside a device file, no map of devices means all of the file. The page has an entry for each of them.
		null => document.DeviceFile is not null && FollowedDevices.Stored(document).Devices is null ? Source.Library : Source.None,
		{ Ignored: true } => Source.Ignored,
		{ From: null } when document.DeviceFile is not null => Source.Library,
		_ => Source.Profile,
	};

	private static bool IsSameFile(ProfileDocument one, ProfileDocument other) =>
		one.DeviceFile is null && other.DeviceFile is null || FollowedDevices.IsSameFile(one, other);

	/// <summary>Whether what the two store for a device can't be compared as it is.</summary>
	private static bool IsMoved(ProfileDocument before, ProfileDocument after, string alias) => !IsSameFile(before, after)
		|| (SourceOf(before, alias), SourceOf(after, alias)) is (Source.Profile, Source.Library) or (Source.Library, Source.Profile);

	private static ImmutableArray<string> Moved(ProfileDocument before, ProfileDocument after) =>
		[..OwnOf(before).Keys.Concat(OwnOf(after).Keys).Distinct(ProfileIds.Comparer).Where(alias => IsMoved(before, after, alias)).Order(StringComparer.Ordinal)];

	private static IEnumerable<ProfileChange> OfDevice(ProfileDocument before, ProfileDocument after, string alias)
	{
		var (was, now) = (SourceOf(before, alias), SourceOf(after, alias));
		ImmutableArray<string> path = [Devices, alias];
		if (was == Source.None || now == Source.None)
		{
			return was == now ? [] : [new() { Path = path, Before = Text(before, was), After = Text(after, now) }];
		}

		if (was == Source.Ignored || now == Source.Ignored)
		{
			return was == now ? [] : [new() { Path = path.Add("ignored"), Before = was == Source.Ignored ? "true" : null, After = now == Source.Ignored ? "true" : null }];
		}

		if (was == now)
		{
			// Of two libraries, only what the profile has itself is its own change.
			return ProfileDiff.Compare(path, Node(Find(OwnOf(before), alias) ?? new()), Node(Find(OwnOf(after), alias) ?? new()));
		}

		ProfileChange source = new() { Path = path.Add(From), Before = Origin(was), After = Origin(now) };
		// A library that can't be read, or isn't known here, leaves only the line that says where the device comes from.
		return InEffect(before, alias) is { } old && InEffect(after, alias) is { } device
			? ProfileDiff.Compare(path, Node(old), Node(device)).Prepend(source)
			: [source];


		string? Text(ProfileDocument document, Source source) => source == Source.None ? null : DeviceThings.Write(Find(OwnOf(document), alias) ?? new());
	}

	private static string? Origin(Source source) => source == Source.Profile ? "\"profile\"" : null;

	/// <summary>A device as the profile uses it. Null if only its library would know.</summary>
	private static DeviceDto? InEffect(ProfileDocument document, string alias) => SourceOf(document, alias) switch
	{
		Source.Profile => Find(OwnOf(document), alias) is { } own ? own with { From = null, Removed = null } : null,
		Source.Library when document.Followed?.Library is not null => Find(document.Devices, alias),
		_ => null,
	};

	private static JsonObject Node(DeviceDto device)
	{
		var node = JsonNode.Parse(DeviceThings.Write(device with { From = null, Ignored = false }))!.AsObject();
		// The first name of an axis is an added name, and not an added map of axes.
		foreach (var map in (string[])["identities", "axes", "buttons", "groups"])
		{
			node[map] ??= new JsonObject();
		}

		// When a device was seen last says nothing about it.
		foreach (var (_, identity) in node["identities"]!.AsObject())
		{
			(identity as JsonObject)?.Remove("lastSeen");
		}

		return node;
	}

	/// <summary>
	/// Whether a device has to be taken over as a whole, because the two states have it from different places. What
	/// <see cref="ProfileDiff"/> says of it doesn't lead from one to the other then.
	/// </summary>
	public static bool IsWhole(ProfileDocument now, ProfileDocument then, string alias) => IsMoved(now, then, alias);

	/// <summary>
	/// What makes a device look like it was in another state, if <see cref="IsWhole"/>. It has its own settings then, unless
	/// both states follow the same library.
	/// </summary>
	/// <returns>Null if it already does, or if nobody knows what it was.</returns>
	public static ProfileChange? Restore(ProfileDocument now, ProfileDocument then, string alias)
	{
		var stored = FollowedDevices.Stored(now);
		var devices = OwnOf(now);
		var source = SourceOf(then, alias);
		var entry = source switch
		{
			Source.None => null,
			_ when IsSameFile(now, then) => Find(OwnOf(then), alias),
			// The other library may know the hardware that this one doesn't.
			Source.Ignored => Find(DeviceLibrary.Ignored(then.Followed?.Library, OwnOf(then)), alias) is { } known ? known with { Ignored = true } : null,
			_ => InEffect(then, alias) is { } used ? used with { From = now.DeviceFile is null ? null : DeviceOrigin.Profile } : null,
		};
		if (entry is null && source != Source.None || stored.Devices is null && stored.DeviceFile is not null)
		{
			return null;
		}

		var key = devices.Keys.FirstOrDefault(known => ProfileIds.Comparer.Equals(known, alias)) ?? alias;
		ImmutableArray<string> path = [Devices, key];
		var (was, next) = (ProfileDiff.Value(stored, path), entry is null ? null : ProfileDiff.Value(stored with { Devices = devices.SetItem(key, entry) }, path));
		return was == next ? null : new() { Path = path, Before = was, After = next };
	}

	// ---- What nobody needs to see ----------------------------------------------------------------

	/// <summary>
	/// Whether a change is about something that no part of the page shows and that does nothing: the mark of a name that was made
	/// up, a choice for reading an axis that leads to the same as before, a number of a blend that it has no use for, where the
	/// profile came from, or when a device was seen last.
	/// </summary>
	public static bool IsHidden(ProfileDocument before, ProfileDocument after, ProfileChange change) => IsHidden(before, after, change, change.Path);

	/// <param name="old">Where it was before, if a step of several modifiers was moved.</param>
	internal static bool IsHidden(ProfileDocument before, ProfileDocument after, ProfileChange change, ImmutableArray<string> old)
	{
		var path = change.Path;
		if (path is ["origin", ..] or [Devices, _, "identities", _, "lastSeen"] or ["outputs", _, "smoothed", _, "autoName"])
		{
			return true;
		}

		// The settings of a custom type have names of their own.
		if (change.IsOrder || path[0] is not ("routes" or "curves") || path.Contains("values"))
		{
			return false;
		}

		return path switch
		{
			[_, _, .., "autoName"] => true,
			[_, _, .., "source", "base"] => ReadingAt(before, old[..^1]) is { } was && ReadingAt(after, path[..^1]) is { } now
				&& (was.FollowsAxis == now.FollowsAxis || was.RestsAt is null && now.RestsAt is null),
			// Without holding, a blend has no use for them.
			[_, _, .., CurveTunes.FadeStart or CurveTunes.FadeEnd or "offsetDecayMs" or "restThreshold"] => !Holds(before, old[..^1]) && !Holds(after, path[..^1]),
			[_, _, .., "steps" or "factors" or "switchAxes"] when Inside(change) is { } inner => inner.All(one => IsHidden(before, after, one)),
			_ => false,
		};
	}

	/// <summary>The changes in a list of modifiers that has as many as before. They have no ids, so their places are in the paths.</summary>
	/// <returns>Null if it has another number of them.</returns>
	internal static ImmutableArray<ProfileChange>? Inside(ProfileChange change)
	{
		if (change.Before is null || change.After is null || JsonNode.Parse(change.Before) is not JsonArray was || JsonNode.Parse(change.After) is not JsonArray now || was.Count != now.Count)
		{
			return null;
		}

		return [..Enumerable.Range(0, now.Count).SelectMany(index => ProfileDiff.Compare(change.Path.Add(index.ToString(CultureInfo.InvariantCulture)), was[index], now[index]))];
	}

	/// <summary>The axis at a path, also in a list of modifiers. Null if there is another source, or none.</summary>
	internal static DeviceAxisSourceDto? AxisAt(ProfileDocument document, ImmutableArray<string> path) =>
		NodeAt(document, path)?.Deserialize(ProfileJsonContext.Default.AxisSourceDto) as DeviceAxisSourceDto;

	/// <summary>The modifier at a path, also in a list of them. Null if there is something else, or nothing.</summary>
	internal static ModifierDto? ModifierAt(ProfileDocument document, ImmutableArray<string> path) =>
		NodeAt(document, path) is { } node && node["kind"] is not null ? node.Deserialize(ProfileJsonContext.Default.ModifierDto) : null;

	private static bool Holds(ProfileDocument document, ImmutableArray<string> path) => ModifierAt(document, path) is BlendedCurveDto { Stateful: true };

	private static JsonObject? NodeAt(ProfileDocument document, ImmutableArray<string> path)
	{
		JsonNode? node = ProfileJson.ToNode(document, DeviceThings.Mark);
		foreach (var part in path)
		{
			node = node switch
			{
				JsonObject map => map[part],
				JsonArray list => list.FirstOrDefault(item => item is JsonObject known && known["id"] is JsonValue id && ProfileIds.Comparer.Equals(id.ToString(), part))
					?? (int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < list.Count ? list[index] : null),
				_ => null,
			};
		}

		return node as JsonObject;
	}

	/// <summary>How the axis at a path is read. Null if there is none, or if only the library knows where it rests and isn't known here.</summary>
	internal static AxisReading? ReadingAt(ProfileDocument document, ImmutableArray<string> path)
	{
		if (AxisAt(document, path) is not { } source || document.DeviceFile is not null && document.Followed?.Library is null)
		{
			return null;
		}

		var route = path[0] == "routes" ? document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, path[1])) : null;
		var place = path is [_, _, "switchAxes", var index, "source"] ? $"switchAxes[{index}].source" : string.Join('.', path.Skip(2));
		var own = route is null ? null : AxisReading.SourcesOf(route).Concat(route is FineAxisRouteDto fine ? AxisReading.SwitchAxesOf(fine) : []).FirstOrDefault(other => other.Path == place);
		return AxisReading.Of(document.Devices, source, own?.HasRouteSettings ?? false);
	}
}