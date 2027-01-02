using System.Globalization;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// Gives the routes, curves and states of a script that is imported again the ids they had in the import before (library design,
/// "Importing in the app"). The export makes an id from what a route does: its layer, input and output. Several with the same
/// ones, such as two macros on one button, only get a number, so one that was inserted takes the id of the next one.
/// </summary>
internal static class ImportPairing
{
	private const string Id = "id";

	/// <summary>The lists whose entries get their id from what they do. Those of modes are named by the script.</summary>
	private static readonly ImmutableArray<string> _Lists = ["layerControls", "routes", "valueOutputs"];

	private static IEnumerable<JsonObject> AllItems(JsonObject root) => _Lists.SelectMany(list => Items(root[list]));

	/// <summary>The maps whose entries are named from elsewhere.</summary>
	/// <param name="Name">What the file calls the map.</param>
	/// <param name="Kind">The <c>kind</c> of an object that names an entry.</param>
	/// <param name="Property">Where that object has the id.</param>
	private sealed record SharedMap(string Name, string Kind, string Property)
	{
		public string? Read(JsonObject item) => item["kind"] is JsonValue kind && kind.TryGetValue(out string? text) && text == Kind
			&& item[Property] is JsonValue named && named.TryGetValue(out string? id) ? id : null;
	}

	private static readonly ImmutableArray<SharedMap> _Maps = [new("curves", "ref", "curve"), new("computed", ComputedSourceDto.Kind, "source")];

	/// <param name="before">What the script gave last time.</param>
	/// <param name="now">What it gives now.</param>
	public static ProfileDocument Align(ProfileDocument before, ProfileDocument now)
	{
		var (old, root) = (Node(before), Node(now));
		var used = Ids(old).Concat(Ids(root)).ToHashSet(ProfileIds.Comparer);
		var pairs = new List<(JsonObject? Old, JsonObject New)>();
		foreach (var list in _Lists)
		{
			pairs.AddRange(Pair(Items(old[list]), Items(root[list]), old, root, static item => Base(IdOf(item))));
		}

		// The id of a zone has that of its route in it, which can have changed.
		var zones = pairs.Where(static pair => pair.New["zones"] is not null)
			.SelectMany(pair => Pair(Items(pair.Old?["zones"]), Items(pair.New["zones"]), old, root, static zone => zone["target"]?.ToJsonString() ?? string.Empty)).ToArray();
		// A rule is the same one as long as it has the same condition and follows the same axis.
		var rules = pairs.Where(static pair => pair.New["rules"] is not null)
			.SelectMany(pair => Pair(Items(pair.Old?["rules"]), Items(pair.New["rules"]), old, root, static rule => $"{rule["when"]?.ToJsonString()}|{rule["along"]?.ToJsonString()}")).ToArray();
		RenameRoutes(root, Names([..pairs, ..zones, ..rules], used));

		// The routes have their ids by now, so they tell which curve is which.
		foreach (var map in _Maps)
		{
			RenameEntries(root, map, Entries(map, old, root, used));
		}

		return ProfileJson.Parse(root.ToJsonString());
	}

	/// <summary>Those with the same content first, and then the rest in order.</summary>
	/// <param name="key">The same for all that can be each other.</param>
	private static List<(JsonObject? Old, JsonObject New)> Pair(JsonObject[] old, JsonObject[] now, JsonObject oldRoot, JsonObject nowRoot, Func<JsonObject, string> key)
	{
		var pairs = new List<(JsonObject?, JsonObject)>();
		var groups = old.ToLookup(key, ProfileIds.Comparer);
		foreach (var group in now.GroupBy(key, ProfileIds.Comparer))
		{
			var left = groups[group.Key].Select(item => (Item: item, Content: Content(item, oldRoot))).ToList();
			var rest = new List<JsonObject>();
			foreach (var item in group)
			{
				var content = Content(item, nowRoot);
				var same = left.FindIndex(other => other.Content == content);
				if (same < 0)
				{
					rest.Add(item);
					continue;
				}

				pairs.Add((left[same].Item, item));
				left.RemoveAt(same);
			}

			pairs.AddRange(rest.Select((item, index) => (index < left.Count ? left[index].Item : null, item)));
		}

		return pairs;
	}

	/// <summary>Which id becomes which. Something new must not get one that a route had, or it would look like that one with changes.</summary>
	private static Dictionary<string, string> Names(IEnumerable<(JsonObject? Old, JsonObject New)> pairs, HashSet<string> used)
	{
		var names = new Dictionary<string, string>(ProfileIds.Comparer);
		foreach (var (old, now) in pairs)
		{
			names[IdOf(now)] = old is null ? IdOf(now) : IdOf(old);
		}

		Separate(names, pairs.Where(static pair => pair.Old is null).Select(static pair => IdOf(pair.New)), used);
		return names;
	}

	private static void Separate(Dictionary<string, string> names, IEnumerable<string> added, HashSet<string> used)
	{
		foreach (var id in added.ToArray())
		{
			var isTaken = names.Any(other => !ProfileIds.Comparer.Equals(other.Key, id) && ProfileIds.Comparer.Equals(other.Value, id));
			if (isTaken)
			{
				names[id] = Free(Base(id), used);
			}
		}
	}

	private static string Free(string id, HashSet<string> used)
	{
		var free = id;
		for (var number = 2; !used.Add(free); number++)
		{
			free = string.Create(CultureInfo.InvariantCulture, $"{id}-{number}");
		}

		return free;
	}

	/// <summary>By the places that use them, and those that are left by content.</summary>
	private static Dictionary<string, string> Entries(SharedMap map, JsonObject old, JsonObject root, HashSet<string> used)
	{
		var (oldEntries, entries) = (Map(old[map.Name]), Map(root[map.Name]));
		var (oldUses, uses) = (Uses(map, old), Uses(map, root));
		var names = new Dictionary<string, string>(ProfileIds.Comparer);
		var taken = new HashSet<string>(ProfileIds.Comparer);

		// The most places in common first: one can be split into two.
		foreach (var (id, was, _) in
			from entry in entries.Keys
			from other in oldEntries.Keys
			let count = uses[entry].Intersect(oldUses[other]).Count()
			where count > 0
			orderby count descending, ProfileIds.Comparer.Equals(entry, other) descending
			select (entry, other, count))
		{
			Take(id, was);
		}

		foreach (var (id, entry) in entries)
		{
			var content = Content(entry, root);
			if (oldEntries.FirstOrDefault(other => !taken.Contains(other.Key) && Content(other.Value, old) == content).Key is { } was)
			{
				Take(id, was);
			}
		}

		string[] added = [..entries.Keys.Where(id => !names.ContainsKey(id))];
		foreach (var id in added)
		{
			names[id] = id;
		}

		// Also not the id of one that is gone.
		foreach (var id in added.Where(oldEntries.ContainsKey))
		{
			names[id] = Free(Base(id), used);
		}

		Separate(names, added, used);
		return names;

		void Take(string id, string was)
		{
			if (!names.ContainsKey(id) && taken.Add(was))
			{
				names.Add(id, was);
			}
		}
	}

	/// <summary>The places that name each entry: the route and the way to it.</summary>
	private static ILookup<string, string> Uses(SharedMap map, JsonObject root)
	{
		return AllItems(root).SelectMany(route => Find(route, IdOf(route)))
			.ToLookup(static use => use.Id, static use => use.Place, ProfileIds.Comparer);

		IEnumerable<(string Id, string Place)> Find(JsonNode? node, string place) => node switch
		{
			JsonObject item when map.Read(item) is { } id => [(id, place)],
			JsonObject item => item.SelectMany(entry => Find(entry.Value, $"{place}/{entry.Key}")),
			JsonArray items => items.SelectMany((item, index) => Find(item, $"{place}/{index.ToString(CultureInfo.InvariantCulture)}")),
			_ => [],
		};
	}

	/// <summary>Everything but the ids and names. A shared entry counts as what it is and not as what it is called.</summary>
	private static string Content(JsonObject item, JsonObject root)
	{
		var copy = item.DeepClone();
		var shared = _Maps.Select(map => (Map: map, Entries: Map(root[map.Name]))).ToArray();
		return Inline(copy, 0)?.ToJsonString() ?? string.Empty;

		JsonNode? Inline(JsonNode? node, int depth)
		{
			const int deepest = 32; // Of entries in each other. One that a file made by hand has in itself would never end.
			switch (node)
			{
				case JsonObject part:
					foreach (var (map, entries) in shared)
					{
						if (depth < deepest && map.Read(part) is { } id && entries.TryGetValue(id, out var entry))
						{
							// How it is read there belongs to the content too.
							part.Remove(map.Property);
							part["is"] = Inline(entry.DeepClone(), depth + 1);
							return part;
						}
					}

					foreach (var name in (string[])[Id, "name", "autoName", "replaces"])
					{
						part.Remove(name);
					}

					foreach (var (name, value) in part.ToArray())
					{
						part[name] = Inline(value?.DeepClone(), depth);
					}

					return part;
				case JsonArray items:
					return new JsonArray([..items.Select(value => Inline(value?.DeepClone(), depth))]);
				default:
					return node;
			}
		}
	}

	// All at once, because ids can change places.
	private static void RenameRoutes(JsonObject root, Dictionary<string, string> names)
	{
		foreach (var item in AllItems(root))
		{
			item[Id] = New(IdOf(item));
			if (item["replaces"] is JsonArray replaces)
			{
				item["replaces"] = new JsonArray([..replaces.Select(id => (JsonNode?)New(id!.GetValue<string>()))]);
			}

			foreach (var part in Items(item["zones"]).Concat(Items(item["rules"])))
			{
				part[Id] = New(IdOf(part));
			}
		}

		foreach (var block in Items(root["layers"]).SelectMany(static layer => Items(layer["blocks"])))
		{
			if (block["route"] is { } route)
			{
				block["route"] = New(route.GetValue<string>());
			}
		}

		foreach (var difference in Items((root["origin"] as JsonObject)?["differences"]))
		{
			if (difference["route"] is { } about)
			{
				difference["route"] = New(about.GetValue<string>());
			}
		}

		string New(string id) => names.GetValueOrDefault(id) ?? id;
	}

	private static void RenameEntries(JsonObject root, SharedMap map, Dictionary<string, string> names)
	{
		Walk(root);
		if (root[map.Name] is JsonObject entries)
		{
			root[map.Name] = new JsonObject(entries.Select(entry => KeyValuePair.Create(New(entry.Key), entry.Value?.DeepClone())));
		}

		string New(string id) => names.GetValueOrDefault(id) ?? id;

		void Walk(JsonNode? node)
		{
			switch (node)
			{
				case JsonObject item when map.Read(item) is { } id:
					item[map.Property] = New(id);
					break;
				case JsonObject item:
					foreach (var (_, value) in item)
					{
						Walk(value);
					}

					break;
				case JsonArray items:
					foreach (var value in items)
					{
						Walk(value);
					}

					break;
			}
		}
	}

	/// <summary>The id without the number that tells it from others for the same input and output.</summary>
	private static string Base(string id)
	{
		var end = id.LastIndexOf('-');

		// "r-12345" has no number, only a short hash.
		return end > 2 && end < id.Length - 1 && id.AsSpan(end + 1).IndexOfAnyExceptInRange('0', '9') < 0 ? id[..end] : id;
	}

	private static IEnumerable<string> Ids(JsonObject root) =>
	[
		..Items(root["layers"]).Concat(AllItems(root)).SelectMany(static item => (string[])[IdOf(item), ..Items(item["zones"]).Concat(Items(item["rules"])).Select(IdOf)]),
		..Map(root["curves"]).Keys, ..Map(root["computed"]).Keys,
	];

	private static string IdOf(JsonObject item) => item[Id]!.GetValue<string>();
	private static JsonObject[] Items(JsonNode? list) => list is JsonArray items ? [..items.OfType<JsonObject>()] : [];

	private static Dictionary<string, JsonObject> Map(JsonNode? map) => map is JsonObject items
		? items.Where(static item => item.Value is JsonObject).ToDictionary(static item => item.Key, static item => (JsonObject)item.Value!, ProfileIds.Comparer)
		: new(ProfileIds.Comparer);

	private static JsonObject Node(ProfileDocument document) => JsonNode.Parse(ProfileJson.Write(document))!.AsObject();
}
