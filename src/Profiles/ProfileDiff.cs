using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>One value of a profile that is another one, or an item that was added or removed.</summary>
public sealed record ProfileChange
{
	/// <summary>
	/// Where it is: the names of properties, and for an item of a list its id. A route's exponent is at
	/// <c>routes</c>, its id, <c>modifier</c>, <c>exponent</c>.
	/// </summary>
	public required ImmutableArray<string> Path { get; init; }

	/// <summary>Whether it is this item or something in it.</summary>
	public bool IsAt(params ReadOnlySpan<string> path) => Path.AsSpan().StartsWith(path);

	/// <summary>The value before as JSON. Null if it wasn't there.</summary>
	public string? Before { get; init; }

	/// <summary>The value now as JSON. Null if it isn't there anymore.</summary>
	public string? After { get; init; }

	/// <summary>The items of the list at <see cref="Path"/> were moved. The values are then the lists of their ids.</summary>
	public bool IsOrder { get; init; }

	/// <summary>For an item that was added: the id of the one before it. Null if it is the first.</summary>
	public string? Behind { get; init; }

	/// <summary>Whether both can't be done: they lead to different values, or one removes what the other changes.</summary>
	public bool Contradicts(ProfileChange other) =>
		IsOrder == other.IsOrder
		&& (Path.Length == other.Path.Length ? After != other.After : !IsOrder)
		&& (StartsWith(other.Path) || other.StartsWith(Path));

	internal bool StartsWith(ImmutableArray<string> path) => Path.Length >= path.Length && Path.AsSpan()[..path.Length].SequenceEqual(path.AsSpan());
}

/// <summary>Compares two states of a profile by id and not by text, so that a route that was moved or renamed shows as just that.</summary>
public static class ProfileDiff
{
	private const string Id = "id";

	/// <summary>What is another in the two. What only the editor remembers doesn't count, see <see cref="EditorMemory"/>.</summary>
	/// <param name="withOwn">Also what belongs to the profile and not to a branch: its name and programs.</param>
	public static ImmutableArray<ProfileChange> Compare(ProfileDocument before, ProfileDocument after, bool withOwn = true)
	{
		var changes = ImmutableArray.CreateBuilder<ProfileChange>();
		(before, after) = (FollowedDevices.Stored(before), FollowedDevices.Stored(after));
		var (old, now) = (Node(before), Node(after));
		EditorMemory.Remove(old);
		EditorMemory.Remove(now);
		foreach (var name in Names(old, now))
		{
			if (name is "formatVersion" or Id || !withOwn && name is "name" or "activation")
			{
				continue;
			}

			// Beside a device file, no map of devices means all of the file, and an empty one means none.
			if (name == "devices" && before.DeviceFile is { } file && string.Equals(file, after.DeviceFile, StringComparison.OrdinalIgnoreCase)
			    && (before.Devices is null) != (after.Devices is null))
			{
				changes.Add(new() { Path = [name], Before = old[name]?.ToJsonString(), After = now[name]?.ToJsonString() });
				continue;
			}

			// The first curve makes the whole map of curves appear. That is an added curve, not an added map.
			var (oldPart, nowPart) = (old[name], now[name]);
			var isMap = nowPart is JsonObject || oldPart is JsonObject;
			var isList = Items(oldPart) is not null && Items(nowPart) is not null;
			Compare([name], isMap ? oldPart ?? new JsonObject() : isList ? oldPart ?? new JsonArray() : oldPart,
				isMap ? nowPart ?? new JsonObject() : isList ? nowPart ?? new JsonArray() : nowPart, null, changes);
		}

		return changes.ToImmutable();
	}

	/// <summary>What is another in two parts of a profile, as it is written.</summary>
	/// <param name="path">What the paths of the changes start with.</param>
	internal static ImmutableArray<ProfileChange> Compare(ImmutableArray<string> path, JsonNode? before, JsonNode? after)
	{
		var changes = ImmutableArray.CreateBuilder<ProfileChange>();
		Compare(path, before, after, null, changes);
		return changes.ToImmutable();
	}

	/// <summary>Makes the changes in another state of the same profile. In the editor, the library is the one of that state.</summary>
	/// <exception cref="ProfileException">They don't fit there.</exception>
	public static ProfileDocument Apply(ProfileDocument document, IEnumerable<ProfileChange> changes)
	{
		var root = Node(document);

		// The order first: it is one of items that were there before, and new ones have their place next to those.
		foreach (var change in changes.OrderByDescending(static change => change.IsOrder))
		{
			Apply(root, change);
		}

		var result = ProfileJson.Parse(root.ToJsonString());
		return document.Followed is { } followed && FollowedDevices.IsSameFile(document, result) ? FollowedDevices.Of(result, followed.Library) : result;
	}

	/// <summary>The value at a path as JSON, or null if there is none.</summary>
	internal static string? Value(ProfileDocument document, ImmutableArray<string> path)
	{
		JsonNode? node = Node(document);
		foreach (var part in path)
		{
			node = Child(node, part);
		}

		return node?.ToJsonString();
	}

	/// <summary>The id of the item before the one at a path. Null if it is the first, or in no list.</summary>
	internal static string? Before(ProfileDocument document, ImmutableArray<string> path)
	{
		JsonNode? node = Node(document);
		foreach (var part in path[..^1])
		{
			node = Child(node, part);
		}

		return node is JsonArray list && IndexOf(list, path[^1]) is > 0 and var index ? IdOf(list[index - 1]) : null;
	}

	private static JsonObject Node(ProfileDocument document) => ProfileJson.ToNode(document, DeviceThings.Mark);

	private static IEnumerable<string> Names(JsonObject one, JsonObject other) =>
		one.Select(static property => property.Key).Union(other.Select(static property => property.Key));

	private static void Compare(ImmutableArray<string> path, JsonNode? before, JsonNode? after, string? behind, ImmutableArray<ProfileChange>.Builder changes)
	{
		if (JsonNode.DeepEquals(before, after))
		{
			return;
		}

		// The properties of one kind mean nothing to another one.
		if (before is JsonObject oldObject && after is JsonObject newObject
		    && JsonNode.DeepEquals(oldObject[ProfileJson.Discriminator], newObject[ProfileJson.Discriminator])
		    && !HasNulls(oldObject) && !HasNulls(newObject) && !DirectSources.IsOne(oldObject))
		{
			foreach (var name in Names(oldObject, newObject))
			{
				Compare(path.Add(name), oldObject[name], newObject[name], null, changes);
			}
		}
		else if (before is not null && after is not null && Items(before) is { } old && Items(after) is { } now)
		{
			foreach (var (id, item) in old)
			{
				Compare(path.Add(id), item, now.Find(other => ProfileIds.Comparer.Equals(other.Id, id)).Item, null, changes);
			}

			for (var index = 0; index < now.Count; index++)
			{
				if (!old.Exists(other => ProfileIds.Comparer.Equals(other.Id, now[index].Id)))
				{
					Compare(path.Add(now[index].Id), null, now[index].Item, index == 0 ? null : now[index - 1].Id, changes);
				}
			}

			var (oldOrder, newOrder) = (Common(old, now), Common(now, old));
			if (!oldOrder.SequenceEqual(newOrder, ProfileIds.Comparer))
			{
				changes.Add(new() { Path = path, Before = Order(oldOrder), After = Order(newOrder), IsOrder = true });
			}
		}
		else
		{
			changes.Add(new() { Path = path, Before = before?.ToJsonString(), After = after?.ToJsonString(), Behind = behind });
		}
	}

	// Null and a missing value are the same to a comparison, but settings of the user's own types can tell them apart.
	private static bool HasNulls(JsonObject node) => node.Any(static property => property.Value is null);

	private static string Order(IEnumerable<string> ids) => new JsonArray([..ids.Select(static id => (JsonNode)JsonValue.Create(id))]).ToJsonString();

	private static List<string> Common(List<(string Id, JsonNode Item)> list, List<(string Id, JsonNode Item)> other) =>
		[..list.Select(static item => item.Id).Where(id => other.Exists(item => ProfileIds.Comparer.Equals(item.Id, id)))];

	/// <summary>The items of a list by their id. Null for a list whose items have none: it is one value.</summary>
	private static List<(string Id, JsonNode Item)>? Items(JsonNode? node)
	{
		if (node is null)
		{
			return [];
		}

		if (node is not JsonArray list)
		{
			return null;
		}

		var result = new List<(string Id, JsonNode Item)>();
		foreach (var element in list)
		{
			if (element is not JsonObject item || IdOf(item) is not { } id || result.Exists(other => ProfileIds.Comparer.Equals(other.Id, id)))
			{
				return null;
			}

			result.Add((id, item));
		}

		return result;
	}

	private static string? IdOf(JsonNode? item) => item is JsonObject node && node[Id] is JsonValue value && value.TryGetValue<string>(out var id) ? id : null;

	private static JsonNode? Child(JsonNode? node, string name) => node switch
	{
		JsonObject map => map[name],
		JsonArray list => list.FirstOrDefault(item => ProfileIds.Comparer.Equals(IdOf(item), name)),
		_ => null,
	};

	private static void Apply(JsonObject root, ProfileChange change)
	{
		JsonNode node = root;
		foreach (var name in change.IsOrder ? change.Path : change.Path[..^1])
		{
			if (Child(node, name) is not { } child)
			{
				if (change.After is null || node is not JsonObject parent)
				{
					// What it changes isn't there. A removal has nothing left to do then.
					return;
				}

				child = parent[name] = name is "routes" or "layers" or "layerControls" or "valueOutputs" or "rules" ? new JsonArray() : new JsonObject();
			}

			node = child;
		}

		var value = change.After is null ? null : JsonNode.Parse(change.After);
		if (change.IsOrder)
		{
			if (node is JsonArray moved)
			{
				Sort(moved, [..value!.AsArray().Select(static id => id!.GetValue<string>())]);
			}

			return;
		}

		var last = change.Path[^1];
		switch (node)
		{
			case JsonObject map when value is null:
				map.Remove(last);
				break;
			case JsonObject map:
				map[last] = value;
				break;
			case JsonArray list:
				var index = IndexOf(list, last);
				if (value is null)
				{
					if (index >= 0)
					{
						list.RemoveAt(index);
					}
				}
				else if (index >= 0)
				{
					list[index] = value;
				}
				else
				{
					// Without the one it stood behind, it goes to the end.
					var behind = change.Behind is null ? -1 : IndexOf(list, change.Behind);
					list.Insert(change.Behind is not null && behind < 0 ? list.Count : behind + 1, value);
				}

				break;
		}
	}

	private static int IndexOf(JsonArray list, string id)
	{
		for (var index = 0; index < list.Count; index++)
		{
			if (ProfileIds.Comparer.Equals(IdOf(list[index]), id))
			{
				return index;
			}
		}

		return -1;
	}

	/// <summary>Puts the named items in this order, on the places that they have together. All others stay where they are.</summary>
	private static void Sort(JsonArray list, List<string> order)
	{
		var items = list.ToList();
		var places = Enumerable.Range(0, items.Count).Where(index => order.Contains(IdOf(items[index])!, ProfileIds.Comparer)).ToList();
		var sorted = places.Select(index => items[index]).OrderBy(item => order.FindIndex(id => ProfileIds.Comparer.Equals(id, IdOf(item)))).ToList();
		for (var index = 0; index < places.Count; index++)
		{
			items[places[index]] = sorted[index];
		}

		list.Clear();
		foreach (var item in items)
		{
			list.Add(item);
		}
	}
}

/// <summary>A change of one side, and what the other side did there.</summary>
public sealed record MergeChange
{
	public required ProfileChange Theirs { get; init; }

	/// <summary>What was changed on this side in the same place. Empty if it isn't a conflict.</summary>
	public ImmutableArray<ProfileChange> Ours { get; init; } = [];

	public bool IsConflict => !Ours.IsEmpty;
}

/// <summary>
/// Compares what was done on two sides since a common state. What only one side changed goes together.
/// What both changed to different values is for the user to decide (library design, section 6c).
/// </summary>
public static class ProfileMerge
{
	/// <param name="baseline">The last state that both sides had in common.</param>
	/// <param name="withOwn">See <see cref="ProfileDiff.Compare(ProfileDocument,ProfileDocument,bool)"/>.</param>
	/// <returns>What the other side did, without what is the same on this side already.</returns>
	public static ImmutableArray<MergeChange> Compare(ProfileDocument baseline, ProfileDocument theirs, ProfileDocument ours, bool withOwn = true)
	{
		var mine = ProfileDiff.Compare(baseline, ours, withOwn);
		var result = ImmutableArray.CreateBuilder<MergeChange>();
		foreach (var change in ProfileDiff.Compare(baseline, theirs, withOwn))
		{
			if (mine.Any(other => other.Path.AsSpan().SequenceEqual(change.Path.AsSpan()) && other.IsOrder == change.IsOrder && other.After == change.After))
			{
				continue;
			}

			var against = mine.RemoveAll(other => !other.Contradicts(change));
			var theirsHere = change;
			if (against.FirstOrDefault(other => other.Path.Length < change.Path.Length) is { } wider)
			{
				// This side has removed or replaced the whole item. Taking the other side's change means its whole item.
				theirsHere = new() { Path = wider.Path, Before = wider.Before, After = ProfileDiff.Value(theirs, wider.Path), Behind = ProfileDiff.Before(theirs, wider.Path) };
				if (result.Any(known => known.Theirs.Path.AsSpan().SequenceEqual(wider.Path.AsSpan())))
				{
					continue;
				}
			}

			result.Add(new() { Theirs = theirsHere, Ours = against });
		}

		return result.ToImmutable();
	}

	/// <summary>Adds what the other side did to this one. Conflicts stay as they are here.</summary>
	/// <exception cref="ProfileException">The two don't fit together.</exception>
	public static ProfileDocument Combine(ProfileDocument ours, IEnumerable<MergeChange> changes) =>
		ProfileDiff.Apply(ours, changes.Where(static change => !change.IsConflict).Select(static change => change.Theirs));

	/// <summary>The change together with the added items that it uses, such as a route with its new curve.</summary>
	/// <param name="all">The changes that can be taken.</param>
	public static ImmutableArray<ProfileChange> WithNeeded(ProfileChange change, ImmutableArray<MergeChange> all)
	{
		var result = new List<ProfileChange> { change };
		for (var index = 0; index < result.Count; index++)
		{
			var used = new HashSet<string>(ProfileIds.Comparer);
			Collect(result[index].After is { } text ? JsonNode.Parse(text) : null, used);
			result.AddRange(all.Select(static other => other.Theirs)
				.Where(other => other is { Before: null, After: not null, Path.Length: 2 } && used.Contains(other.Path[1]) && !result.Contains(other)));
		}

		return [..result];
	}

	/// <summary>Whether the profile has what the change leads to.</summary>
	public static bool IsIn(ProfileDocument document, ProfileChange change)
	{
		var value = ProfileDiff.Value(document, change.Path);
		if (!change.IsOrder)
		{
			return value == change.After;
		}

		var wanted = JsonNode.Parse(change.After!)!.AsArray().Select(static id => id!.GetValue<string>()).ToList();
		var now = (value is null ? [] : JsonNode.Parse(value)!.AsArray()).Select(static item => (string?)item?["id"])
			.OfType<string>().Where(id => wanted.Contains(id, ProfileIds.Comparer)).ToList();
		return now.SequenceEqual(wanted.Where(id => now.Contains(id, ProfileIds.Comparer)), ProfileIds.Comparer);
	}

	private static void Collect(JsonNode? node, HashSet<string> texts)
	{
		switch (node)
		{
			case JsonObject map:
				foreach (var (_, value) in map)
				{
					Collect(value, texts);
				}

				break;
			case JsonArray list:
				foreach (var item in list)
				{
					Collect(item, texts);
				}

				break;
			case JsonValue value when value.TryGetValue<string>(out var text):
				texts.Add(text);
				break;
		}
	}
}
