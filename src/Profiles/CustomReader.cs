using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace SharpSticks.Profiles;

/// <summary>Turns stored parts of a profile into the library's objects, for the values of a custom type.</summary>
internal interface ICustomValueSource
{
	IAxisModifier Modifier(ModifierDto modifier);
	IMacroAction MacroAction(MacroActionDto action);
	IAxisSource AxisSource(AxisSourceDto source);

	/// <summary>An axis or a value. Only the library's own states have one.</summary>
	INumberSource NumberSource(AxisSourceDto source) => AxisSource(source);

	IButtonSource ButtonSource(ButtonSourceDto source);
	ButtonTarget ButtonTarget(ButtonTargetDto target);
	InputDeviceRef InputDevice(string alias);

	/// <summary>The product name on this system.</summary>
	string InputDeviceName(string alias);

	uint OutputDevice(string id);

	/// <param name="type">What the setting takes.</param>
	/// <param name="name">Null for the default.</param>
	object Connection(Type type, string? name);

	/// <param name="type">What the setting takes.</param>
	/// <param name="id">The id of named settings.</param>
	object SharedSettings(Type type, string id) => throw new FormatException("There are no named settings here.");
}

/// <summary>The stored settings of one custom type. Used by generated code.</summary>
public sealed class CustomReader
{
	private readonly JsonElement _Values;
	private readonly ICustomValueSource _Source;
	private readonly CustomSchema? _Schema;

	/// <param name="values">What is stored.</param>
	/// <param name="source">Makes the parts.</param>
	/// <param name="schema">With it, a connection that isn't stored is the default of the PC.</param>
	internal CustomReader(JsonObject values, ICustomValueSource source, CustomSchema? schema = null) : this(CustomValueJson.ToElement(values), source) =>
		_Schema = schema;

	internal CustomReader(JsonElement values, ICustomValueSource source)
	{
		_Values = values;
		_Source = source;
	}

	/// <summary>The setting that was asked for last. If the type refuses a value, it is this one.</summary>
	internal string? Current { get; private set; }

	/// <summary>False if the setting was left out, and the type keeps its own default.</summary>
	public bool TryGet(string name, out CustomValue value)
	{
		Current = name;
		var found = _Values.TryGetProperty(name, out var json);
		value = new(json, _Source);
		return found || _Schema?.Find(name)?.Value == CustomValueKinds.Connection;
	}

	/// <exception cref="FormatException">The setting is missing.</exception>
	public CustomValue Get(string name) =>
		TryGet(name, out var value) ? value : throw new FormatException($"The setting '{name}' is missing.");
}

/// <summary>One stored value. Used by generated code.</summary>
public readonly struct CustomValue
{
	private readonly JsonElement _Json;
	private readonly ICustomValueSource _Source;

	internal CustomValue(JsonElement json, ICustomValueSource source)
	{
		_Json = json;
		_Source = source;
	}

	public bool IsNull => _Json.ValueKind == JsonValueKind.Null;

	public double Number() => _Json.GetDouble();
	public int Integer() => _Json.GetInt32();
	public uint UnsignedInteger() => _Json.GetUInt32();
	public bool Boolean() => _Json.GetBoolean();
	public string Text() => _Json.GetString() ?? throw new FormatException("There is null instead of a text.");
	public TimeSpan Duration() => TimeSpan.FromMilliseconds(_Json.GetDouble());
	public Key Key() => CustomValueJson.Read(_Json, ProfileJsonContext.Default.Key);
	public MouseButton MouseButton() => CustomValueJson.Read(_Json, ProfileJsonContext.Default.MouseButton);
	public InputDeviceRef InputDevice() => _Source.InputDevice(Text());
	public string InputDeviceName() => _Source.InputDeviceName(Text());
	public OutputDeviceRef OutputDevice() => new(_Source.OutputDevice(Text()));

	public T Modifier<T>() where T : IAxisModifier =>
		_Source.Modifier(CustomValueJson.Read(_Json, ProfileJsonContext.Default.ModifierDto)) switch
		{
			T modifier => modifier,
			// A stored axis value without a modifier of its own is read as the plain axis.
			AxisBinding axis when new AxisBindingWithModifier { SourceAxis = axis, Modifier = null } is T modifier => modifier,
			var other => throw Unexpected(other),
		};

	public IMacroAction MacroAction() =>
		_Source.MacroAction(CustomValueJson.Read(_Json, ProfileJsonContext.Default.MacroActionDto));

	public T AxisSource<T>() where T : IAxisSource =>
		Expect<T>(_Source.AxisSource(CustomValueJson.Read(_Json, ProfileJsonContext.Default.AxisSourceDto)));

	internal Smoothing Smoothing() => CustomValueJson.Read(_Json, ProfileJsonContext.Default.SmoothingDto).ToSmoothing(null);

	internal INumberSource NumberSource() => _Source.NumberSource(CustomValueJson.Read(_Json, ProfileJsonContext.Default.AxisSourceDto));

	public T ButtonSource<T>() where T : IButtonSource =>
		Expect<T>(_Source.ButtonSource(CustomValueJson.Read(_Json, ProfileJsonContext.Default.ButtonSourceDto)));

	public T ButtonTarget<T>() where T : ButtonTarget =>
		Expect<T>(_Source.ButtonTarget(CustomValueJson.Read(_Json, ProfileJsonContext.Default.ButtonTargetDto)));

	public T Connection<T>() where T : Connection => Expect<T>(_Source.Connection(typeof(T), _Json.ValueKind == JsonValueKind.Undefined ? null : Text()));

	public T SharedSettings<T>() where T : SharedSettings => Expect<T>(_Source.SharedSettings(typeof(T), Text()));

	/// <summary>The parts of a value that is made of some.</summary>
	public CustomReader Parts() => new(_Json, _Source);

	public ImmutableArray<T> List<T>(Func<CustomValue, T> read)
	{
		var source = _Source;
		return [.._Json.EnumerateArray().Select(item => read(new(item, source)))];
	}

	/// <summary>For an enum: none of its names was stored.</summary>
	public Exception UnknownOption() => new FormatException($"There is no choice '{Text()}'.");

	private static T Expect<T>(object value) => value is T expected ? expected : throw Unexpected(value);
	private static FormatException Unexpected(object value) => new($"'{value.GetType().Name}' can't be used here.");
}

internal static class CustomValueJson
{
	/// <summary>An editor can have put in plain .NET values, which can't be asked for other types of number.</summary>
	public static JsonElement ToElement(JsonNode values) =>
		JsonSerializer.SerializeToElement(values, ProfileJsonContext.Default.JsonNode);

	/// <exception cref="JsonException">It is not a <typeparamref name="T"/>.</exception>
	/// <exception cref="ProfileException">There is null inside it.</exception>
	public static T Read<T>(JsonElement json, JsonTypeInfo<T> type)
	{
		// The rest of the file was checked when it was read, but nobody knew then what is in here.
		ProfileJson.CheckNulls(json, string.Empty);
		return ProfileJson.OrJsonException(() => json.Deserialize(type)) ?? throw new JsonException("There is null instead of a value.");
	}
}
