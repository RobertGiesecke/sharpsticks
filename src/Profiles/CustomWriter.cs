using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>Turns the library's objects into stored parts of a profile, for the values of a custom type.</summary>
internal interface ICustomValueTarget
{
	JsonNode? Modifier(IAxisModifier modifier);
	JsonNode? MacroAction(IMacroAction action);
	JsonNode? AxisSource(IAxisSource source);
	JsonNode? ButtonSource(IButtonSource source);
	JsonNode? ButtonTarget(ButtonTarget target);
	string InputDevice(int deviceId);
	string InputDeviceByName(string productName);
	string OutputDevice(uint deviceId);
	string OutputDeviceById(string id);
	string Layer(string name);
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

	/// <summary>Leaves out a value that the setting has anyway, as everywhere in a profile.</summary>
	public void Set(string name, JsonNode? value)
	{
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
	public JsonNode? InputDevice(int deviceId) => Text(_Target.InputDevice(deviceId));

	public JsonNode? InputDeviceName(string? productName) =>
		string.IsNullOrEmpty(productName) ? null : Text(_Target.InputDeviceByName(productName));

	public JsonNode? OutputDevice(OutputDeviceRef device) => OutputDevice(device.DeviceId);
	public JsonNode? OutputDevice(uint deviceId) => Text(_Target.OutputDevice(deviceId));
	public JsonNode? OutputDeviceId(string? id) => string.IsNullOrEmpty(id) ? null : Text(_Target.OutputDeviceById(id));
	public JsonNode? Layer(string? name) => name is null ? null : Text(_Target.Layer(name));
	public JsonNode? Modifier(IAxisModifier? modifier) => modifier is null ? null : _Target.Modifier(modifier);
	public JsonNode? MacroAction(IMacroAction? action) => action is null ? null : _Target.MacroAction(action);
	public JsonNode? AxisSource(IAxisSource? source) => source is null ? null : _Target.AxisSource(source);
	public JsonNode? ButtonSource(IButtonSource? source) => source is null ? null : _Target.ButtonSource(source);
	public JsonNode? ButtonTarget(ButtonTarget? target) => target is null ? null : _Target.ButtonTarget(target);

	public JsonNode? List<T>(ImmutableArray<T> values, Func<T, JsonNode?> write) =>
		new JsonArray([..values.OrEmpty().Select(write)]);
}
