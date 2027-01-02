using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>
/// Makes up a profile without errors. The parts come from the types of the format, so a new kind or setting is in it
/// without a change here. A part that would be an error is made up again.
/// </summary>
/// <param name="seed">What it is made from.</param>
internal sealed class RandomDocument(int seed)
{
	private const int DeepestLevel = 3;

	/// <summary>Nothing in a class that is only there for the text of its settings can run.</summary>
	private static readonly ImmutableArray<CustomSchema> _Custom =
	[
		..CustomTypes.All.Select(static kind => kind.Schema)
			.Where(static schema => schema.Type.StartsWith("globals.") || schema.Type is "test.burst" or "test.buttonAxis" or "test.bothHeld" or "test.distance" or "test.measured"),
	];

	private static readonly double[] _Numbers = [0, 0.05, 0.25, 0.5, 0.75, 1, -0.5, -1, 1.5, 3, 20, 400];

	private readonly Random _Random = new(seed);
	private readonly HashSet<string> _Kinds = [];
	private readonly List<string> _Layers = ["main"];
	private readonly List<string> _Curves = [];
	private readonly List<string> _Computed = ["height"];
	private readonly List<string> _Routes = [];
	private int _Count;

	/// <summary>The kinds in it, such as <c>RouteDto.axis</c>.</summary>
	public IReadOnlyCollection<string> Kinds => _Kinds;

	/// <summary>How many parts were made up again, by the first error that they had.</summary>
	public Dictionary<string, int> Refused { get; } = [];

	public ProfileDocument Make()
	{
		var root = JsonNode.Parse(
			"""
			{
			  "formatVersion": 1, "id": "random", "name": "Random",
			  "devices": {
			    "lever": { "axes": { "z": { "neutral": { "kind": "min" } } }, "identities": { "windows": { "productName": "Lever" }, "linux": { "productName": "Lever" } } },
			    "stick": { "identities": { "windows": { "productName": "Stick" }, "linux": { "productName": "Stick" } } }
			  },
			  "outputs": {
			    "second": { "deviceId": 2, "buttonCount": 8, "hatCount": 1, "axes": ["x", "y"] },
			    "vjoy": { "deviceId": 1, "buttonCount": 16, "hatCount": 1, "axes": ["x", "y", "z", "rx"] }
			  },
			  "namedSettings": { "taps": { "type": "tapTimes" }, "zones": { "type": "zoneSettings", "values": { "margin": 0.1 } }, "macros": { "type": "macroTimes" } },
			  "curves": {}, "computed": { "height": { "type": "test.measured", "settings": { "of": "height" } } }, "layers": [{ "id": "main" }], "layerControls": [], "routes": [], "readBack": []
			}
			""")!.AsObject();

		var document = ProfileJson.Parse(root.ToJsonString());
		Add(_Random.Next(4), "layers", typeof(LayerDto), _Layers);
		Add(_Random.Next(4), "computed", typeof(ComputedSourceDto), _Computed);
		Add(_Random.Next(4), "curves", typeof(ModifierDto), _Curves);
		Add(_Random.Next(1, 8), "routes", typeof(RouteDto), _Routes);
		Add(_Random.Next(3), "layerControls", typeof(LayerControlDto), []);
		Add(_Random.Next(3), "readBack", typeof(ReadBackDto), []);
		return document;

		void Add(int count, string place, Type type, List<string> ids)
		{
			for (var index = 0; index < count; index++)
			{
				// Fewer and fewer settings, because each one can be the one that is wrong.
				for (var often = 0.5; often > 0.01; often *= 0.85)
				{
					var id = $"n{++_Count}";
					var kinds = _Kinds.ToArray();
					var part = Object(type, 0, often, id)!;
					var changed = root.DeepClone().AsObject();
					if (changed[place] is JsonArray list)
					{
						list.Add(part);
					}
					else
					{
						changed[place]![id] = part;
					}

					if (WithoutErrors(changed) is { } next)
					{
						(root, document) = (changed, next);
						ids.Add(id);
						break;
					}

					_Kinds.IntersectWith(kinds);
				}
			}
		}
	}

	private ProfileDocument? WithoutErrors(JsonObject root)
	{
		string code;
		try
		{
			var document = ProfileJson.Parse(root.ToJsonString());
			if (ProfileValidator.Validate(LoadedProfile.FromDocument(document), CustomTypes.All).FirstOrDefault(static problem => problem.Severity == ProblemSeverity.Error) is not { } error)
			{
				return document;
			}

			code = error.Code;
		}
		catch (ProfileException exception)
		{
			code = exception.Problems[0].Code;
		}

		Refused[code] = Refused.GetValueOrDefault(code) + 1;
		return null;
	}

	private T One<T>(IReadOnlyList<T> all) => all[_Random.Next(all.Count)];

	/// <param name="type">A type of the format.</param>
	/// <param name="level">How deep inside another part it is.</param>
	/// <param name="often">How often a setting is there that can be left out, from 0 to 1.</param>
	/// <param name="id">The id, if it has one.</param>
	/// <param name="accepted">The only kinds it can be. Empty: all.</param>
	private JsonObject Object(Type type, int level, double often, string? id = null, ImmutableArray<string> accepted = default)
	{
		if (type == typeof(ComputedSourceDto))
		{
			var schema = One([..BuiltInSources.All.Select(static kind => kind.Schema), .._Custom.Where(static schema => schema.Category == CustomCategories.Source)]);
			_Kinds.Add($"computed.{schema.Type}");
			return new() { ["type"] = schema.Type, ["settings"] = Values(schema.Properties, level, often) };
		}

		if (type == typeof(RangeLimitDto))
		{
			// Exactly one of the two. By chance, hardly any range would have that at both ends.
			var limit = new JsonObject { ["isIncluded"] = _Random.Next(2) == 0 };
			if (_Random.Next(3) > 0)
			{
				limit["number"] = One([-0.5, 0.0, 0.25, 0.75]);
			}
			else
			{
				limit["other"] = Object(typeof(AxisSourceDto), level + 1, often);
			}

			return limit;
		}

		var info = ProfileJsonContext.Default.Options.GetTypeInfo(type);
		var result = new JsonObject();
		if (info.PolymorphismOptions is { } polymorphism)
		{
			var kinds = polymorphism.DerivedTypes.Where(kind => (string)kind.TypeDiscriminator! != UnsupportedKind.Discriminator
				&& (accepted.IsDefaultOrEmpty || accepted.Contains((string)kind.TypeDiscriminator!))).ToArray();
			// The first ones have nothing inside, or only few levels of it.
			var chosen = level > DeepestLevel ? kinds.First(static kind => kind.DerivedType != typeof(CurveReferenceDto)) : One(kinds);
			_Kinds.Add($"{type.Name}.{chosen.TypeDiscriminator}");
			result[ProfileJson.Discriminator] = (string)chosen.TypeDiscriminator!;
			info = ProfileJsonContext.Default.Options.GetTypeInfo(chosen.DerivedType);
			if (chosen.DerivedType.IsAssignableTo(typeof(ICustomDto)))
			{
				var category = type == typeof(ModifierDto) ? CustomCategories.Modifier : chosen.DerivedType == typeof(CustomActionDto) ? CustomCategories.MacroAction : CustomCategories.Output;
				var schema = One([.._Custom.Where(schema => schema.Category == category)]);
				_Kinds.Add($"custom.{schema.Type}");
				(result["type"], result["values"]) = (schema.Type, Values(schema.Properties, level, often));
				return result;
			}
		}

		foreach (var property in info.Properties.Where(property => property is { Set: not null, IsExtensionData: false }))
		{
			if ((property.IsRequired || _Random.NextDouble() < often) && Value(property.PropertyType, property.Name, level, often, id) is { } value)
			{
				result[property.Name] = value;
			}
			else if (property.IsRequired)
			{
				throw new NotSupportedException($"Say here what '{property.Name}' of {info.Type.Name} can be.");
			}
		}

		// Most of them would be refused: what one way to press needs, no other one has.
		if (info.Type == typeof(PressSourceDto))
		{
			var how = result["how"]!.Deserialize<PressHow>(ProfileJsonContext.Default.Options);
			result["while"] = how != PressHow.PressedWhile ? null : result["while"]?.DeepClone() ?? Object(typeof(ButtonSourceDto), level + 1, often);
			foreach (var left in (string[])[..result["while"] is null ? ["while"] : Array.Empty<string>(), ..PressSourceDto.HasTime(how) ? [] : (string[])["ms"], ..PressSourceDto.HasPulse(how) ? [] : (string[])["pulseMs"]])
			{
				result.Remove(left);
			}
		}

		return result;
	}


	private JsonNode? Value(Type type, string name, int level, double often, string? id)
	{
		type = Nullable.GetUnderlyingType(type) ?? type;
		if (type == typeof(string))
		{
			return name switch
			{
				"id" => id ?? $"n{++_Count}",
				"device" => One(["lever", "stick"]),
				"output" => One(["vjoy", "vjoy", "second"]),
				"layer" or "layers" or "base" => One(_Layers),
				"curve" => One([.._Curves, "none"]),
				"source" => One([.._Computed, "none"]),
				"route" or "replaces" => One([.._Routes, "none"]),
				"program" => "game.exe",
				"file" => "sound.wav",
				"text" => "Some text",
				"profile" => "other",
				"settings" or "named" => One(["taps", "zones", "macros"]),
				"type" => "tapTimes",
				"state" => "Some state",
				"name" => "Some name",
				_ => null,
			};
		}

		if (type == typeof(bool))
		{
			return _Random.Next(2) == 0;
		}

		if (type == typeof(int))
		{
			return name == "hat" ? 1 : _Random.Next(1, 9);
		}

		if (type == typeof(double))
		{
			return One(_Numbers);
		}

		if (type == typeof(Axis))
		{
			return One(["x", "y", "z"]);
		}

		if (type == typeof(Key))
		{
			return One(["A", "B", "F9", "Space"]);
		}

		if (type == typeof(MouseButton))
		{
			return One(["left", "right"]);
		}

		if (type.IsEnum)
		{
			return JsonSerializer.SerializeToNode(One([..Enum.GetValuesAsUnderlyingType(type).Cast<object>().Select(value => Enum.ToObject(type, value))]),
				ProfileJsonContext.Default.Options.GetTypeInfo(type));
		}

		if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
		{
			return new JsonArray([..Enumerable.Range(0, _Random.Next(1, 4)).Select(_ => Value(type.GenericTypeArguments[0], name, level + 1, often, null))]);
		}

		// Data of the editor, or the old name of a route.
		return type.Namespace == typeof(RouteDto).Namespace ? Object(type, level + 1, often) : null;
	}

	private JsonObject Values(ImmutableArray<CustomSettingSchema> settings, int level, double often)
	{
		var values = new JsonObject();
		foreach (var setting in settings.OrEmpty().Where(setting => setting.Required || _Random.NextDouble() < Math.Max(often, 0.3)))
		{
			values[setting.Name] = setting is { List: true, Name: BuiltInSources.Settings.Points } ? Points() : setting.List ? new JsonArray([..Enumerable.Range(0, _Random.Next(4)).Select(_ => Single(setting))]) : Single(setting);
		}

		return values;

		// By chance, they would hardly ever rise from one end to the other.
		JsonArray Points()
		{
			var places = One<double[]>([[0.0, 1.0], [0.0, 0.5, 1.0], [-1.0, 0.0, 1.0]]);
			double[] numbers = [.._Numbers.OrderBy(_ => _Random.Next()).Take(places.Length).Order()];
			return [..places.Zip(numbers, static (at, number) => new JsonObject { [BuiltInSources.Settings.Number] = number, [BuiltInSources.Settings.At] = at })];
		}

		JsonNode Single(CustomSettingSchema setting) => setting.Value switch
		{
			CustomValueKinds.Boolean => _Random.Next(2) == 0,
			CustomValueKinds.Text => "text",
			CustomValueKinds.Enum => One(setting.Options),
			CustomValueKinds.Key => "A",
			CustomValueKinds.MouseButton => "left",
			CustomValueKinds.InputDevice => One(["lever", "stick"]),
			CustomValueKinds.OutputDevice => One(["vjoy", "second"]),
			CustomValueKinds.Layer => One(_Layers),
			CustomValueKinds.Process => "game.exe",
			CustomValueKinds.SharedSettings => setting.SharedSettings switch { SharedSettingTypes.Taps => "taps", SharedSettingTypes.Zones => "zones", _ => "macros" },
			CustomValueKinds.Modifier => Object(typeof(ModifierDto), level + 1, often, accepted: setting.Accepts),
			CustomValueKinds.MacroAction => Object(typeof(MacroActionDto), level + 1, often, accepted: setting.Accepts),
			CustomValueKinds.AxisSource => Object(typeof(AxisSourceDto), level + 1, often, accepted: setting.Accepts),
			CustomValueKinds.ValueSource => new JsonObject { [ProfileJson.Discriminator] = "computed", ["source"] = One(_Computed) },
			CustomValueKinds.Parts => Values(setting.Parts, level + 1, often),
			CustomValueKinds.ButtonSource => Object(typeof(ButtonSourceDto), level + 1, often, accepted: setting.Accepts),
			CustomValueKinds.ButtonTarget => Object(typeof(ButtonTargetDto), level + 1, often, accepted: setting.Accepts),
			_ when setting.Integer || setting.Value is CustomValueKinds.Integer or CustomValueKinds.ButtonNumber => _Random.Next(1, 9),
			_ => One(_Numbers),
		};
	}
}