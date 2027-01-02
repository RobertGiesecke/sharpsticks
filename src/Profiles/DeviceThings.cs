using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// A device in the pieces that a profile takes from the library or has itself, each of them whole: its name, the name
/// of each input, where each axis rests and how far it goes, each group, each picture with its zones, its identity on each system, and
/// each other entry of the page's data.
/// </summary>
/// <remarks>
/// A piece is named by where it is in the file: <c>name</c>, <c>axes.z.neutral</c>, <c>buttons.12</c>,
/// <c>hats.1.directions.up</c>, <c>groups.hat2</c>, <c>ui.pictures.p1</c>. The value is its JSON. That of an input's name is
/// the name alone.
/// </remarks>
internal sealed class DeviceThings
{
	public const string Name = "name";
	public const string Neutral = "neutral";
	public const string Ends = "ends";
	public const string PicturesPrefix = "ui.pictures.";

	/// <summary>
	/// The ids of all pictures in their order, where that isn't the library's order with the profile's own behind. In the
	/// profile it is an entry of the page's data.
	/// </summary>
	public const string PictureOrder = "ui." + PictureOrderKey;

	/// <summary>The same in the page's data of a device.</summary>
	public const string PictureOrderKey = "pictureOrder";

	private const string GroupsPrefix = "groups.";
	private const string IdentitiesPrefix = "identities.";
	private const string RemovedPicture = "removed";

	/// <summary>
	/// Stands for a removed piece while two states of a profile are compared. There null and a missing value are the same,
	/// and a value that somebody removed must not look as if nobody had touched it.
	/// </summary>
	public const string Mark = "\0removed";

	private readonly SortedDictionary<string, string> _Values = new(StringComparer.Ordinal);
	private readonly List<string> _Pictures = [];

	/// <summary>By path, as JSON.</summary>
	public IReadOnlyDictionary<string, string> Values => _Values;

	public static DeviceThings Of(DeviceDto device)
	{
		var things = new DeviceThings();
		var node = JsonSerializer.SerializeToNode(device, ProfileJsonContext.Default.DeviceDto)!.AsObject();
		foreach (var (path, value) in Pieces(node))
		{
			// The page's own data can have null, which means nothing here.
			if (value is null)
			{
				continue;
			}

			things._Values[path] = value.ToJsonString();
			if (path.StartsWith(PicturesPrefix, StringComparison.Ordinal))
			{
				things._Pictures.Add(path[PicturesPrefix.Length..]);
			}
		}

		return things;
	}

	/// <summary>
	/// Whether two values of a piece are the same, whatever the order of their properties in the file is. When a device
	/// was seen last doesn't count: it would make each profile's identity its own.
	/// </summary>
	public static bool IsSame(string path, string? one, string? other)
	{
		if (one == other)
		{
			return true;
		}

		if (one is null || other is null)
		{
			return false;
		}

		var (first, second) = (JsonNode.Parse(one), JsonNode.Parse(other));
		if (path.StartsWith(IdentitiesPrefix, StringComparison.Ordinal))
		{
			(first as JsonObject)?.Remove("lastSeen");
			(second as JsonObject)?.Remove("lastSeen");
		}

		return JsonNode.DeepEquals(first, second);
	}

	public string? Get(string path) => _Values.GetValueOrDefault(path);

	/// <summary>The pieces of which this device and another one have different values, each once.</summary>
	public IEnumerable<string> ChangedIn(DeviceThings other) =>
		_Values.Keys.Union(other._Values.Keys).Where(path => !IsSame(path, Get(path), other.Get(path))).Order(StringComparer.Ordinal);

	/// <summary>The ids of the pictures, as <see cref="PictureOrder"/> has them.</summary>
	public string Order => new JsonArray([.._Pictures.Select(static id => (JsonNode)JsonValue.Create(id))]).ToJsonString();

	public bool HasSameOrder(DeviceThings other) => _Pictures.SequenceEqual(other._Pictures);

	/// <summary>Whether the pictures that both have stand in the same order.</summary>
	public bool HasSameOrderOfCommon(DeviceThings other) =>
		_Pictures.Where(other._Pictures.Contains).SequenceEqual(other._Pictures.Where(_Pictures.Contains));

	/// <summary>Puts the pictures in the order of another device. Those that it doesn't have go to the end.</summary>
	public void SortLike(DeviceThings other) => Sort(other._Pictures);

	/// <summary>Takes away the groups that share an input with this one, which is about to be set: an input is in one group.</summary>
	public void MakeRoomFor(string path, string value)
	{
		if (!path.StartsWith(GroupsPrefix, StringComparison.Ordinal))
		{
			return;
		}

		var taken = InputsIn(Group(value)).ToHashSet();
		foreach (var other in _Values.Where(piece => piece.Key != path && piece.Key.StartsWith(GroupsPrefix, StringComparison.Ordinal) && InputsIn(Group(piece.Value)).Any(taken.Contains)).ToList())
		{
			_Values.Remove(other.Key);
		}

		static IEnumerable<DeviceGroupDto> Group(string json) =>
			JsonSerializer.Deserialize(json, ProfileJsonContext.Default.DeviceGroupDto) is { } group ? [group] : [];
	}

	/// <param name="value">Null takes it away.</param>
	public void Set(string path, string? value)
	{
		var picture = path.StartsWith(PicturesPrefix, StringComparison.Ordinal) ? path[PicturesPrefix.Length..] : null;
		if (value is null)
		{
			_Values.Remove(path);
			if (picture is not null)
			{
				_Pictures.Remove(picture);
			}
		}
		else
		{
			_Values[path] = value;
			if (picture is not null && !_Pictures.Contains(picture))
			{
				_Pictures.Add(picture);
			}
		}
	}

	// ---- The library and a profile ---------------------------------------------------------------

	/// <summary>What is in effect: the library's, without what the profile removed, and with what it has itself.</summary>
	/// <param name="own">The profile's entry, which only has what differs.</param>
	public static DeviceDto Merge(DeviceDto library, DeviceDto own)
	{
		var mine = Of(own);
		if (mine._Values.Count == 0 && own.Removed is null or { IsEmpty: true })
		{
			return library;
		}

		var result = Of(library);
		foreach (var path in own.Removed ?? [])
		{
			result.Set(path, null);
		}

		foreach (var path in HiddenGroups(library, own))
		{
			result.Set(path, null);
		}

		foreach (var (path, value) in mine._Values)
		{
			result.Set(path, value);
		}

		result.Sort();
		return result.ToDevice();
	}

	/// <summary>The entry of a profile with which <see cref="Merge"/> gives this device.</summary>
	/// <param name="own">
	/// The entry until now. What it has and nobody has changed stays in it, also where the library has the same by now: a
	/// later change of the library must not alter the profile. Null: only what differs.
	/// </param>
	/// <returns>Empty if nothing differs.</returns>
	public static DeviceDto Difference(DeviceDto library, DeviceDto whole, DeviceDto? own = null)
	{
		var (theirs, mine) = (Of(library), Of(whole));
		var (kept, before) = own is null ? (new(), new()) : (Of(own), Of(Merge(library, own)));
		var keptRemoved = own?.Removed ?? [];
		var result = new DeviceThings();
		var removed = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
		foreach (var path in mine.ChangedIn(theirs).Union(kept._Values.Keys.Union(keptRemoved).Where(path => path != PictureOrder && IsSame(path, before.Get(path), mine.Get(path)))))
		{
			if (mine.Get(path) is { } value)
			{
				result.Set(path, value);
			}
			else
			{
				removed.Add(path);
			}
		}

		var usual = theirs._Pictures.Where(mine._Pictures.Contains).Concat(mine._Pictures.Where(id => !theirs._Pictures.Contains(id)));
		if (!usual.SequenceEqual(mine._Pictures) || kept.Get(PictureOrder) is not null && before.HasSameOrder(mine))
		{
			result.Set(PictureOrder, mine.Order);
		}

		// In the order of the device, so that they are appended like that again.
		result._Pictures.Sort((one, other) => mine._Pictures.IndexOf(one).CompareTo(mine._Pictures.IndexOf(other)));
		var device = result.ToDevice();
		removed.ExceptWith(HiddenGroups(library, device).Except(keptRemoved).ToList());
		return device with { Removed = removed.Count == 0 ? null : removed.ToImmutable() };
	}

	/// <summary>
	/// The groups of the library that share an input with one of the profile's own. An input is in one group, so a group
	/// that came to the library later must not break a profile that has its own.
	/// </summary>
	public static IEnumerable<string> HiddenGroups(DeviceDto library, DeviceDto own)
	{
		var taken = InputsIn(own.Groups?.Values ?? []).ToHashSet();
		return taken.Count == 0 ? []
			: (library.Groups ?? ImmutableSortedDictionary<string, DeviceGroupDto>.Empty)
			.Where(group => InputsIn([group.Value]).Any(taken.Contains)).Select(static group => GroupsPrefix + group.Key);
	}

	/// <summary>The ids of the library's groups that one group of the profile hides. Not those that the profile has removed or replaced itself.</summary>
	/// <param name="path">The piece. Nothing for one that isn't a group.</param>
	public static IEnumerable<string> HiddenBy(DeviceDto library, DeviceDto own, string path)
	{
		if (!path.StartsWith(GroupsPrefix, StringComparison.Ordinal) || own.Groups is not { } groups || !groups.TryGetValue(path[GroupsPrefix.Length..], out var group))
		{
			return [];
		}

		return HiddenGroups(library, new() { Groups = groups.Clear().Add(path[GroupsPrefix.Length..], group) })
			.Where(hidden => own.Removed?.Contains(hidden) != true && !groups.ContainsKey(hidden[GroupsPrefix.Length..])).Select(static hidden => hidden[GroupsPrefix.Length..]);
	}

	private static IEnumerable<DeviceInput> InputsIn(IEnumerable<DeviceGroupDto> groups) =>
		groups.SelectMany(static group => group.Parts?.Values ?? []).SelectMany(static part => part.Inputs);

	/// <summary>Puts the pictures in the order that the profile has for them, and forgets that order: it is only for merging.</summary>
	public void Sort()
	{
		if (Get(PictureOrder) is not { } text)
		{
			return;
		}

		Set(PictureOrder, null);
		if (JsonNode.Parse(text) is not JsonArray list)
		{
			return;
		}

		Sort([..list.Select(static id => id is JsonValue value && value.TryGetValue<string>(out var known) ? known : string.Empty)]);
	}

	private void Sort(List<string> order)
	{
		var sorted = _Pictures.OrderBy(id => order.IndexOf(id) is >= 0 and var index ? index : int.MaxValue).ToList();
		_Pictures.Clear();
		_Pictures.AddRange(sorted);
	}

	// ---- To the file and back --------------------------------------------------------------------

	public static string Write(DeviceDto device) => JsonSerializer.Serialize(device, ProfileJsonContext.Default.DeviceDto);
	public static DeviceDto Read(string json) => JsonSerializer.Deserialize(json, ProfileJsonContext.Default.DeviceDto)!;

	public DeviceDto ToDevice()
	{
		var device = new JsonObject();
		foreach (var (path, value) in _Values)
		{
			if (!path.StartsWith(PicturesPrefix, StringComparison.Ordinal))
			{
				Put(device, path, JsonNode.Parse(value));
			}
		}

		foreach (var id in _Pictures)
		{
			Put(device, PicturesPrefix + id, JsonNode.Parse(_Values[PicturesPrefix + id]));
		}

		return device.Deserialize(ProfileJsonContext.Default.DeviceDto)!;
	}

	// The order of the properties of DeviceDto, so that a text with nulls is as the serializer would write it.
	private static readonly string[] _Properties = ["from", "ignored", "name", "identities", "axes", "buttons", "hats", "groups", "ui"];
	private static readonly string[] _ControlProperties = [Name, Neutral, Ends, "directions"];

	/// <summary>Puts a piece where it is in the file.</summary>
	/// <param name="value">Null writes null: the profile has removed it. A picture is in a list, so its place is marked.</param>
	private static void Put(JsonObject device, string path, JsonNode? value)
	{
		var (kind, key, part) = Split(path);
		if (part.Length == 0 && key.Length == 0)
		{
			Insert(device, kind, value, _Properties);
			return;
		}

		var map = Child(device, kind, _Properties);
		switch (kind)
		{
			case "axes":
				Insert(Child(map, key), part, value, _ControlProperties);
				break;
			case "buttons":
				Insert(map, key, value is null ? null : new JsonObject { [Name] = value });
				break;
			case "hats" when part == Name:
				Insert(Child(map, key), part, value, _ControlProperties);
				break;
			case "hats":
				Insert(Child(Child(map, key), "directions", _ControlProperties), part, value is null ? null : new JsonObject { [Name] = value });
				break;
			case "ui" when path.StartsWith(PicturesPrefix, StringComparison.Ordinal):
				if (map[DevicePictures.Key] is not JsonArray pictures)
				{
					map[DevicePictures.Key] = pictures = [];
				}

				pictures.Add(value ?? new JsonObject { ["id"] = path[PicturesPrefix.Length..], [RemovedPicture] = true });
				break;
			case "ui":
				map[key] = value;
				break;
			default:
				Insert(map, key, value);
				break;
		}
	}

	/// <summary><c>axes.z.neutral</c> is axes, z and neutral. The ids of groups and pictures can have dots.</summary>
	private static (string Kind, string Key, string Part) Split(string path)
	{
		var dot = path.IndexOf('.');
		if (dot < 0)
		{
			return (path, string.Empty, string.Empty);
		}

		var (kind, rest) = (path[..dot], path[(dot + 1)..]);
		switch (kind)
		{
			case "axes":
				var last = rest.LastIndexOf('.');
				return last < 0 ? (kind, rest, string.Empty) : (kind, rest[..last], rest[(last + 1)..]);
			case "hats":
				const string directions = ".directions.";
				var middle = rest.IndexOf(directions, StringComparison.Ordinal);
				return middle >= 0 ? (kind, rest[..middle], rest[(middle + directions.Length)..])
					: rest.EndsWith($".{Name}", StringComparison.Ordinal) ? (kind, rest[..^(Name.Length + 1)], Name)
					: (kind, rest, string.Empty);
			default:
				return (kind, rest, string.Empty);
		}
	}

	/// <summary>Whether a text names a piece, as a request has it.</summary>
	public static bool IsPath(string path)
	{
		var (kind, key, part) = Split(path);
		return kind switch
		{
			Name => key.Length == 0,
			"axes" => key.Length > 0 && part is Name or Neutral or Ends,
			"hats" => key.Length > 0 && part.Length > 0,
			"buttons" or "identities" or "groups" or "ui" => key.Length > 0,
			_ => false,
		};
	}

	/// <summary>Whether it is the name of an input.</summary>
	public static bool IsInputName(string path) => Split(path) switch
	{
		("buttons", _, _) or ("hats", _, _) => true,
		("axes", _, var part) => part == Name,
		_ => false,
	};

	/// <summary>The input that a piece is about: its name, or where it rests. Null for a hat as a whole and for everything else.</summary>
	public static DeviceInput? InputOf(string path) => Split(path) switch
	{
		("axes", var key, _) when ControlNames.TryParseAxis(key, out var axis) => DeviceInput.Of(axis),
		("buttons", var key, _) when int.TryParse(key, out var button) => DeviceInput.OfButton(button),
		("hats", var key, var part) when int.TryParse(key, out var hat) && HatDto.TryParseDirection(part, out var direction) => DeviceInput.OfHat(hat, direction),
		_ => null,
	};

	/// <summary>The number of the hat whose name as a whole this is. Null for everything else.</summary>
	public static int? HatOf(string path) => Split(path) is ("hats", var key, Name) && int.TryParse(key, out var hat) ? hat : null;

	/// <summary>Every piece of a device as it is in the file. One that is null, or marked as removed, has the value null.</summary>
	private static IEnumerable<(string Path, JsonNode? Value)> Pieces(JsonObject device)
	{
		foreach (var (property, value) in device)
		{
			switch (property)
			{
				case Name:
					yield return (Name, Marked(value));
					break;
				case "identities" or "groups" when value is JsonObject map:
					foreach (var (key, item) in map)
					{
						yield return ($"{property}.{key}", Marked(item));
					}

					break;
				case "buttons" when value is JsonObject map:
					foreach (var (key, item) in map)
					{
						if (Marked(item) is null || item is JsonObject named && named.ContainsKey(Name))
						{
							yield return ($"{property}.{key}", Marked(Marked(item) is JsonObject control ? control[Name] : null));
						}
					}

					break;
				case "axes" when value is JsonObject map:
					foreach (var (key, item) in map)
					{
						var axis = ControlNames.TryParseAxis(key, out var known) ? JsonNamingPolicy.CamelCase.ConvertName(known.ToStringFast()) : key;
						if (Marked(item) is not JsonObject control)
						{
							yield return ($"{property}.{axis}.{Name}", null);
							yield return ($"{property}.{axis}.{Neutral}", null);
							continue;
						}

						foreach (var (part, setting) in control)
						{
							if (part is Name or Neutral or Ends)
							{
								yield return ($"{property}.{axis}.{part}", Marked(setting));
							}
						}
					}

					break;
				case "hats" when value is JsonObject map:
					foreach (var (key, item) in map)
					{
						if (item is not JsonObject hat)
						{
							continue;
						}

						if (hat.TryGetPropertyValue(Name, out var name))
						{
							yield return ($"{property}.{key}.{Name}", Marked(name));
						}

						foreach (var (direction, named) in hat["directions"] as JsonObject ?? [])
						{
							if (Marked(named) is null || named is JsonObject control && control.ContainsKey(Name))
							{
								yield return ($"{property}.{key}.directions.{direction}", Marked(Marked(named) is JsonObject inner ? inner[Name] : null));
							}
						}
					}

					break;
				case "ui" when value is JsonObject map:
					foreach (var (key, item) in map)
					{
						if (key == DevicePictures.Key && PicturesIn(item) is { } pictures)
						{
							foreach (var (id, picture) in pictures)
							{
								yield return (PicturesPrefix + id, picture.ContainsKey(RemovedPicture) ? null : picture);
							}
						}
						else
						{
							yield return ($"{property}.{key}", Marked(item));
						}
					}

					break;
			}
		}

		static JsonNode? Marked(JsonNode? value) => IsMark(value) ? null : value;
	}

	private static bool IsMark(JsonNode? value) => value is null || value is JsonValue text && text.TryGetValue<string>(out var known) && known == Mark;

	/// <returns>Null if it isn't a list of pictures that can be told apart. Then it is one piece.</returns>
	private static List<(string Id, JsonObject Picture)>? PicturesIn(JsonNode? node)
	{
		if (node is not JsonArray list)
		{
			return null;
		}

		var result = new List<(string Id, JsonObject Picture)>();
		foreach (var item in list)
		{
			// The number is what DevicePictures.Read gives one without an id.
			if (item is not JsonObject picture)
			{
				return null;
			}

			var id = picture["id"] is JsonValue value && value.TryGetValue<string>(out var known) && known.Length > 0 ? known : $"p{result.Count + 1}";
			if (result.Exists(other => other.Id == id))
			{
				return null;
			}

			result.Add((id, picture));
		}

		return result;
	}

	private static JsonObject Child(JsonObject parent, string key, string[]? order = null)
	{
		if (parent[key] is JsonObject child)
		{
			return child;
		}

		child = [];
		Insert(parent, key, child, order);
		return child;
	}

	private static void Insert(JsonObject parent, string key, JsonNode? value, string[]? order = null)
	{
		if (parent.ContainsKey(key))
		{
			parent[key] = value;
			return;
		}

		// As the maps of the documents are sorted.
		var index = 0;
		while (index < parent.Count && (order is null
			       ? Comparer<string>.Default.Compare(parent.GetAt(index).Key, key)
			       : Array.IndexOf(order, parent.GetAt(index).Key).CompareTo(Array.IndexOf(order, key))) < 0)
		{
			index++;
		}

		parent.Insert(index, key, value);
	}

	// ---- What a profile has removed, which the DTOs have beside them -----------------------------

	/// <summary>Takes the marks of removed pieces out of a profile's text, because the DTOs have no null.</summary>
	/// <param name="profile">The profile. It is changed.</param>
	/// <returns>By device. Null if the profile has no devices beside a library.</returns>
	public static Dictionary<string, ImmutableSortedSet<string>>? TakeRemoved(JsonObject profile)
	{
		if (profile["deviceFile"] is not JsonValue || profile["devices"] is not JsonObject devices)
		{
			return null;
		}

		var result = new Dictionary<string, ImmutableSortedSet<string>>();
		foreach (var (alias, value) in devices.ToList())
		{
			if (value is JsonObject device && Pieces(device).Where(static piece => piece.Value is null).Select(static piece => piece.Path).ToImmutableSortedSet(StringComparer.Ordinal)
			         is { IsEmpty: false } removed)
			{
				result[alias] = removed;
				Strip(device, 0);
			}
		}

		return result;
	}

	/// <summary>Removes the marks where a piece can be, and what is empty then. One that is deeper stays, and is refused as any other null.</summary>
	private static void Strip(JsonObject node, int depth, string parent = "")
	{
		foreach (var (key, value) in node.ToList())
		{
			var isMark = IsMark(value);
			switch (depth, parent, key)
			{
				case (0, _, Name) when isMark:
				case (1, "identities" or "groups" or "axes" or "buttons" or "ui", _) when isMark:
				case (2, "axes" or "buttons" or "hats", Name) or (2, "axes", Neutral) when isMark:
				case (3, "directions", _) when isMark:
				case (4, "directions", Name) when isMark:
					node.Remove(key);
					continue;
				case (1, "ui", DevicePictures.Key) when value is JsonArray list:
					foreach (var picture in list.Where(static item => item is JsonObject marked && marked.ContainsKey(RemovedPicture)).ToList())
					{
						list.Remove(picture);
					}

					if (list.Count == 0)
					{
						node.Remove(key);
					}

					continue;
			}

			if (value is JsonObject child && (depth, parent, key) is (0, _, "identities" or "groups" or "axes" or "buttons" or "hats" or "ui")
				    or (1, "axes" or "buttons" or "hats", _) or (2, "hats", "directions") or (3, "directions", _))
			{
				var count = child.Count;
				Strip(child, depth + 1, depth == 0 || key == "directions" ? key : parent);
				if (count > 0 && child.Count == 0)
				{
					node.Remove(key);
				}
			}
		}
	}

	/// <summary>Gives the devices of a profile what <see cref="TakeRemoved"/> has taken out of its text.</summary>
	public static ProfileDocument WithRemoved(ProfileDocument document, Dictionary<string, ImmutableSortedSet<string>> removed)
	{
		if (removed.Count == 0)
		{
			return document;
		}

		var devices = (document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty).ToBuilder();
		foreach (var (alias, paths) in removed)
		{
			devices[alias] = devices[alias] with { Removed = paths };
		}

		return document with { Devices = devices.ToImmutable() };
	}

	/// <summary>The other way round.</summary>
	/// <param name="profile">The profile as the serializer has written it.</param>
	/// <param name="mark">Null for null.</param>
	public static void PutRemoved(JsonObject profile, ImmutableSortedDictionary<string, DeviceDto> devices, JsonNode? mark)
	{
		var map = profile["devices"]!.AsObject();
		foreach (var (alias, device) in devices)
		{
			foreach (var path in device.Removed ?? [])
			{
				var isPicture = path.StartsWith(PicturesPrefix, StringComparison.Ordinal);
				Put(map[alias]!.AsObject(), path, isPicture ? null : mark?.DeepClone());
			}
		}
	}

	public static bool HasRemoved(ProfileDocument document) =>
		document.DeviceFile is not null && document.Devices?.Values.Any(static device => device.Removed is { IsEmpty: false }) == true;
}
