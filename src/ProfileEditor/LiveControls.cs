using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Everything the profile's devices report, and which control moved last.</summary>
public sealed class LiveControls(TimeProvider clock)
{
	private sealed class Device
	{
		public Dictionary<Axis, LiveControl> Axes { get; } = [];
		public Dictionary<int, LiveControl> Buttons { get; } = [];

		/// <summary>By hat: the hat as a whole, then its eight directions in their order.</summary>
		public Dictionary<int, LiveHatControls> Hats { get; } = [];
		public IEnumerable<LiveControl> All => Axes.Values.Concat(Buttons.Values).Concat(Hats.Values.SelectMany(static hat => hat.All));

		/// <summary>Null before the first message.</summary>
		public bool? IsAvailable { get; set; }

		/// <summary>Something was on or has changed. Before that, a switch can be on that nobody knows of (<see cref="JoystickDevice.StartsSilent"/>).</summary>
		public bool HasReported { get; set; }

		/// <summary>In the message that is read now: an axis has changed.</summary>
		public bool HasMoved { get; set; }

		/// <summary>In the message that is read now: what has gone on.</summary>
		public List<LiveControl> On { get; } = [];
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

	private readonly Dictionary<string, LiveControl> _MouseButtons = [];
	private readonly Dictionary<MouseAxis, LiveControl> _MouseAxes = [];
	private readonly Dictionary<string, LiveControl> _Keys = [];
	private readonly Dictionary<string, LiveControl> _Computed = [];
	private readonly Dictionary<string, LiveControl> _ByKey = [];
	private readonly List<(LiveControl Control, bool IsPress)> _Buttons = [];

	/// <summary>What <see cref="_Found"/> is about.</summary>
	private LiveLayout? _Layout;

	/// <summary>By the place in the layout: the control that has the values, once it was reported. A hat has several, so it isn't here.</summary>
	private LiveControl?[] _Found = [];

	// The devices of the profile that are not connected, by the list of devices.
	private HashSet<string> _Missing = new(ProfileIds.Comparer);

	// By the key of an axis: where it seemed to rest when it was read first, whether a route or the device itself was asked for.
	// Null for one that was somewhere in between.
	private readonly Dictionary<string, NeutralKind?> _SeenAtRest = [];

	// What the axes really reach, by their keys, and the devices that it is from.
	private Dictionary<string, AxisEnds> _Ends = [];
	private ImmutableSortedDictionary<string, DeviceDto>? _EndsOf;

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

	public LiveControl? Of(string group, string origin) => Of(LiveControl.KeyOf(group, origin));

	/// <summary>The same for a part that has the key already, so that it makes no other one with each message.</summary>
	/// <param name="key"><see cref="LiveControl.Key"/></param>
	internal LiveControl? Of(string? key) => key is null ? null : _ByKey.GetValueOrDefault(key);

	/// <summary>The position of an axis from -1 to 1. Null if it isn't known.</summary>
	public double? Of(DeviceAxisSourceDto axis) => _Devices.GetValueOrDefault(axis.Device)?.Axes.GetValueOrDefault(axis.Axis)?.Value;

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

	/// <summary>Whether what is known of a device is where its controls are, see <see cref="Device.HasReported"/>.</summary>
	/// <param name="device">Its id in the profile.</param>
	public bool HasReported(string device) => _Devices.GetValueOrDefault(device)?.HasReported == true;

	/// <summary>
	/// The end of a message. One button alone that goes on in the first report of a device was pressed just now. With others, or with an
	/// axis that has moved, any of them can have been on all along.
	/// </summary>
	private void SeeReports()
	{
		foreach (var device in _Devices.Values)
		{
			if (!device.HasReported && (device.HasMoved || device.On.Count > 0))
			{
				device.HasReported = true;
				if (device.On.Count > (device.HasMoved ? 0 : 1))
				{
					foreach (var control in device.On)
					{
						control.IsUnsure = true;
						_Buttons.RemoveAll(used => ReferenceEquals(used.Control, control));
					}

					foreach (var axis in device.Axes.Values)
					{
						axis.Baseline = axis.Value ?? axis.Baseline;
					}
				}
			}

			device.HasMoved = false;
			device.On.Clear();
		}
	}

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
			control.IsPushedTo = control.IsUnsure = false;
			SetReported(control, null);
			Set(control, null, changed);
		}

		device.HasReported = false;
	}

	/// <summary>What the axes really reach, as the profile on screen has it.</summary>
	internal void SetEnds(ImmutableSortedDictionary<string, DeviceDto>? devices, Action<string> changed)
	{
		if (ReferenceEquals(devices, _EndsOf))
		{
			return;
		}

		_EndsOf = devices;
		_Ends = AxisMeasuring.All(devices);
		foreach (var control in _Devices.Values.SelectMany(static device => device.Axes.Values))
		{
			var ends = _Ends.GetValueOrDefault(control.Key);
			if (ends == control.Ends)
			{
				continue;
			}

			control.Ends = ends;
			if (control.Reported is { } reported)
			{
				// Nobody has moved it. It only has another place now.
				control.Value = control.Baseline = ends?.Stretch(reported) ?? reported;
				control.Travel = (control.Value.Value, control.Value.Value);
				_LastValue = ReferenceEquals(control, Last) ? control.Value.Value : _LastValue;
				changed(control.Key);
			}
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
	internal bool Read(LiveLayout layout, LiveControlsReader message, Action<string> changed)
	{
		var before = Begin();
		if (!ReferenceEquals(layout, _Layout))
		{
			(_Layout, _Found) = (layout, new LiveControl?[layout.Entries.Length]);
		}

		for (var group = 0; group < layout.Devices.Length; group++)
		{
			ReadDevice(layout.Devices[group].Id, message.IsAvailable(group), changed);
		}

		if (layout.MouseGroup >= 0 && !message.IsAvailable(layout.MouseGroup))
		{
			SetAll(_MouseAxes.Values, null, changed);
			SetAll(_MouseButtons.Values, null, changed);
		}

		if (layout.KeyboardGroup >= 0 && !message.IsAvailable(layout.KeyboardGroup))
		{
			SetAll(_Keys.Values, null, changed);
		}

		while (message.MoveNext())
		{
			Read(layout, message.Index, message.Sample, changed);
		}

		SeeReports();
		return End(before, changed);
	}

	private void Read(LiveLayout layout, int place, in ControlSample sample, Action<string> changed)
	{
		var entry = layout.Entries[place];
		var device = entry.Group >= 0 && entry.Group < layout.Devices.Length ? _Devices[layout.Devices[entry.Group].Id] : null;
		if (device is { IsAvailable: not true })
		{
			return;
		}

		if (entry.Kind == RuntimeControlKind.Hat)
		{
			ReadHat(device!, ControlsModel.DeviceGroup(layout.Devices[entry.Group].Id), entry.Number, JoystickControls.HatDirectionOf(sample.Value), changed);
			return;
		}

		if (entry.Kind == RuntimeControlKind.Condition)
		{
			// No page shows the programs.
			return;
		}

		var control = _Found[place] ??= Find(layout, entry, device);
		switch (entry.Kind)
		{
			case RuntimeControlKind.Axis:
				ReadAxis(device!, control, sample, changed);
				break;
			case RuntimeControlKind.Button:
				ReadButton(device!, control, sample.Value != 0, changed);
				break;
			case RuntimeControlKind.MouseAxis:
				ReadMouseAxis(control, sample.Value, (MouseAxis)entry.Number == MouseAxis.Wheel, changed);
				break;
			case RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedButton or RuntimeControlKind.ComputedValue:
				ReadComputed(control, !sample.IsAvailable ? null : entry.Kind == RuntimeControlKind.ComputedButton ? sample.Value : sample.Position, entry.Kind == RuntimeControlKind.ComputedValue, changed);
				break;
			default:
				Set(control, sample.Value != 0 ? 1.0 : 0.0, changed);
				break;
		}
	}

	/// <summary>The control that the page has for one of the layout. It is a new one if it is reported for the first time.</summary>
	private LiveControl Find(LiveLayout layout, LiveEntry entry, Device? device)
	{
		switch (entry.Kind)
		{
			case RuntimeControlKind.Axis:
				var axis = (Axis)entry.Number;
				return Of(device!.Axes, axis, () => new(ControlsModel.DeviceGroup(layout.Devices[entry.Group].Id), ControlsModel.Label(axis)) { Axis = axis });
			case RuntimeControlKind.Button:
				return Of(device!.Buttons, entry.Number, () => new(ControlsModel.DeviceGroup(layout.Devices[entry.Group].Id), ControlsModel.ButtonLabel(entry.Number)) { Button = entry.Number });
			case RuntimeControlKind.MouseAxis:
				var mouseAxis = (MouseAxis)entry.Number;
				return Of(_MouseAxes, mouseAxis, () => new(ControlsModel.MouseGroup, ControlsModel.MouseAxisLabel(mouseAxis)));
			case RuntimeControlKind.MouseButton:
				var button = ControlsModel.MouseButtonLabel(entry.Number);
				return Of(_MouseButtons, button, () => new(ControlsModel.MouseGroup, button));
			case RuntimeControlKind.Key:
				var key = ControlsModel.Label(layout.Keys[entry.Number]);
				return Of(_Keys, key, () => new(ControlsModel.KeyboardGroup, key));
			default:
				var id = layout.Computed[entry.Number].Source;
				return Of(_Computed, id, () => new(ComputedInputs.Group, ComputedInputs.Origin(id)));
		}

		LiveControl Of<T>(Dictionary<T, LiveControl> known, T name, Func<LiveControl> create) where T : notnull
		{
			if (!known.TryGetValue(name, out var control))
			{
				known[name] = control = Add(create());
			}

			return control;
		}
	}

	private static void SetAll(IEnumerable<LiveControl> controls, double? value, Action<string> changed)
	{
		foreach (var control in controls)
		{
			Set(control, value, changed);
		}
	}

	/// <returns>What was <see cref="Last"/> up to now.</returns>
	private LiveControl? Begin()
	{
		if (!_IsAtRest && clock.GetElapsedTime(_MovedAt) > RestsAfter)
		{
			// Whatever a hand on one axis moved a little on others doesn't count.
			_IsAtRest = true;
			Rebase();
		}

		_Buttons.Clear();
		return Last;
	}

	/// <returns>Whether another control is now <see cref="Last"/>.</returns>
	private bool End(LiveControl? before, Action<string> changed)
	{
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
			control.Value = control.Reported = null;
			control.Pushed = null;
			control.IsPushedTo = control.IsUnavailable = control.IsUnsure = false;
			changed(control.Key);
		}

		foreach (var (id, device) in _Devices)
		{
			(device.IsAvailable, device.HasReported) = (null, false);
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
		(_Layout, _Found) = (null, []);
		_SeenAtRest.Clear();
		Last = LastComputed = null;
		_IsAtRest = true;
		Version++;
	}

	private Device ReadDevice(string id, bool isThere, Action<string> changed)
	{
		if (!_Devices.TryGetValue(id, out var device))
		{
			_Devices[id] = device = new();
			Version++;
		}

		var isAvailable = isThere && !_Missing.Contains(id);
		if (device.IsAvailable != isAvailable)
		{
			device.IsAvailable = isAvailable;
			changed(ControlsModel.DeviceGroup(id));
			if (!isAvailable)
			{
				Clear(device, changed);
			}
		}

		return device;
	}

	private void ReadAxis(Device device, LiveControl control, in ControlSample sample, Action<string> changed)
	{
		if (!sample.IsAvailable)
		{
			// The device is there, but another one than before, without this axis.
			SetReported(control, null);
			Set(control, null, changed);
			return;
		}

		var before = control.Value;
		var reported = sample.Max > sample.Min ? Math.Clamp((sample.Value - (double)sample.Min) / ((double)sample.Max - sample.Min) * 2.0 - 1.0, -1.0, 1.0) : 0.0;
		if (control.Reported != reported)
		{
			SetReported(control, reported);
			// Beyond its ends, its place stays the same while it moves.
			changed(control.Key);
		}

		Set(control, control.Ends?.Stretch(reported) ?? reported, changed);
		if (before is { } old)
		{
			device.HasMoved |= old != control.Value;
		}
		else
		{
			control.Baseline = control.Value!.Value;
			control.SeenAtRest = See(control.Key, control.Value!.Value);
		}
	}

	private void ReadButton(Device device, LiveControl control, bool isPressed, Action<string> changed)
	{
		if (!isPressed)
		{
			control.IsUnsure = false;
		}
		else if (control.Value is null)
		{
			device.HasReported = true;
		}
		else if (control.Value == 0.0)
		{
			device.On.Add(control);
		}

		if (control.Value is { } old && old != 0.0 != isPressed)
		{
			_Buttons.Add((control, isPressed));
			changed(control.Group);
		}
		else if (control.Value is null && isPressed)
		{
			changed(control.Group);
		}

		Set(control, isPressed ? 1.0 : 0.0, changed);
	}

	/// <summary>
	/// A mouse has no position, only counts that go on and on. So its value is how fast it moves, from what was
	/// added since the message before. A mouse that rests sends nothing: see <see cref="LiveControl.MovedAt"/>.
	/// </summary>
	private void ReadMouseAxis(LiveControl control, double counts, bool isWheel, Action<string> changed)
	{
		var added = control.Value is null ? 0.0 : counts - control.Counts;
		control.Counts = counts;
		control.Value = Math.Clamp(added / (isWheel ? WheelNotch : FastMouse), -1.0, 1.0);
		if (added != 0.0)
		{
			control.MovedAt = clock.GetTimestamp();
		}

		// Also with the same value as before, because the part that shows it may have gone back to the center.
		changed(control.Key);
	}

	// A hat arrives as a whole. The lists have a row per direction.
	private void ReadHat(Device device, string group, int number, HatDirection? pushed, Action<string> changed)
	{
		if (!device.Hats.TryGetValue(number, out var hat))
		{
			device.Hats[number] = hat = new(group, number);
			foreach (var control in hat.All)
			{
				Add(control);
			}
		}

		// The direction it leaves, or all of them if it comes back to rest.
		foreach (var direction in hat.Directions)
		{
			direction.IsUnsure &= direction.Direction == pushed;
		}

		device.HasReported |= pushed is not null && hat.Whole.Value is null;
		if (hat.Read(pushed, (control, value) => Set(control, value, changed), turned => changed(turned.Key)) is { } used)
		{
			_Buttons.Add(used);
			if (used.IsPressed)
			{
				device.On.Add(used.Control);
			}

			changed(group);
		}
	}

	/// <summary>A whole hat as the lists call it: "Hat 1".</summary>
	internal static string HatOrigin(int number) => LiveHatControls.Origin(number);

	/// <param name="value">Null if it can't be worked out.</param>
	private void ReadComputed(LiveControl control, double? value, bool isNumber, Action<string> changed)
	{
		var isUnavailable = value is null;
		if (control.IsUnavailable != isUnavailable)
		{
			control.IsUnavailable = isUnavailable;
			changed(control.Key);
		}

		if (control.Value is null)
		{
			control.Baseline = value ?? 0.0;
		}

		Set(control, value, changed);
		// A number changes by itself all the time. Nobody has moved it.
		if (isNumber || value is not { } now || Math.Abs(now - control.Baseline) <= Moved)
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
		control.Ends = control.Axis is null ? null : _Ends.GetValueOrDefault(control.Key);
		return _ByKey[control.Key] = control;
	}

	private static void SetReported(LiveControl control, double? reported)
	{
		control.Reported = reported;
		if (reported is { } now)
		{
			control.ReportedTravel = control.ReportedTravel is var (min, max) ? (Math.Min(min, now), Math.Max(max, now)) : (now, now);
		}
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
			_MovedAt = clock.GetTimestamp();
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
		_MovedAt = clock.GetTimestamp();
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
}
