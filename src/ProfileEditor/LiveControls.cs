using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One button, axis or key as its device reports it, before any route.</summary>
/// <param name="Group">The device, as the Inputs list names it.</param>
/// <param name="Origin">The control, as the Inputs list names it.</param>
public sealed record LiveControl(string Group, string Origin)
{
	/// <summary>Followed by the parts that show this control.</summary>
	public string Key { get; } = KeyOf(Group, Origin);

	/// <summary>Set for an axis of a joystick.</summary>
	public Axis? Axis { get; init; }

	/// <summary>Set for a button of a joystick.</summary>
	public int? Button { get; init; }

	/// <summary>An axis from -1 to 1 over its travel, a button 1 or 0. Null while the device can't be read.</summary>
	public double? Value { get; internal set; }

	/// <summary>Where the axis was when the control that moved last was found.</summary>
	internal double Baseline { get; set; }

	// No route has an id that starts like this.
	internal static string KeyOf(string group, string origin) => $"\0{group}\n{origin}";
}

/// <summary>Everything the profile's devices report, from the <c>controls</c> messages, and which control moved last.</summary>
public sealed class LiveControls
{
	private sealed class Device
	{
		public Dictionary<string, LiveControl> Axes { get; } = [];
		public Dictionary<int, LiveControl> Buttons { get; } = [];
		public IEnumerable<LiveControl> All => Axes.Values.Concat(Buttons.Values);
	}

	// Values go from -1 to 1, so these are 5 % and 1 % of the travel.
	private const double Moved = 0.1;
	private const double StillMoving = 0.02;

	// An axis that hasn't moved for this long is at rest.
	private static readonly TimeSpan RestsAfter = TimeSpan.FromMilliseconds(300);

	private readonly Dictionary<string, Device> _Devices = new(ProfileIds.Comparer);

	// By the JSON of its name, because a key without a name is an object there.
	private readonly Dictionary<string, LiveControl> _MouseButtons = [];
	private readonly Dictionary<string, LiveControl> _Keys = [];
	private readonly Dictionary<string, LiveControl> _ByKey = [];
	private readonly List<(LiveControl Control, bool IsPress)> _Buttons = [];

	private double _LastValue;
	private long _MovedAt;
	private bool _IsAtRest = true;

	/// <summary>
	/// The joystick button or axis that moved last. Not of mouse and keyboard: those move all the time
	/// while somebody uses the page.
	/// </summary>
	public LiveControl? Last { get; private set; }

	/// <summary>Goes up when a control is reported for the first time.</summary>
	public int Version { get; private set; }

	public IEnumerable<string> DeviceIds => _Devices.Keys;

	public LiveControl? Of(string group, string origin) => _ByKey.GetValueOrDefault(LiveControl.KeyOf(group, origin));

	public IEnumerable<LiveControl> In(string group) => _ByKey.Values.Where(control => control.Group == group);

	/// <summary>Takes over a message.</summary>
	/// <param name="changed">Gets the keys of the controls to draw again.</param>
	/// <returns>Whether another control is now <see cref="Last"/>.</returns>
	internal bool Read(JsonElement message, Action<string> changed)
	{
		var before = Last;
		if (!_IsAtRest && Stopwatch.GetElapsedTime(_MovedAt) > RestsAfter)
		{
			// Whatever a hand on one axis moved a little on others doesn't count.
			_IsAtRest = true;
			Rebase();
		}

		_Buttons.Clear();
		if (message.TryGetProperty("devices", out var devices) && devices.ValueKind == JsonValueKind.Array)
		{
			foreach (var device in devices.EnumerateArray())
			{
				if (device.GetProperty("device").GetString() is { } id)
				{
					ReadDevice(id, device, changed);
				}
			}
		}

		if (message.TryGetProperty("mouse", out var mouse) && mouse.ValueKind == JsonValueKind.Object)
		{
			//TODO: the axes of the mouse. They are running counts, which a bar can't show.
			ReadNamed(mouse, "buttons", "button", _MouseButtons, static name => (ControlsModel.MouseGroup, ControlsModel.MouseButtonLabel(ReadMouseButton(name))), changed);
		}

		if (message.TryGetProperty("keyboard", out var keyboard) && keyboard.ValueKind == JsonValueKind.Object)
		{
			ReadNamed(keyboard, "keys", "key", _Keys, static name => (ControlsModel.KeyboardGroup, ControlsModel.Label(ReadKey(name))), changed);
		}

		FindLast();
		if (ReferenceEquals(before, Last))
		{
			return false;
		}

		if (before is not null)
		{
			changed(before.Key);
			changed(before.Group);
		}

		changed(Last!.Key);
		changed(Last.Group);
		return true;
	}

	/// <summary>The values are not true any more. The controls are still there, so the list keeps its rows.</summary>
	internal void Reset(Action<string> changed)
	{
		foreach (var control in _ByKey.Values)
		{
			control.Value = null;
			changed(control.Key);
		}
	}

	/// <summary>For another profile.</summary>
	internal void Clear(Action<string> changed)
	{
		Reset(changed);
		if (Last is { } last)
		{
			changed(last.Group);
		}

		_Devices.Clear();
		_MouseButtons.Clear();
		_Keys.Clear();
		_ByKey.Clear();
		Last = null;
		_IsAtRest = true;
		Version++;
	}

	private void ReadDevice(string id, JsonElement element, Action<string> changed)
	{
		if (!_Devices.TryGetValue(id, out var device))
		{
			_Devices[id] = device = new();
			Version++;
		}

		if (!IsAvailable(element))
		{
			foreach (var control in device.All)
			{
				Set(control, null, changed);
			}

			return;
		}

		var group = ControlsModel.DeviceGroup(id);
		foreach (var item in Items(element, "axes"))
		{
			var name = item.GetProperty("axis").GetString()!;
			if (!device.Axes.TryGetValue(name, out var control))
			{
				if (!ControlNames.TryParseAxis(name, out var axis))
				{
					continue;
				}

				device.Axes[name] = control = Add(new(group, ControlsModel.Label(axis)) { Axis = axis });
			}

			var (raw, min, max) = (item.GetProperty("raw").GetDouble(), item.GetProperty("rawMin").GetDouble(), item.GetProperty("rawMax").GetDouble());
			var isFirst = control.Value is null;
			Set(control, max > min ? Math.Clamp((raw - min) / (max - min) * 2.0 - 1.0, -1.0, 1.0) : 0.0, changed);
			if (isFirst)
			{
				control.Baseline = control.Value!.Value;
			}
		}

		foreach (var item in Items(element, "buttons"))
		{
			var number = item.GetProperty("button").GetInt32();
			if (!device.Buttons.TryGetValue(number, out var control))
			{
				device.Buttons[number] = control = Add(new(group, ControlsModel.ButtonLabel(number)) { Button = number });
			}

			var isPressed = item.GetProperty("pressed").GetBoolean();
			if (control.Value is { } old && old != 0.0 != isPressed)
			{
				_Buttons.Add((control, isPressed));
			}

			Set(control, isPressed ? 1.0 : 0.0, changed);
		}
	}

	private void ReadNamed(JsonElement element, string list, string property, Dictionary<string, LiveControl> known,
		Func<string, (string Group, string Origin)> find, Action<string> changed)
	{
		if (!IsAvailable(element))
		{
			foreach (var control in known.Values)
			{
				Set(control, null, changed);
			}

			return;
		}

		foreach (var item in Items(element, list))
		{
			var name = item.GetProperty(property).GetRawText();
			if (!known.TryGetValue(name, out var control))
			{
				var (group, origin) = find(name);
				known[name] = control = Add(new(group, origin));
			}

			Set(control, item.GetProperty("pressed").GetBoolean() ? 1.0 : 0.0, changed);
		}
	}

	private LiveControl Add(LiveControl control)
	{
		Version++;
		return _ByKey[control.Key] = control;
	}

	private static void Set(LiveControl control, double? value, Action<string> changed)
	{
		if (control.Value != value)
		{
			control.Value = value;
			changed(control.Key);
		}
	}

	private void FindLast()
	{
		// A press says more than the release of another button in the same message.
		if (_Buttons.Count > 0)
		{
			var isPress = _Buttons.Any(static button => button.IsPress);
			Mark(_Buttons.First(button => button.IsPress == isPress).Control);
			return;
		}

		if (Last is { Axis: not null, Value: { } now } && Math.Abs(now - _LastValue) > StillMoving)
		{
			_LastValue = now;
			_MovedAt = Stopwatch.GetTimestamp();
			_IsAtRest = false;
		}

		LiveControl? farthest = null;
		foreach (var device in _Devices.Values)
		{
			foreach (var axis in device.Axes.Values)
			{
				if (!ReferenceEquals(axis, Last) && Travel(axis) > Math.Max(Moved, farthest is null ? 0.0 : Travel(farthest)))
				{
					farthest = axis;
				}
			}
		}

		// The two axes of a stick rarely move alone. The other one takes over only when it goes farther.
		if (farthest is not null && (_IsAtRest || Last is null || Travel(farthest) > Travel(Last)))
		{
			Mark(farthest);
		}
	}

	private static double Travel(LiveControl control) => control is { Axis: not null, Value: { } value } ? Math.Abs(value - control.Baseline) : 0.0;

	private void Mark(LiveControl control)
	{
		Last = control;
		_LastValue = control.Value ?? 0.0;
		_MovedAt = Stopwatch.GetTimestamp();
		_IsAtRest = false;
		Rebase();
	}

	private void Rebase()
	{
		foreach (var device in _Devices.Values)
		{
			foreach (var axis in device.Axes.Values)
			{
				axis.Baseline = axis.Value ?? axis.Baseline;
			}
		}
	}

	private static bool IsAvailable(JsonElement element) => !element.TryGetProperty("available", out var value) || value.ValueKind != JsonValueKind.False;

	private static JsonElement.ArrayEnumerator Items(JsonElement element, string name) =>
		element.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : default;

	// The converters want options but don't look at them. JsonSerializerOptions.Default doesn't work in a trimmed page.
	private static readonly JsonSerializerOptions Unused = new();

	private static Key ReadKey(string json)
	{
		var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
		reader.Read();
		return new KeyJsonConverter().Read(ref reader, typeof(Key), Unused);
	}

	private static int ReadMouseButton(string json)
	{
		var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
		reader.Read();
		return new MouseButtonJsonConverter().Read(ref reader, typeof(InputSynthesis.Mouse.MouseButton), Unused).Index;
	}
}
