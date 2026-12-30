using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Everything the profile's devices report, from the <c>controls</c> messages, and which control moved last.</summary>
public sealed class LiveControls
{
	private sealed class Device
	{
		public Dictionary<string, LiveControl> Axes { get; } = [];
		public Dictionary<int, LiveControl> Buttons { get; } = [];

		/// <summary>By hat: the hat as a whole, then its eight directions in their order.</summary>
		public Dictionary<int, LiveHatControls> Hats { get; } = [];
		public IEnumerable<LiveControl> All => Axes.Values.Concat(Buttons.Values).Concat(Hats.Values.SelectMany(static hat => hat.All));

		/// <summary>Null before the first message.</summary>
		public bool? IsAvailable { get; set; }
	}

	// Values go from -1 to 1, so these are 5 % and 1 % of the travel.
	private const double Moved = 0.1;
	private const double StillMoving = 0.02;

	// Counts between two messages, of which there are up to 60 a second, that fill the bar.
	private const double FastMouse = 40.0;
	private const double WheelNotch = 120.0;

	// An axis that hasn't moved for this long is at rest.
	private static readonly TimeSpan RestsAfter = TimeSpan.FromMilliseconds(300);

	private readonly Dictionary<string, Device> _Devices = new(ProfileIds.Comparer);

	// By the JSON of its name, because a key without a name is an object there.
	private readonly Dictionary<string, LiveControl> _MouseButtons = [];
	private readonly Dictionary<string, LiveControl> _MouseAxes = [];
	private readonly Dictionary<string, LiveControl> _Keys = [];
	private readonly Dictionary<string, LiveControl> _Computed = [];
	private readonly Dictionary<string, LiveControl> _ByKey = [];
	private readonly List<(LiveControl Control, bool IsPress)> _Buttons = [];

	// The devices of the profile that are not connected, by the list of devices.
	private HashSet<string> _Missing = new(ProfileIds.Comparer);

	// By the key of an axis: where it seemed to rest when it was read first, whether a route or the device itself was asked for.
	// Null for one that was somewhere in between.
	private readonly Dictionary<string, NeutralKind?> _SeenAtRest = [];

	/// <summary>Goes up when <see cref="SeenAtRest(string)"/> knows one more axis.</summary>
	internal int SeenCount { get; private set; }

	private double _LastValue;
	private long _MovedAt;
	private bool _IsAtRest = true;

	/// <summary>
	/// The joystick button or axis that moved last. Not of mouse and keyboard: those move all the time
	/// while somebody uses the page.
	/// </summary>
	public LiveControl? Last { get; private set; }

	/// <summary>
	/// The computed input that moved last. Kept apart, because one never moves by itself: <see cref="Last"/>
	/// is the control that the user has a hand on.
	/// </summary>
	public LiveControl? LastComputed { get; private set; }

	/// <summary>Goes up when a control is reported for the first time.</summary>
	public int Version { get; private set; }

	public IEnumerable<string> DeviceIds => _Devices.Keys;

	public LiveControl? Of(string group, string origin) => _ByKey.GetValueOrDefault(LiveControl.KeyOf(group, origin));

	/// <summary>The position of an axis from -1 to 1. Null if it isn't known.</summary>
	public double? Of(DeviceAxisSourceDto axis) => Of(ControlsModel.DeviceGroup(axis.Device), ControlsModel.Label(axis.Axis))?.Value;

	/// <summary>See <see cref="LiveControl.SeenAtRest"/>. Also for an axis that only a route has read so far.</summary>
	/// <param name="key"><see cref="KeyOf"/></param>
	public NeutralKind? SeenAtRest(string key) => _SeenAtRest.GetValueOrDefault(key);

	internal static string KeyOf(DeviceAxisSourceDto axis) => LiveControl.KeyOf(ControlsModel.DeviceGroup(axis.Device), ControlsModel.Label(axis.Axis));

	/// <summary>An axis was read. Only the first time counts, before anybody moved it.</summary>
	/// <param name="value">From -1 to 1.</param>
	internal NeutralKind? See(string key, double value)
	{
		if (!_SeenAtRest.TryGetValue(key, out var seen))
		{
			_SeenAtRest[key] = seen = DetailsInput.Detect(value);
			if (seen is not null)
			{
				SeenCount++;
			}
		}

		return seen;
	}

	public IEnumerable<LiveControl> In(string group) => _ByKey.Values.Where(control => control.Group == group);

	public IEnumerable<LiveControl> All => _ByKey.Values;

	/// <summary>Whether a device can be read now. Null if nothing is known about it.</summary>
	/// <param name="device">Its id in the profile.</param>
	public bool? IsAvailable(string device) => _Missing.Contains(device) ? false : _Devices.GetValueOrDefault(device)?.IsAvailable;

	/// <summary>Values of a device that is not there are not shown, whoever sends them.</summary>
	/// <returns>Whether one is back. Only what changes is sent, so all values have to be asked for again.</returns>
	internal bool SetMissing(HashSet<string> missing, Action<string> changed)
	{
		if (missing.SetEquals(_Missing))
		{
			return false;
		}

		var before = _Missing;
		_Missing = missing;
		foreach (var id in missing.Where(id => !before.Contains(id)))
		{
			if (_Devices.TryGetValue(id, out var device))
			{
				device.IsAvailable = false;
				Clear(device, changed);
			}

			changed(ControlsModel.DeviceGroup(id));
		}

		return before.Any(id => !missing.Contains(id));
	}

	private void Clear(Device device, Action<string> changed)
	{
		if (Last is { } last && device.All.Contains(last))
		{
			// The mark of what moved last goes too: no hand is on it any more.
			Last = null;
			_IsAtRest = true;
			changed(last.Key);
			changed(last.Group);
		}

		foreach (var control in device.All)
		{
			control.Pushed = null;
			control.IsPushedTo = false;
			Set(control, null, changed);
		}
	}

	/// <summary>From now on <see cref="LiveControl.Travel"/> starts at where the axes are.</summary>
	internal void ForgetTravel(string group, Action<string> changed)
	{
		foreach (var control in In(group).Where(static control => control.Axis is not null))
		{
			control.Travel = control.Value is { } value ? (value, value) : null;
			changed(control.Key);
		}
	}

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
			ReadMouseAxes(mouse, changed);
			ReadNamed(mouse, "buttons", "button", _MouseButtons, static name => (ControlsModel.MouseGroup, ControlsModel.MouseButtonLabel(ReadMouseButton(name))), changed);
		}

		if (message.TryGetProperty("keyboard", out var keyboard) && keyboard.ValueKind == JsonValueKind.Object)
		{
			ReadNamed(keyboard, "keys", "key", _Keys, static name => (ControlsModel.KeyboardGroup, ControlsModel.Label(ReadKey(name))), changed);
		}

		foreach (var item in Items(message, "computed"))
		{
			ReadComputed(item, changed);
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

		if (Last is not { } now)
		{
			return false;
		}

		changed(now.Key);
		changed(now.Group);
		return true;
	}

	/// <summary>The values are not true any more. The controls are still there, so the list keeps its rows.</summary>
	internal void Reset(Action<string> changed)
	{
		foreach (var control in _ByKey.Values)
		{
			control.Value = null;
			control.Pushed = null;
			control.IsPushedTo = false;
			control.IsUnavailable = false;
			changed(control.Key);
		}

		foreach (var (id, device) in _Devices)
		{
			device.IsAvailable = null;
			changed(ControlsModel.DeviceGroup(id));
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
		_MouseAxes.Clear();
		_Keys.Clear();
		_Computed.Clear();
		_ByKey.Clear();
		_SeenAtRest.Clear();
		Last = LastComputed = null;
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

		var group = ControlsModel.DeviceGroup(id);
		var isAvailable = IsAvailable(element) && !_Missing.Contains(id);
		if (device.IsAvailable != isAvailable)
		{
			device.IsAvailable = isAvailable;
			changed(group);
		}

		if (!isAvailable)
		{
			Clear(device, changed);
			return;
		}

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

			if (item.GetProperty("raw").ValueKind == JsonValueKind.Null)
			{
				// The device is there, but another one than before, without this axis.
				Set(control, null, changed);
				continue;
			}

			var (raw, min, max) = (item.GetProperty("raw").GetDouble(), item.GetProperty("rawMin").GetDouble(), item.GetProperty("rawMax").GetDouble());
			var isFirst = control.Value is null;
			Set(control, max > min ? Math.Clamp((raw - min) / (max - min) * 2.0 - 1.0, -1.0, 1.0) : 0.0, changed);
			if (isFirst)
			{
				control.Baseline = control.Value!.Value;
				control.SeenAtRest = See(control.Key, control.Value!.Value);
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
				changed(group);
			}
			else if (control.Value is null && isPressed)
			{
				changed(group);
			}

			Set(control, isPressed ? 1.0 : 0.0, changed);
		}

		foreach (var item in Items(element, "hats"))
		{
			ReadHat(device, group, item, changed);
		}
	}

	/// <summary>
	/// A mouse has no position, only counts that go on and on. So its value is how fast it moves, from what was
	/// added since the message before. A mouse that rests sends nothing: see <see cref="LiveControl.MovedAt"/>.
	/// </summary>
	private void ReadMouseAxes(JsonElement mouse, Action<string> changed)
	{
		if (!IsAvailable(mouse))
		{
			foreach (var control in _MouseAxes.Values)
			{
				Set(control, null, changed);
			}

			return;
		}

		foreach (var item in Items(mouse, "axes"))
		{
			var name = item.GetProperty("axis").GetString()!;
			if (!_MouseAxes.TryGetValue(name, out var control))
			{
				MouseAxis? axis = name switch { "x" => MouseAxis.X, "y" => MouseAxis.Y, "wheel" => MouseAxis.Wheel, _ => null };
				if (axis is not { } known)
				{
					continue;
				}

				_MouseAxes[name] = control = Add(new(ControlsModel.MouseGroup, ControlsModel.MouseAxisLabel(known)));
			}

			var counts = item.GetProperty("raw").GetDouble();
			var added = control.Value is null ? 0.0 : counts - control.Counts;
			control.Counts = counts;
			control.Value = Math.Clamp(added / (name == "wheel" ? WheelNotch : FastMouse), -1.0, 1.0);
			if (added != 0.0)
			{
				control.MovedAt = Stopwatch.GetTimestamp();
			}

			// Also with the same value as before, because the part that shows it may have gone back to the center.
			changed(control.Key);
		}
	}

	// A hat arrives as a whole. The lists have a row per direction.
	private void ReadHat(Device device, string group, JsonElement item, Action<string> changed)
	{
		var number = item.GetProperty("hat").GetInt32();
		if (!device.Hats.TryGetValue(number, out var hat))
		{
			device.Hats[number] = hat = new(group, number);
			foreach (var control in hat.All)
			{
				Add(control);
			}
		}

		HatDirection? pushed = item.TryGetProperty("direction", out var name) && name.ValueKind == JsonValueKind.String
		                       && HatDto.TryParseDirection(name.GetString()!, out var found)
			? found
			: null;
		if (hat.Read(pushed, (control, value) => Set(control, value, changed), turned => changed(turned.Key)) is { } used)
		{
			_Buttons.Add(used);
			changed(group);
		}
	}

	/// <summary>A whole hat as the lists call it: "Hat 1".</summary>
	internal static string HatOrigin(int number) => LiveHatControls.Origin(number);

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

	private void ReadComputed(JsonElement item, Action<string> changed)
	{
		var id = item.GetProperty("source").GetString()!;
		if (!_Computed.TryGetValue(id, out var control))
		{
			_Computed[id] = control = Add(new(ComputedInputs.Group, ComputedInputs.Origin(id)));
		}

		var isUnavailable = !IsAvailable(item);
		if (control.IsUnavailable != isUnavailable)
		{
			control.IsUnavailable = isUnavailable;
			changed(control.Key);
		}

		double? value = isUnavailable ? null
			: item.TryGetProperty("pressed", out var pressed) ? pressed.GetBoolean() ? 1.0 : 0.0
			: item.TryGetProperty("value", out var number) ? number.GetDouble()
			: null;
		if (control.Value is null)
		{
			control.Baseline = value ?? 0.0;
		}

		Set(control, value, changed);
		if (value is not { } now || Math.Abs(now - control.Baseline) <= Moved)
		{
			return;
		}

		control.Baseline = now;
		if (!ReferenceEquals(LastComputed, control))
		{
			var before = LastComputed;
			LastComputed = control;
			changed(control.Key);
			if (before is not null)
			{
				changed(before.Key);
			}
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
			if (control.Axis is not null && value is { } now)
			{
				control.Travel = control.Travel is var (min, max) ? (Math.Min(min, now), Math.Max(max, now)) : (now, now);
			}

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

	internal static Key ReadKey(string json)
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
