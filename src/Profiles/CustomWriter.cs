using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>Turns the library's objects into stored parts of a profile, for the values of a custom type.</summary>
internal interface ICustomValueTarget
{
	JsonNode? Modifier(IAxisModifier modifier);
	JsonNode? MacroAction(IMacroAction action);
	JsonNode? AxisSource(IAxisSource source);

	/// <summary>An axis or a value. Only the library's own states have one.</summary>
	JsonNode? NumberSource(INumberSource source) => source is IAxisSource axis ? AxisSource(axis) : null;

	JsonNode? ButtonSource(IButtonSource source);

	/// <summary>A button, or the tree of an expression. Only the library's own state has one.</summary>
	JsonNode? Expression(IButtonSource source) => null;
	JsonNode? ButtonTarget(ButtonTarget target);
	/// <returns>Null for none, which is only so where there is no profile.</returns>
	string? InputDevice(int deviceId);
	string InputDeviceByName(string productName);
	string OutputDevice(uint deviceId);
	string OutputDeviceById(string id);
	string Layer(string name);

	/// <returns>The name of the one that the profile uses. Null for the default.</returns>
	string? Connection(Connection connection);

	/// <returns>The id of named settings with these values.</returns>
	string SharedSettings(SharedSettings settings) => throw new FormatException("There are no named settings here.");
}

/// <summary>Collects the settings of one custom type. Used by generated code.</summary>
public sealed class CustomWriter
{
	private readonly CustomSchema _Schema;
	private readonly ICustomValueTarget _Target;

	internal CustomWriter(CustomSchema schema, ICustomValueTarget target)
	{
		_Schema = schema;
		_Target = target;
	}

	internal JsonObject Values { get; } = [];

	/// <summary>A value that is made of parts.</summary>
	/// <param name="name">Its setting, which describes the parts.</param>
	/// <param name="value">The value.</param>
	/// <param name="write">Writes the parts.</param>
	public JsonNode? Parts<T>(string name, T value, Action<T, CustomWriter> write) => Parts(_Schema.Find(name), value, write);

	/// <summary>As <see cref="Parts{T}(string,T,Action{T,CustomWriter})"/>, for what an <see cref="OutputTarget{T}"/> shows.</summary>
	public JsonNode? ShownParts<T>(T value, Action<T, CustomWriter> write) => Parts(_Schema.Shown, value, write);

	private JsonNode? Parts<T>(CustomSettingSchema? setting, T value, Action<T, CustomWriter> write)
	{
		var writer = new CustomWriter(new() { Type = _Schema.Type, Category = _Schema.Category, Properties = setting?.Parts ?? [] }, _Target);
		write(value, writer);
		return writer.Values;
	}

	/// <summary>Leaves out a value that the setting has anyway, as everywhere in a profile.</summary>
	public void Set(string name, JsonNode? value)
	{
		if (value is null && _Schema.Find(name)?.Value == CustomValueKinds.Connection)
		{
			// The default of the PC, and the profile doesn't say anything about that.
			return;
		}

		if (_Schema.Find(name) is { Required: false } setting && IsDefault(setting, value))
		{
			return;
		}

		Values[name] = value;
	}

	private static bool IsDefault(CustomSettingSchema setting, JsonNode? value)
	{
		if (value is null)
		{
			// A property that is null although its type says it can't be has nothing to store.
			return setting.DefaultJson == "null" || !setting.Nullable;
		}

		if (setting.DefaultJson is not { } defaultJson)
		{
			return false;
		}

		using var expected = JsonDocument.Parse(defaultJson);
		return JsonElement.DeepEquals(expected.RootElement, CustomValueJson.ToElement(value));
	}

	/// <exception cref="FormatException">JSON has no infinity and no NaN.</exception>
	public JsonNode? Number(double value) =>
		double.IsFinite(value) ? JsonValue.Create(value) : throw new FormatException("This is not a usable number.");

	public JsonNode? Integer(int value) => JsonValue.Create(value);
	public JsonNode? UnsignedInteger(uint value) => JsonValue.Create(value);
	public JsonNode? Boolean(bool value) => JsonValue.Create(value);
	public JsonNode? Text(string? value) => value is null ? null : JsonValue.Create(value);
	public JsonNode? Duration(TimeSpan value) => JsonValue.Create(value.TotalMilliseconds);
	public JsonNode? Key(Key value) => JsonSerializer.SerializeToNode(value, ProfileJsonContext.Default.Key);
	public JsonNode? MouseButton(MouseButton value) => JsonSerializer.SerializeToNode(value, ProfileJsonContext.Default.MouseButton);

	/// <param name="name">The name of an enum's value, or null if it has none.</param>
	/// <exception cref="FormatException">It has none.</exception>
	public JsonNode? Option(string? name) => name is null ? throw new FormatException("The value has no name.") : Text(name);

	public JsonNode? InputDevice(InputDeviceRef device) => InputDevice(device.DeviceId);
	public JsonNode? InputDevice(int deviceId) => _Target.InputDevice(deviceId) is { } alias ? Text(alias) : null;

	public JsonNode? InputDeviceName(string? productName) =>
		string.IsNullOrEmpty(productName) ? null : Text(_Target.InputDeviceByName(productName));

	public JsonNode? OutputDevice(OutputDeviceRef device) => OutputDevice(device.DeviceId);
	public JsonNode? OutputDevice(uint deviceId) => Text(_Target.OutputDevice(deviceId));
	public JsonNode? OutputDeviceId(string? id) => string.IsNullOrEmpty(id) ? null : Text(_Target.OutputDeviceById(id));
	public JsonNode? Layer(string? name) => name is null ? null : Text(_Target.Layer(name));
	public JsonNode? Modifier(IAxisModifier? modifier) => modifier is null ? null : _Target.Modifier(modifier);
	public JsonNode? MacroAction(IMacroAction? action) => action is null ? null : _Target.MacroAction(action);
	public JsonNode? AxisSource(IAxisSource? source) => source is null ? null : _Target.AxisSource(source);
	internal JsonNode? NumberSource(INumberSource source) => _Target.NumberSource(source);
	internal JsonNode? Expression(IButtonSource source) => _Target.Expression(source);

	public JsonNode? ButtonSource(IButtonSource? source) => source is null ? null : _Target.ButtonSource(source);
	public JsonNode? ButtonTarget(ButtonTarget? target) => target is null ? null : _Target.ButtonTarget(target);

	public JsonNode? Connection(Connection? connection) => connection is null ? null : Text(_Target.Connection(connection));

	public JsonNode? SharedSettings(SharedSettings? settings) => settings is null ? null : Text(_Target.SharedSettings(settings));

	public JsonNode? List<T>(ImmutableArray<T> values, Func<T, JsonNode?> write) =>
		new JsonArray([..values.OrEmpty().Select(write)]);
}
