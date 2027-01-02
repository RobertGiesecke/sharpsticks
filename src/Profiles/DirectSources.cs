using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// What an extension offers and a condition reads itself, without a state in between: <c>{ "kind": "extension", "type": …, "package": …, "settings": … }</c>
/// at its place. Only the file has it like that. In memory each is an entry of <see cref="ProfileDocument.Computed"/> with an id that
/// follows from what it is, so several parts that read the same read it once. Such a profile has the version <see cref="ProfileDocument.DirectSourceFormatVersion"/>.
/// </summary>
public static class DirectSources
{
	internal const string Kind = "extension";

	// No id of a file can have a colon, see ProfileValidator.CheckIds.
	private const string Prefix = "direct:";

	// As deep as the serializer reads.
	private const int MostDeep = 64;

	private const string Computed = "computed";
	private const string Source = "source";
	private const string Type = "type";
	private const string Package = "package";
	private const string Settings = "settings";

	/// <summary>Whether an entry of <see cref="ProfileDocument.Computed"/> is one of these. Nobody has added it to the profile, so no list has it.</summary>
	public static bool IsDirect([NotNullWhen(true)] string? id) => id?.StartsWith(Prefix, StringComparison.Ordinal) == true;

	internal static bool IsIn(ProfileDocument document) => document.Computed?.Keys.Any(static id => IsDirect(id)) == true;

	/// <summary>What the entry is called where only the profile is known.</summary>
	internal static string NameOf(string id, ComputedSourceDto source) => !string.IsNullOrWhiteSpace(source.Name) ? source.Name : IsDirect(id) ? source.Type : id;

	/// <summary>The id that something with these settings has in every profile.</summary>
	/// <param name="type">The type.</param>
	/// <param name="package">Null for own code of the profile.</param>
	/// <param name="settings">In any order.</param>
	public static string IdOf(string type, string? package, JsonObject settings)
	{
		var text = new StringBuilder(type).Append('|').Append(package is null ? null : ProfileIds.Normalize(package)).Append('|');
		Write(settings);
		return Prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())).AsSpan(0, 8));

		// The order of settings says nothing.
		void Write(JsonNode? node)
		{
			switch (node)
			{
				case JsonObject part:
					text.Append('{');
					foreach (var (name, value) in part.OrderBy(static entry => entry.Key, StringComparer.Ordinal))
					{
						text.Append(name).Append(':');
						Write(value);
						text.Append(',');
					}

					text.Append('}');
					break;
				case JsonArray list:
					text.Append('[');
					foreach (var value in list)
					{
						Write(value);
						text.Append(',');
					}

					text.Append(']');
					break;
				default:
					text.Append(node?.ToJsonString() ?? "null");
					break;
			}
		}
	}

	/// <summary>Makes it known to the profile. Whatever uses its id then reads it directly.</summary>
	public static (ProfileDocument Document, string Id) Add(ProfileDocument document, string type, string? package, JsonObject settings)
	{
		var id = IdOf(type, package, settings);
		var computed = document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty;
		return (computed.ContainsKey(id) ? document : document with { Computed = computed.Add(id, new() { Type = type, Package = package, Settings = settings.DeepClone().AsObject() }) }, id);
	}

	/// <summary>Forgets those that nothing reads anymore. The file never has them.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="draft">An expression that isn't in the profile yet. What it reads stays.</param>
	public static ProfileDocument Tidy(ProfileDocument document, ButtonSourceDto? draft = null)
	{
		if (!IsIn(document))
		{
			return document;
		}

		var own = document.Computed!.RemoveRange(document.Computed.Keys.Where(static id => IsDirect(id)));
		var texts = new Queue<string>([JsonSerializer.Serialize(document with { Computed = own, Devices = null, Outputs = null, Ui = null, Followed = null }, ProfileJsonContext.Default.ProfileDocument), ..draft is null ? [] : new[] { JsonSerializer.Serialize(draft, ProfileJsonContext.Default.ButtonSourceDto) }]);
		var kept = own.ToBuilder();
		// One of them can read another one.
		while (texts.TryDequeue(out var text))
		{
			foreach (var (id, source) in document.Computed.Where(entry => !kept.ContainsKey(entry.Key) && text.Contains($"\"{entry.Key}\"", StringComparison.Ordinal)).ToList())
			{
				kept.Add(id, source);
				texts.Enqueue(source.Settings.ToJsonString());
			}
		}

		return kept.Count == document.Computed.Count ? document : document with { Computed = kept.Count == 0 ? null : kept.ToImmutable() };
	}

	/// <summary>
	/// What an extension offers, if these settings are just one of those: without anything that somebody has set up. A device is no such
	/// setting, as the entries are there for each that will do. Null if they are something else.
	/// </summary>
	public static CustomEntry? EntryOf(CustomSchema? schema, JsonObject settings)
	{
		if (schema is null)
		{
			return null;
		}

		var devices = schema.Properties.OrEmpty().Where(static setting => setting is { Value: CustomValueKinds.InputDevice, List: false }).Select(static setting => setting.Name).ToHashSet();
		// One that lacks a device or something else that it needs isn't ready to be read.
		return OfferedEntries.IsReadable(schema, new() { Name = string.Empty, Values = settings }) ? OfferedEntries.Of(schema, DeviceIn(schema, settings)).FirstOrDefault(IsSame) : null;

		bool IsSame(CustomEntry entry) => settings.All(setting => entry.Values.ContainsKey(setting.Key) || devices.Contains(setting.Key))
			&& entry.Values.All(setting => settings.ContainsKey(setting.Key) && JsonNode.DeepEquals(setting.Value, settings[setting.Key]));
	}

	private static string? DeviceIn(CustomSchema schema, JsonObject settings) => OfferedEntries.DeviceOf(schema) is { } setting ? settings[setting.Name]?.ToString() : null;

	/// <summary>
	/// Puts an input of the profile into every condition that uses it, and removes it. Conditions are those of modes and rules, and
	/// expressions, wherever they are. A rule can also follow it, and it can have zones.
	/// </summary>
	/// <returns>Null if something else needs it, such as a route.</returns>
	public static ProfileDocument? Instead(ProfileDocument document, string id)
	{
		if (IsDirect(id) || document.Computed?.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, id)) is not { Key: { } key, Value: { Inverted: not true } source } || BuiltInSources.Find(source.Type, source.Package) is not null)
		{
			return null;
		}

		var (known, direct) = Add(document with { Computed = document.Computed!.Remove(key) }, source.Type, source.Package, source.Settings);
		var bare = known with { Devices = null, Outputs = null, Ui = null, Followed = null };
		var root = JsonSerializer.SerializeToNode(bare, ProfileJsonContext.Default.ProfileDocument)!.AsObject();
		foreach (var control in Items(root["layerControls"]))
		{
			Put(control[Source]);
		}

		foreach (var rule in Items(root["valueOutputs"]).SelectMany(static output => Items(output["rules"])))
		{
			Put(rule["when"]);
			Put(rule["along"]);
		}

		foreach (var (_, state) in root[Computed]!.AsObject())
		{
			if (state is JsonObject item && Text(item, Type) is BuiltInSources.Expression or BuiltInSources.ValueZone or BuiltInSources.ValueAxis or BuiltInSources.CenteredValueAxis && !item.ContainsKey(Package))
			{
				Put(item[Settings]);
			}
		}

		Put(root["pausedWhile"]);
		if (Count(root, key) > 0)
		{
			return null;
		}

		var changed = root.Deserialize(ProfileJsonContext.Default.ProfileDocument)!;
		return Tidy(known with { Computed = changed.Computed, LayerControls = changed.LayerControls, ValueOutputs = changed.ValueOutputs, PausedWhile = changed.PausedWhile });

		static IEnumerable<JsonObject> Items(JsonNode? list) => (list as JsonArray)?.OfType<JsonObject>() ?? [];

		void Put(JsonNode? node)
		{
			if (Reads(node, key))
			{
				node![Source] = direct;
			}

			foreach (var part in PartsOf(node))
			{
				Put(part);
			}
		}
	}

	/// <summary>In how many places something reads it.</summary>
	internal static int Uses(ProfileDocument document, string id) =>
		Count(JsonSerializer.SerializeToNode(document with { Devices = null, Outputs = null, Ui = null, Followed = null }, ProfileJsonContext.Default.ProfileDocument), id);

	private static int Count(JsonNode? node, string id) => (Reads(node, id) ? 1 : 0) + PartsOf(node).Sum(part => Count(part, id));

	private static bool Reads(JsonNode? node, string id) =>
		node is JsonObject item && Text(item, ProfileJson.Discriminator) == ComputedSourceDto.Kind && ProfileIds.Comparer.Equals(Text(item, Source), id);

	// ---- The file ----------------------------------------------------------------------------------

	/// <summary>Makes entries of what the file has at its place. Something that isn't complete stays, and reading it says what is wrong.</summary>
	/// <returns>False if there was nothing to do.</returns>
	internal static bool Lift(JsonObject root)
	{
		if (root[Computed] is not (null or JsonObject))
		{
			return false;
		}

		var found = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
		foreach (var (name, part) in root)
		{
			if (!IsOfOthers(name))
			{
				Lift(part, found);
			}
		}

		if (found.Count == 0)
		{
			return false;
		}

		if (root[Computed] is not JsonObject computed)
		{
			root[Computed] = computed = [];
		}

		foreach (var (id, source) in found)
		{
			computed.TryAdd(id, source);
		}

		return true;
	}

	/// <summary>One part of a file by itself, such as a value in a list of changes. What it reads has to be in the profile that it is shown with.</summary>
	public static string Lift(string json)
	{
		if (!json.Contains($"\"{Kind}\"", StringComparison.Ordinal) || JsonNode.Parse(json) is not { } part)
		{
			return json;
		}

		Lift(part, new(StringComparer.Ordinal));
		return part.ToJsonString();
	}

	/// <summary>Whether a part of a file is one of these.</summary>
	internal static bool IsOne(JsonObject part) => Text(part, ProfileJson.Discriminator) == Kind;

	// What only the editor knows, and what has no inputs.
	private static bool IsOfOthers(string name) => name is "ui" or "devices" or "outputs" or "packages" or "origin" or "activation" or "companions" or "defaults" or "namedSettings";

	private static void Lift(JsonNode? node, SortedDictionary<string, JsonObject> found)
	{
		foreach (var part in PartsOf(node))
		{
			Lift(part, found);
		}

		if (node is not JsonObject item || Text(item, ProfileJson.Discriminator) != Kind || Text(item, Type) is not { } type || item[Settings] is not JsonObject settings)
		{
			return;
		}

		var package = Text(item, Package);
		if (item.ContainsKey(Package) != package is not null || BuiltInSources.Find(type, package) is not null)
		{
			return;
		}

		var id = IdOf(type, package, settings);
		item.Remove(Type);
		item.Remove(Package);
		item.Remove(Settings);
		item[ProfileJson.Discriminator] = ComputedSourceDto.Kind;
		item[Source] = id;
		found.TryAdd(id, package is null ? new() { [Type] = type, [Settings] = settings } : new() { [Type] = type, [Package] = package, [Settings] = settings });
	}

	/// <summary>The opposite: puts each of them where it is used.</summary>
	/// <returns>Whether there was one that something uses.</returns>
	internal static bool Lower(JsonObject root)
	{
		if (root[Computed] is not JsonObject computed)
		{
			return false;
		}

		var direct = new Dictionary<string, JsonObject>(ProfileIds.Comparer);
		foreach (var (id, source) in computed.ToList())
		{
			if (IsDirect(id))
			{
				direct.Add(id, source!.AsObject());
				computed.Remove(id);
			}
		}

		if (direct.Count == 0)
		{
			return false;
		}

		if (computed.Count == 0)
		{
			root.Remove(Computed);
		}

		var hasAny = false;
		foreach (var (name, part) in root)
		{
			if (!IsOfOthers(name))
			{
				hasAny |= Lower(part, direct, 0);
			}
		}

		return hasAny;
	}

	/// <param name="depth">Nothing that was read can be this deep. Only a file that somebody has changed by hand could have one in itself.</param>
	private static bool Lower(JsonNode? node, Dictionary<string, JsonObject> direct, int depth)
	{
		if (depth > MostDeep)
		{
			return false;
		}

		var hasAny = false;
		if (node is JsonObject item && Text(item, ProfileJson.Discriminator) == ComputedSourceDto.Kind && Text(item, Source) is { } id && direct.TryGetValue(id, out var source))
		{
			// The settings first, as the rest of the item is about how it is read.
			KeyValuePair<string, JsonNode?>[] rest = [..item.Where(static entry => entry.Key is not (ProfileJson.Discriminator or Source))];
			item.Clear();
			item[ProfileJson.Discriminator] = Kind;
			foreach (var (name, value) in source)
			{
				item[name] = value?.DeepClone();
			}

			foreach (var (name, value) in rest)
			{
				item[name] = value;
			}

			hasAny = true;
		}

		foreach (var part in PartsOf(node))
		{
			hasAny |= Lower(part, direct, depth + 1);
		}

		return hasAny;
	}

	private static IEnumerable<JsonNode?> PartsOf(JsonNode? node) => node switch
	{
		JsonObject item => item.Select(static entry => entry.Value).ToList(),
		JsonArray list => list,
		_ => [],
	};

	private static string? Text(JsonObject item, string name) => item[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
