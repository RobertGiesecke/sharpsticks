using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>A setting that a profile can have, with one profile for every value that it is tried with.</summary>
/// <param name="Type">The type that has it.</param>
/// <param name="Property">Its name in the file.</param>
/// <param name="Where">The path of the setting, with the kinds of what it is in: "routes/axis/modifier/curve/exponent".</param>
/// <param name="States">The first one is without the setting, if it can be left out.</param>
public sealed record ProfileSetting(Type Type, string Property, string Where, ImmutableArray<ProfileDocument> States)
{
	/// <summary>"CurveDto.exponent".</summary>
	public string Name => $"{Type.Name}.{Property}";

	public override string ToString() => Where;
}

/// <summary>
/// All settings that the format of a profile has, from the metadata that reads and writes it. A new one is here by itself.
/// </summary>
internal static class ProfileSettings
{
	private const string Start = """
		{
			"formatVersion": 3, "id": "settings", "name": "Settings",
			"devices": {
				"left": { "name": "Left stick", "axes": { "x": { "name": "Lever", "neutral": { "kind": "min" } } } },
				"right": { "name": "Right stick", "axes": { "x": { "name": "Pedal", "neutral": { "kind": "min" } } } }
			},
			"outputs": { "vjoy": { "deviceId": 1, "name": "First output" }, "second": { "deviceId": 2, "name": "Second output" } },
			"curves": { "soft": { "kind": "curve", "name": "Soft", "exponent": 3 }, "hard": { "kind": "curve", "name": "Hard", "exponent": 0.5 } },
			"computed": {
				"one": { "type": "program", "name": "One state", "settings": { "program": "one.exe", "when": "running" } },
				"two": { "type": "program", "name": "Other state", "settings": { "program": "two.exe", "when": "running" } }
			},
			"routes": [
				{ "kind": "button", "id": "one", "layer": "cruise", "source": { "kind": "key", "key": "F1" }, "target": { "kind": "key", "key": "F2" } },
				{ "kind": "button", "id": "two", "layer": "cruise", "source": { "kind": "key", "key": "F3" }, "target": { "kind": "key", "key": "F4" } }
			],
			"namedSettings": { "quick": { "type": "tapTimes", "name": "Quick" }, "slow": { "type": "tapTimes", "name": "Slow" } },
			"layers": [ { "id": "main" }, { "id": "landing", "name": "Landing" }, { "id": "cruise", "name": "Cruise" } ]
		}
		""";

	/// <summary>What the names in the file stand for, so that they lead to something.</summary>
	private static readonly Dictionary<string, (string One, string Other)> Names = new()
	{
		["device"] = ("left", "right"), ["output"] = ("vjoy", "second"), ["curve"] = ("soft", "hard"), ["layer"] = ("main", "landing"), ["base"] = ("landing", "cruise"), ["layers"] = ("main", "landing"), ["source"] = ("one", "two"), ["state"] = ("one", "two"), ["replaces"] = ("one", "two"), ["route"] = ("one", "two"), ["settings"] = ("quick", "slow"), ["named"] = ("quick", "slow"),
	};

	/// <summary>What only counts together with another setting, and that one.</summary>
	private static readonly Dictionary<string, (string Name, JsonNode Value)> Needs = new()
	{
		["NeutralDto.value"] = ("kind", "value"), ["PausedAxisDto.value"] = ("output", "value"), ["BlockDto.value"] = ("output", "value"), ["GroupPartDto.hat"] = ("direction", "up"), ["GroupPartDto.direction"] = ("hat", 1), ["ZoneDto.pulseMs"] = ("mode", "pulse"),
		// Of one part, all and any are the same.
		["GroupSourceDto.of"] = ("parts", new JsonArray(new JsonObject { ["kind"] = "key", ["key"] = "F5" }, new JsonObject { ["kind"] = "key", ["key"] = "F6" })),
		["BlendedCurveDto.offsetFadeStart"] = ("stateful", true), ["BlendedCurveDto.offsetFadeEnd"] = ("stateful", true), ["BlendedCurveDto.restThreshold"] = ("stateful", true), ["BlendedCurveDto.offsetDecayMs"] = ("stateful", true),
	};

	/// <summary>The levers of a blend or of a fine axis, which other modifiers can't be.</summary>
	private static ImmutableArray<JsonNode> Levers =>
	[
		.. new[] { "left", "right" }.Select(static device => new JsonArray(new JsonObject { ["kind"] = "axisValue", ["source"] = new JsonObject { ["kind"] = "axis", ["device"] = device, ["axis"] = "x" } })),
	];

	private static JsonTypeInfo Info(Type type) => ProfileJsonContext.Default.Options.GetTypeInfo(type);

	public static IReadOnlyList<ProfileSetting> All { get; } = Find();

	/// <summary>A type with settings, and where it was found.</summary>
	/// <param name="Put">Makes a profile of an item of the type.</param>
	private sealed record Holder(JsonTypeInfo Type, string Where, string Kind, Func<JsonObject, JsonObject> Put);

	/// <summary>
	/// What can be in several properties is looked at in each of them, at the first place that has the property. All the
	/// ways how modifiers can be in each other would be endless.
	/// </summary>
	private static List<ProfileSetting> Find()
	{
		var found = new List<ProfileSetting>();
		var seen = new HashSet<(Type Of, string Property, Type Inner)>();
		var open = new Queue<Holder>([new(Info(typeof(ProfileDocument)), string.Empty, string.Empty, static item => item)]);
		while (open.TryDequeue(out var holder))
		{
			var type = holder.Type;
			// The name of a route is only read from old files.
			foreach (var property in type.Properties.Where(static property => property.Get is not null && property.PropertyType != typeof(JsonElement?)))
			{
				var where = holder.Where.Length == 0 ? property.Name : $"{holder.Where}/{property.Name}";
				var states = Values(property).Select(value => With(property.Name, value)).ToImmutableArray();
				found.Add(new(type.Type, property.Name, where, property.IsRequired ? states : [With(property.Name, null), ..states]));

				// The same buttons and expressions are in routes, where the comparison has words for them.
				if (where == "pausedWhile")
				{
					continue;
				}

				foreach (var (inner, kind, wrap) in Inside(Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType, property.Name))
				{
					if (seen.Add((type.Type, property.Name, inner.Type)))
					{
						open.Enqueue(new(inner, kind.Length == 0 ? where : $"{where}/{kind}", kind, item => holder.Put(Item(type, holder.Kind, property.Name, wrap(item)))));
					}
				}
			}

			ProfileDocument With(string name, JsonNode? value)
			{
				var item = Item(type, holder.Kind, name, value);
				if (Needs.TryGetValue($"{type.Type.Name}.{name}", out var other))
				{
					item[other.Name] = other.Value.DeepClone();
				}

				return Read(holder.Put(item));
			}
		}

		return found;
	}

	/// <summary>The profile that everything is in, with what the settings lead to.</summary>
	private static ProfileDocument Read(JsonObject profile)
	{
		var root = JsonNode.Parse(Start)!.AsObject();
		foreach (var (name, value) in profile)
		{
			if (name is "formatVersion" or "id")
			{
				continue;
			}

			switch (root[name], value)
			{
				case (JsonObject known, JsonObject more):
					foreach (var (key, item) in more)
					{
						known[key] = item?.DeepClone();
					}

					break;
				case (JsonArray known, JsonArray more):
					foreach (var item in more)
					{
						known.Add(item?.DeepClone());
					}

					break;
				default:
					root[name] = value?.DeepClone();
					break;
			}
		}

		return ProfileJson.Parse(root.ToJsonString());
	}

	/// <summary>The types with settings of their own in the value of a property, each with what puts an item of it there.</summary>
	private static IEnumerable<(JsonTypeInfo Type, string Kind, Func<JsonObject, JsonNode> Wrap)> Inside(Type type, string name)
	{
		var info = Info(type);
		switch (info.Kind)
		{
			case JsonTypeInfoKind.Enumerable when type != typeof(JsonArray):
				return Inside(info.ElementType!, name).Select(static inner => (inner.Type, inner.Kind, (Func<JsonObject, JsonNode>)(item => new JsonArray(inner.Wrap(item)))));
			case JsonTypeInfoKind.Dictionary when type != typeof(JsonObject):
				return Inside(info.ElementType!, name).Select(inner => (inner.Type, inner.Kind, (Func<JsonObject, JsonNode>)(item => new JsonObject { [KeyOf(name)] = inner.Wrap(item) })));
			case JsonTypeInfoKind.Object when info.PolymorphismOptions is { } several:
				return several.DerivedTypes.Select(static derived => (Info(derived.DerivedType), (string)derived.TypeDiscriminator!, (Func<JsonObject, JsonNode>)(static item => item)));
			case JsonTypeInfoKind.Object when type.Assembly == typeof(ProfileDocument).Assembly:
				return [(info, string.Empty, static item => item)];
			default:
				return [];
		}
	}

	private static string KeyOf(string map) => map switch
	{
		"axes" or "axisNames" or "whilePaused" or "atStart" => "x",
		"buttons" or "buttonNames" => "3",
		"hats" or "hatNames" => "1",
		"directions" or "parts" => "up",
		_ => "extra",
	};

	/// <summary>An item with only what it has to have, and with one property set or without it.</summary>
	private static JsonObject Item(JsonTypeInfo type, string kind, string? name = null, JsonNode? value = null)
	{
		var item = new JsonObject();
		if (kind.Length > 0)
		{
			item[ProfileJson.Discriminator] = kind;
		}

		foreach (var property in type.Properties.Where(static property => property.IsRequired))
		{
			item[property.Name] = Values(property)[0];
		}

		if (value is not null)
		{
			item[name!] = value;
		}

		return item;
	}

	private static ImmutableArray<JsonNode> Values(JsonPropertyInfo property) => Values(property.PropertyType, property.Name);

	/// <summary>Two values, or all choices.</summary>
	private static ImmutableArray<JsonNode> Values(Type type, string name)
	{
		type = Nullable.GetUnderlyingType(type) ?? type;
		if (name is "factors" or "switchAxes" && type == typeof(ImmutableArray<ModifierDto>))
		{
			return Levers;
		}

		if (name == "startsIn")
		{
			return [new JsonObject { ["layer"] = "landing" }, new JsonObject { ["lastUsed"] = true }];
		}

		if (type.IsEnum)
		{
			return [..Enum.GetValuesAsUnderlyingType(type).Cast<object>().Take(12).Select(value => JsonSerializer.SerializeToNode(Enum.ToObject(type, value), Info(type))!)];
		}

		if (type == typeof(string))
		{
			var (one, other) = Names.GetValueOrDefault(name, ($"One {name}", $"Other {name}"));
			return name == "id" ? ["extra"] : [one, other];
		}

		if (type == typeof(Key))
		{
			return ["F9", "F10"];
		}

		if (type == typeof(MouseButton))
		{
			return ["left", "right"];
		}

		if (type == typeof(bool))
		{
			return [true, false];
		}

		if (type == typeof(double))
		{
			return [0.25, 0.75];
		}

		if (type == typeof(int) || type == typeof(uint))
		{
			return [3, 4];
		}

		if (type == typeof(Guid))
		{
			return ["11111111-0000-0000-0000-000000000000", "22222222-0000-0000-0000-000000000000"];
		}

		if (type == typeof(DateTimeOffset))
		{
			return ["2026-01-02T03:04:05+00:00", "2026-02-03T04:05:06+00:00"];
		}

		if (type == typeof(JsonObject))
		{
			return [new JsonObject { ["custom"] = 1 }, new JsonObject { ["custom"] = 2 }];
		}

		if (type == typeof(JsonNode))
		{
			return [1, 2];
		}

		var info = Info(type);
		return info.Kind switch
		{
			JsonTypeInfoKind.Enumerable => [..Values(info.ElementType!, name).Select(static value => new JsonArray(value))],
			JsonTypeInfoKind.Dictionary => [..Values(info.ElementType!, name).Select(value => new JsonObject { [KeyOf(name)] = value })],
			_ when info.PolymorphismOptions is { } several => [..several.DerivedTypes.Take(2).Select(static derived => Item(Info(derived.DerivedType), (string)derived.TypeDiscriminator!))],
			// One that says nothing is the same as none.
			_ when info.Properties.Any(static property => property.IsRequired) => [Item(info, string.Empty)],
			_ => [Item(info, string.Empty), Item(info, string.Empty, info.Properties[0].Name, Values(info.Properties[0])[0])],
		};
	}
}
