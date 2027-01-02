using System.Buffers;
using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>The messages of listening as the editor gets them (library design, section 7).</summary>
public static class ListenMessages
{
	public const string ListeningType = "listen.listening";
	public const string CandidateType = "listen.candidate";
	public const string EndedType = "listen.ended";

	/// <summary>Somebody asked for the end.</summary>
	public const string Stopped = "stopped";

	/// <summary>The devices can't be read anymore.</summary>
	public const string Failed = "failed";

	/// <summary>What listen.start accepts if it doesn't say.</summary>
	public static ImmutableArray<RuntimeControlKind> Usual { get; } = [RuntimeControlKind.Button, RuntimeControlKind.Hat, RuntimeControlKind.Axis];

	/// <summary>
	/// One direction of a hat as a control that is listened for. Each of the eight is one of its own: a hat pushed
	/// diagonally is that diagonal, and not the two directions beside it.
	/// </summary>
	/// <param name="device">The number of the device.</param>
	/// <param name="hat">From 1.</param>
	/// <param name="direction">Where it is pushed.</param>
	public static RuntimeControl HatControl(int device, int hat, HatDirection direction) => new(RuntimeControlKind.Hat, device, hat * 8 + (int)direction);

	/// <summary>The hat and the direction of a control from <see cref="HatControl"/>.</summary>
	public static (int Hat, HatDirection Direction) HatOf(RuntimeControl control) => (control.Number / 8, (HatDirection)(control.Number % 8));

	private static readonly (string Name, RuntimeControlKind? Kind)[] _Kinds =
	[
		("button", RuntimeControlKind.Button),
		("hat", RuntimeControlKind.Hat),
		("axis", RuntimeControlKind.Axis),
		("key", RuntimeControlKind.Key),
		("mouseButton", RuntimeControlKind.MouseButton),
		("mouseAxis", RuntimeControlKind.MouseAxis),
	];

	/// <summary>The kinds that the names of <c>accept</c> stand for. Null if one of them is unknown.</summary>
	public static ImmutableArray<RuntimeControlKind>? Kinds(IEnumerable<string?> names)
	{
		var kinds = ImmutableArray.CreateBuilder<RuntimeControlKind>();
		foreach (var name in names)
		{
			var at = Array.FindIndex(_Kinds, entry => entry.Name == name);
			if (at < 0)
			{
				return null;
			}

			if (_Kinds[at].Kind is { } kind && !kinds.Contains(kind))
			{
				kinds.Add(kind);
			}
		}

		return kinds.ToImmutable();
	}

	public static string NameOf(RuntimeControlKind kind) => _Kinds.First(entry => entry.Kind == kind).Name;

	/// <summary>A round has begun: where the axes are is being looked at, and from now on a press counts.</summary>
	/// <param name="round">Which one.</param>
	/// <param name="system">A key of <see cref="DeviceDto.Identities"/>.</param>
	/// <param name="devices">Everything that is listened to, and the virtual devices that are left out.</param>
	public static string Listening(int round, string system, ImmutableArray<ConnectedDevice> devices) => Write(ListeningType, json =>
	{
		json.WriteNumber("round", round);
		json.WriteString("system", system);
		json.WriteStartArray("devices");
		foreach (var device in devices)
		{
			JsonSerializer.Serialize(json, device, DeviceListJsonContext.Default.ConnectedDevice);
		}

		json.WriteEndArray();
	});

	/// <param name="candidate">What the control did.</param>
	/// <param name="device">Its device. Null for mouse and keyboard.</param>
	public static string Candidate(ListenCandidate candidate, ConnectedDevice? device) => Write(CandidateType, json =>
	{
		json.WriteNumber("round", candidate.Round);
		json.WriteNumber("candidate", candidate.Number);
		if (device is not null)
		{
			json.WriteStartObject("device");
			json.WriteNumber("number", device.Number);
			json.WriteString("productName", device.ProductName);
			if (device.ProductGuid is { } product)
			{
				json.WriteString("productGuid", product);
			}

			if (device.InstanceGuid is { } instance)
			{
				json.WriteString("instanceGuid", instance);
			}

			json.WriteEndObject();
		}

		var kind = candidate.Control.Kind;
		json.WriteStartObject("control");
		json.WriteString("kind", NameOf(kind));
		if (kind == RuntimeControlKind.Hat)
		{
			var (hat, direction) = HatOf(candidate.Control);
			json.WriteNumber("hat", hat);
			json.WriteString("direction", HatDto.Key(direction));
		}
		else
		{
			json.WritePropertyName(kind switch
			{
				RuntimeControlKind.Axis or RuntimeControlKind.MouseAxis => "axis",
				RuntimeControlKind.Key => "key",
				_ => "button",
			});
			WriteName(json, candidate.Control);
		}

		json.WriteEndObject();
		if (candidate.Travel is { } travel)
		{
			json.WriteNumber("travel", Math.Round(travel, 3));
		}
		else if (candidate.Counts is { } counts)
		{
			json.WriteNumber("counts", counts);
		}
		else
		{
			json.WriteBoolean("held", candidate.Held);
			json.WriteNumber("presses", candidate.Presses);
			if (candidate.Unsure)
			{
				json.WriteBoolean("unsure", true);
			}

			if (candidate.ReleasedAt is { } released)
			{
				json.WriteNumber("released", Math.Round(released.TotalMilliseconds, 1));
			}
		}

		json.WriteNumber("t", Math.Round(candidate.At.TotalMilliseconds, 1));
	});

	/// <summary>As a profile writes it.</summary>
	private static void WriteName(Utf8JsonWriter json, RuntimeControl control)
	{
		switch (control.Kind)
		{
			case RuntimeControlKind.Axis:
				json.WriteStringValue(ControlNames.Of((Axis)control.Number));
				break;
			case RuntimeControlKind.MouseAxis:
				json.WriteStringValue(ControlNames.Of((MouseAxis)control.Number));
				break;
			case RuntimeControlKind.Button:
				json.WriteNumberValue(control.Number);
				break;
			case RuntimeControlKind.MouseButton:
				new MouseButtonJsonConverter().Write(json, new(control.Number), _NoOptions);
				break;
			default:
				new KeyJsonConverter().Write(json, Key.FromKeyboard(control.Number), _NoOptions);
				break;
		}
	}

	/// <param name="reason"><see cref="Stopped"/> or <see cref="Failed"/>.</param>
	/// <param name="message">Why it failed, for the user.</param>
	public static string Ended(string reason, string? message = null) => Write(EndedType, json =>
	{
		json.WriteString("reason", reason);
		if (message is not null)
		{
			json.WriteString("message", message);
		}
	});

	/// <summary>Reads a <c>listen.listening</c> message.</summary>
	/// <exception cref="JsonException">It is something else.</exception>
	public static (int Round, DeviceList Devices) ReadListening(JsonElement message) => (message.GetProperty("round").GetInt32(), new()
	{
		System = message.GetProperty("system").GetString() ?? throw new JsonException("The system is missing."),
		Devices =
		[
			..message.GetProperty("devices").EnumerateArray()
				.Select(static device => device.Deserialize(DeviceListJsonContext.Default.ConnectedDevice) ?? throw new JsonException("A device is missing.")),
		],
	});

	/// <summary>Reads a <c>listen.candidate</c> message. The device of its control is the number in the list of <c>listen.listening</c>.</summary>
	/// <exception cref="JsonException">It is something else.</exception>
	public static ListenCandidate ReadCandidate(JsonElement message)
	{
		try
		{
			var control = message.GetProperty("control");
			var name = control.GetProperty("kind").GetString();
			var kind = _Kinds.FirstOrDefault(entry => entry.Name == name).Kind ?? throw new JsonException($"There is no control of the kind '{name}'.");
			var device = message.TryGetProperty("device", out var about) ? about.GetProperty("number").GetInt32() : 0;
			var number = kind switch
			{
				RuntimeControlKind.Axis => Enum.TryParse<Axis>(control.GetProperty("axis").GetString(), ignoreCase: true, out var axis)
					? (int)axis
					: throw new JsonException("There is no such axis."),
				RuntimeControlKind.MouseAxis => control.GetProperty("axis").GetString() switch
				{
					"x" => (int)MouseAxis.X,
					"y" => (int)MouseAxis.Y,
					_ => (int)MouseAxis.Wheel,
				},
				RuntimeControlKind.Button => control.GetProperty("button").GetInt32(),
				RuntimeControlKind.Hat => HatDto.TryParseDirection(control.GetProperty("direction").GetString() ?? string.Empty, out var direction)
					? HatControl(0, control.GetProperty("hat").GetInt32(), direction).Number
					: throw new JsonException("There is no such direction of a hat."),
				RuntimeControlKind.MouseButton => Read(control.GetProperty("button"), new MouseButtonJsonConverter()).Index,
				_ => Read(control.GetProperty("key"), new KeyJsonConverter()).Usage,
			};
			return new(message.GetProperty("round").GetInt32(), message.GetProperty("candidate").GetInt32(), new(kind, device, number))
			{
				Travel = message.TryGetProperty("travel", out var travel) ? travel.GetDouble() : null,
				Counts = message.TryGetProperty("counts", out var counts) ? counts.GetInt64() : null,
				Held = message.TryGetProperty("held", out var held) && held.GetBoolean(),
				Presses = message.TryGetProperty("presses", out var presses) ? presses.GetInt32() : 0,
				Unsure = message.TryGetProperty("unsure", out var unsure) && unsure.GetBoolean(),
				At = TimeSpan.FromMilliseconds(message.GetProperty("t").GetDouble()),
				ReleasedAt = message.TryGetProperty("released", out var released) ? TimeSpan.FromMilliseconds(released.GetDouble()) : null,
			};
		}
		catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
		{
			throw new JsonException("The message is no candidate.", exception);
		}
	}

	private static T Read<T>(JsonElement element, JsonConverter<T> converter)
	{
		var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(element.GetRawText()));
		reader.Read();
		return converter.Read(ref reader, typeof(T), _NoOptions)!;
	}

	// The converters don't read them. Not JsonSerializerOptions.Default: that needs reflection, which the AOT build lacks.
	private static readonly JsonSerializerOptions _NoOptions = new();

	private static string Write(string type, Action<Utf8JsonWriter> write)
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var json = new Utf8JsonWriter(buffer))
		{
			json.WriteStartObject();
			json.WriteString("type", type);
			write(json);
			json.WriteEndObject();
		}

		return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
	}
}

/// <summary>
/// Reads every connected device and says which controls somebody uses (library design, "Listen rules"). It
/// has devices of its own: a running profile disposes the ones it doesn't need, and two readers of one
/// handle would take each other's wake-ups. Somebody has to call <see cref="Poll"/> a few hundred times a second.
/// </summary>
public sealed class ListenLoop
{
	/// <summary>All that a <see cref="JoystickState"/> has room for.</summary>
	private const int MaxButtons = 128;

	private sealed class Stick
	{
		public required JoystickDevice Device { get; init; }
		public required int Number { get; init; }
		public required ImmutableArray<AxisBinding> Axes { get; init; }
		public JoystickState Last;
		public bool HasLast;

		/// <summary>What it says is where its controls are. Not reset with a round.</summary>
		public bool HasReported;

		/// <summary>What was said before its first report.</summary>
		public JoystickState? Silence;
	}

	private readonly string _System;
	private readonly List<ConnectedDevice> _Devices = [];
	private readonly List<Stick> _Sticks = [];
	private int _Numbers;
	private readonly MouseDevice? _Mouse;
	private readonly KeyboardDevice? _Keyboard;
	private readonly ListenDetector _Detector;
	private readonly List<ListenCandidate> _Due = [];
	private MouseState? _LastMouse;
	private KeyboardState? _LastKeys;

	/// <param name="system">A key of <see cref="DeviceDto.Identities"/>: the system these devices are on.</param>
	/// <param name="devices">Every joystick. The input sides of virtual output devices are listed and not read.</param>
	/// <param name="mouse">Null if it isn't wanted or the system has none.</param>
	/// <param name="keyboard">Null if it isn't wanted or the system has none.</param>
	/// <param name="accept">The kinds of controls that are wanted.</param>
	public ListenLoop(string system, IReadOnlyList<JoystickDevice> devices, MouseDevice? mouse, KeyboardDevice? keyboard, IEnumerable<RuntimeControlKind> accept)
	{
		_System = system;
		_Detector = new(accept);
		foreach (var device in devices)
		{
			Add(device);
		}

		_Mouse = _Detector.Accepts(RuntimeControlKind.MouseButton) || _Detector.Accepts(RuntimeControlKind.MouseAxis) ? mouse : null;
		_Keyboard = _Detector.Accepts(RuntimeControlKind.Key) ? keyboard : null;
	}

	public ImmutableArray<ConnectedDevice> Devices => [.._Devices];

	/// <summary>
	/// Keeps the devices in step with what is plugged in: called before each look, with the clock of the loop, on the
	/// thread that reads. True if it has added or removed one, which is then said to the page.
	/// </summary>
	public Func<TimeSpan, bool>? Plugs { get; set; }

	/// <summary>
	/// A device that was plugged in is listened to from now on. It gets a number that no device had before, so what
	/// was said about the others stays true. What is down on it now has to be let go first.
	/// </summary>
	public void Add(JoystickDevice device)
	{
		var number = _Numbers++;
		_Devices.Add(new()
		{
			ProductName = device.Name,
			InstanceName = device.InstanceName.Length > 0 && device.InstanceName != device.Name ? device.InstanceName : null,
			ProductGuid = device.ProductGuid == Guid.Empty ? null : device.ProductGuid,
			InstanceGuid = device.InstanceGuid == Guid.Empty ? null : device.InstanceGuid,
			Axes = device.PhysicalAxes,
			ButtonCount = (int)device.Capabilities.NumButtons,
			Number = number,
			VirtualOutput = IsVirtualOutput(device),
		});
		//TODO: Listen to the virtual sticks of other programs that the profile has as inputs, as soon as the loop is told which ones those are.
		if (!IsVirtualOutput(device))
		{
			_Sticks.Add(new()
			{
				Device = device,
				Number = number,
				HasReported = !device.StartsSilent,
				// Unsigned, because reading a signed value makes some devices guess and remember how they are centred.
				Axes = [..device.PhysicalAxes.Select(axis => new AxisBinding(device.DeviceId, axis, AxisMode.Unsigned))],
			});
		}
	}

	/// <summary>A device that was pulled out is not read any more, and not listed. Its number is not given again.</summary>
	/// <returns>The number it had, or null if it isn't one of these.</returns>
	public int? Remove(JoystickDevice device)
	{
		// The input sides of virtual outputs are listed and not read, so they are only known by what they are.
		var number = _Sticks.FirstOrDefault(stick => ReferenceEquals(stick.Device, device))?.Number
		             ?? _Devices.Where(known => known.VirtualOutput && known.ProductName == device.Name && known.InstanceGuid == (device.InstanceGuid == Guid.Empty ? null : device.InstanceGuid))
			             .Select(static known => (int?)known.Number).FirstOrDefault();
		if (number is { } gone)
		{
			_Sticks.RemoveAll(stick => stick.Number == gone);
			_Devices.RemoveAll(known => known.Number == gone);
		}

		return number;
	}

	/// <summary>Says again what is listened to, in the round that goes on, after devices have come or gone.</summary>
	/// <param name="now">The clock of <see cref="Restart"/>.</param>
	/// <param name="send">Gets the message.</param>
	public void Announce(TimeSpan now, Action<string> send)
	{
		// As in Restart: what is down on a new device at this moment has to be let go first, and a press after the
		// message counts. Looking only after the message would take such a press for one that was down before.
		Look(now);
		send(ListenMessages.Listening(_Detector.Round, _System, Devices));
	}

	/// <summary>
	/// Whether a joystick is the input side of a vJoy or uinput device. Otherwise the outputs of the running
	/// profile would be found, each time a route moves them.
	/// </summary>
	public static bool IsVirtualOutput(JoystickDevice device) =>
		VirtualOutputProducts.IsVirtualOutput(device.ProductGuid) || device.Name.StartsWith("vJoy", StringComparison.OrdinalIgnoreCase);

	/// <summary>Forgets what was found and begins a round.</summary>
	/// <param name="now">Any clock that only goes forward.</param>
	/// <param name="send">Gets the message that says so.</param>
	public void Restart(TimeSpan now, Action<string> send)
	{
		_Detector.Restart(now);
		foreach (var stick in _Sticks)
		{
			stick.HasLast = false;
		}

		(_LastMouse, _LastKeys) = (null, null);

		// What is down at this moment has to be let go first. A press after the message counts.
		Look(now);
		send(ListenMessages.Listening(_Detector.Round, _System, Devices));
	}

	/// <summary>Reads everything once and sends what is new.</summary>
	/// <param name="now">The clock of <see cref="Restart"/>.</param>
	/// <param name="send">Gets whole <c>listen.candidate</c> messages.</param>
	public void Poll(TimeSpan now, Action<string> send)
	{
		Look(now);
		_Due.Clear();
		_Detector.Collect(now, _Due);
		foreach (var candidate in _Due)
		{
			if (candidate.Control.Kind is not (RuntimeControlKind.Axis or RuntimeControlKind.Button or RuntimeControlKind.Hat))
			{
				send(ListenMessages.Candidate(candidate, null));
			}
			else if (_Devices.FirstOrDefault(known => known.Number == candidate.Control.DeviceId) is { } device)
			{
				// Not what a device still had to say when it was pulled out.
				send(ListenMessages.Candidate(candidate, device));
			}
		}
	}

	private void Look(TimeSpan now)
	{
		foreach (var stick in _Sticks)
		{
			// One that can't be read now may be back in a moment.
			if (stick.Device.TryReadState(out var state, out _))
			{
				Read(stick, in state, now);
			}
		}

		if (_Mouse is not null && _Mouse.TryReadState(out var mouse, out _))
		{
			Read(mouse, now);
		}

		if (_Keyboard is not null && _Keyboard.TryReadState(out var keys, out _))
		{
			Read(keys, now);
		}
	}

	/// <summary>Notices the first report of a device that said nothing true before.</summary>
	/// <returns>Whether this is it, and what is on in it can have been on before.</returns>
	private static bool IsFirstReport(Stick stick, in JoystickState state)
	{
		if (stick.HasReported)
		{
			return false;
		}

		if (stick.Silence is not { } silence)
		{
			// Something is on at the first look: it has reported already.
			stick.Silence = state;
			stick.HasReported = state.ButtonBitsLow != 0 || state.ButtonBitsHigh != 0 || state.Hats != default;
			return false;
		}

		return stick.HasReported = state != silence;
	}

	private void Read(Stick stick, in JoystickState state, TimeSpan now)
	{
		var isFirst = IsFirstReport(stick, in state) && stick.HasLast;
		if (_Detector.Accepts(RuntimeControlKind.Axis))
		{
			foreach (var binding in stick.Axes)
			{
				var sample = stick.Device.ReadAxisDebugSample(in state, binding);
				if (isFirst)
				{
					_Detector.Measure(new(RuntimeControlKind.Axis, stick.Number, (int)binding.Axis), now);
				}

				if (sample.RangeMax > sample.RangeMin)
				{
					_Detector.Axis(new(RuntimeControlKind.Axis, stick.Number, (int)binding.Axis),
						Math.Clamp(((double)sample.RawValue - sample.RangeMin) / ((double)sample.RangeMax - sample.RangeMin), 0.0, 1.0), now);
				}
			}
		}

		if (_Detector.Accepts(RuntimeControlKind.Hat))
		{
			// The place a hat is pushed to is what was used: a diagonal is a control of its own (vote 18).
			var hats = (int)Math.Min(stick.Device.Capabilities.NumPovs, HatStates.MaxHats);
			for (var hat = 1; hat <= hats; hat++)
			{
				var pushed = state.Hats[hat];
				if (!stick.HasLast)
				{
					if (pushed is { } held)
					{
						_Detector.Held(ListenMessages.HatControl(stick.Number, hat, held));
					}
				}
				else if (stick.Last.Hats[hat] is var before && before != pushed)
				{
					if (before is { } left)
					{
						_Detector.Button(ListenMessages.HatControl(stick.Number, hat, left), false, now);
					}

					if (pushed is { } entered && isFirst)
					{
						_Detector.Unsure(ListenMessages.HatControl(stick.Number, hat, entered), now);
					}
					else if (pushed is { } used)
					{
						_Detector.Button(ListenMessages.HatControl(stick.Number, hat, used), true, now);
					}
				}
			}
		}

		if (_Detector.Accepts(RuntimeControlKind.Button))
		{
			var count = (int)Math.Min(stick.Device.Capabilities.NumButtons, MaxButtons);
			Buttons(RuntimeControlKind.Button, stick.Number, stick.HasLast ? stick.Last.ButtonBitsLow : null, state.ButtonBitsLow, 1, count, now, isFirst);
			Buttons(RuntimeControlKind.Button, stick.Number, stick.HasLast ? stick.Last.ButtonBitsHigh : null, state.ButtonBitsHigh, 65, count, now, isFirst);
		}

		(stick.Last, stick.HasLast) = (state, true);
	}

	private void Read(MouseState mouse, TimeSpan now)
	{
		if (_Detector.Accepts(RuntimeControlKind.MouseButton))
		{
			Buttons(RuntimeControlKind.MouseButton, 0, _LastMouse?.Buttons, mouse.Buttons, 1, 64, now);
		}

		if (_Detector.Accepts(RuntimeControlKind.MouseAxis))
		{
			_Detector.Counts(new(RuntimeControlKind.MouseAxis, 0, (int)MouseAxis.X), mouse.X, now);
			_Detector.Counts(new(RuntimeControlKind.MouseAxis, 0, (int)MouseAxis.Y), mouse.Y, now);
			_Detector.Counts(new(RuntimeControlKind.MouseAxis, 0, (int)MouseAxis.Wheel), mouse.Wheel, now);
		}

		_LastMouse = mouse;
	}

	private void Read(KeyboardState keys, TimeSpan now)
	{
		if (_LastKeys == keys)
		{
			return;
		}

		for (var usage = 0; usage < KeyboardState.KeyCount; usage++)
		{
			var isDown = keys.IsKeyDown(usage);
			if (_LastKeys is not { } last)
			{
				if (isDown)
				{
					_Detector.Held(new(RuntimeControlKind.Key, 0, usage));
				}
			}
			else if (isDown != last.IsKeyDown(usage))
			{
				_Detector.Button(new(RuntimeControlKind.Key, 0, usage), isDown, now);
			}
		}

		_LastKeys = keys;
	}

	/// <param name="kind">What the bits are.</param>
	/// <param name="device">The place of their device.</param>
	/// <param name="before">Null at the first look of a round: what is down then has to be let go first.</param>
	/// <param name="bits">One for each button that is down.</param>
	/// <param name="first">The number of the button of the lowest bit.</param>
	/// <param name="count">The device has no buttons above this number.</param>
	/// <param name="now">The clock.</param>
	/// <param name="isFirst">See <see cref="IsFirstReport"/>.</param>
	private void Buttons(RuntimeControlKind kind, int device, ulong? before, ulong bits, int first, int count, TimeSpan now, bool isFirst = false)
	{
		var changed = before is { } last ? last ^ bits : bits;
		while (changed != 0)
		{
			var index = System.Numerics.BitOperations.TrailingZeroCount(changed);
			changed &= changed - 1;
			var number = first + index;
			if (number > count)
			{
				break;
			}

			var control = new RuntimeControl(kind, device, number);
			if (before is null)
			{
				_Detector.Held(control);
			}
			else if (isFirst && (bits >> index & 1) != 0)
			{
				_Detector.Unsure(control, now);
			}
			else
			{
				_Detector.Button(control, (bits >> index & 1) != 0, now);
			}
		}
	}
}

/// <summary>
/// Runs a <see cref="ListenLoop"/> until it is told to stop: by a call, or by a line of text. Such lines are
/// "restart" and "stop"; the end of the text stops it too, so that a child process ends with its parent.
/// </summary>
/// <param name="send">Gets every message. Called on the thread of <see cref="Run"/> only.</param>
/// <param name="pause">How long to sleep between two looks.</param>
public sealed class ListenPump(Action<string> send, TimeSpan? pause = null)
{
	public const string RestartLine = "restart";
	public const string StopLine = "stop";

	/// <summary>How long it sleeps between two looks. Windows makes about 15 ms of it unless something asks for a finer clock.</summary>
	public static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(4);

	private readonly ManualResetEventSlim _Ended = new();
	private int _Restarts;

	/// <summary>The next look begins a new round.</summary>
	public void Restart() => Interlocked.Increment(ref _Restarts);

	public void Stop() => _Ended.Set();

	/// <summary>Does what the lines of a text say, on a thread of its own.</summary>
	public void Follow(TextReader commands) => new Thread(() =>
	{
		try
		{
			while (commands.ReadLine() is { } line)
			{
				if (line == RestartLine)
				{
					Restart();
				}
				else if (line == StopLine)
				{
					break;
				}
			}
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException)
		{
		}

		Stop();
	}) { IsBackground = true, Name = "listen commands" }.Start();

	/// <summary>Returns after <see cref="Stop"/>.</summary>
	/// <param name="loop">What it reads.</param>
	public void Run(ListenLoop loop)
	{
		var clock = System.Diagnostics.Stopwatch.StartNew();
		loop.Restart(clock.Elapsed, send);
		while (!_Ended.Wait(pause ?? Pause))
		{
			if (Interlocked.Exchange(ref _Restarts, 0) > 0)
			{
				loop.Restart(clock.Elapsed, send);
			}

			if (loop.Plugs?.Invoke(clock.Elapsed) == true)
			{
				loop.Announce(clock.Elapsed, send);
			}

			loop.Poll(clock.Elapsed, send);
		}
	}
}

/// <summary>
/// Listens in this process, on a thread for each receiver. For devices that only this listener reads: simulated
/// ones, and the real ones in a process that does nothing else.
/// </summary>
/// <param name="open">Opens everything anew for the kinds that are wanted, but no ignored device. The second part closes it again.</param>
public sealed class LocalListener(Func<ImmutableArray<RuntimeControlKind>, IgnoredHardware?, (ListenLoop Loop, Action Close)> open) : IInputListener, IDisposable
{
	private readonly Lock _Gate = new();
	private readonly Dictionary<object, ListenPump> _Pumps = new(ReferenceEqualityComparer.Instance);

	public void Start(object receiver, ImmutableArray<RuntimeControlKind> accept, Action<string> send, IgnoredHardware? ignored = null)
	{
		Stop(receiver);
		ListenPump? pump = null;
		var thread = new Thread(() =>
		{
			Action? close = null;
			try
			{
				(var loop, close) = open(accept, ignored);
				lock (_Gate)
				{
					// Stopped before the devices were open.
					if (!_Pumps.TryGetValue(receiver, out var current) || current != pump)
					{
						return;
					}
				}

				pump!.Run(loop);
			}
			// Everything ends up here on purpose: nobody waits for this thread, and the page has to hear of it.
			catch (Exception exception)
			{
				bool isCurrent;
				lock (_Gate)
				{
					isCurrent = _Pumps.TryGetValue(receiver, out var current) && current == pump && _Pumps.Remove(receiver);
				}

				if (isCurrent)
				{
					send(ListenMessages.Ended(ListenMessages.Failed, exception.Message));
				}
			}
			finally
			{
				close?.Invoke();
			}
		}) { IsBackground = true, Name = "listen" };
		pump = new(send);
		lock (_Gate)
		{
			_Pumps[receiver] = pump;
		}

		thread.Start();
	}

	public bool Restart(object receiver)
	{
		lock (_Gate)
		{
			if (!_Pumps.TryGetValue(receiver, out var pump))
			{
				return false;
			}

			pump.Restart();
			return true;
		}
	}

	public bool Stop(object receiver)
	{
		lock (_Gate)
		{
			if (!_Pumps.Remove(receiver, out var pump))
			{
				return false;
			}

			pump.Stop();
			return true;
		}
	}

	public void Dispose()
	{
		lock (_Gate)
		{
			foreach (var pump in _Pumps.Values)
			{
				pump.Stop();
			}

			_Pumps.Clear();
		}
	}
}
