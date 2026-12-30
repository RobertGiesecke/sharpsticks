using System.Buffers;
using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>
/// The content of <c>controls</c> messages: what each axis and button of the profile's devices reports,
/// whether a route uses it or not. Of mouse, keyboard and programs only what the profile names, and of computed
/// sources only those that the runtime has. Only for the
/// reporter's thread, and it allocates nothing after the first message.
/// </summary>
internal sealed class TelemetryControls
{
	// The converters don't read them. Not JsonSerializerOptions.Default: that needs reflection, which the AOT build lacks.
	private static readonly JsonSerializerOptions _NoOptions = new();

	/// <summary>As a profile writes them, by <see cref="HatDirection"/>.</summary>
	private static readonly JsonEncodedText[] _Directions =
	[
		..Enum.GetValues<HatDirection>().Select(static direction => JsonEncodedText.Encode(JsonNamingPolicy.CamelCase.ConvertName(direction.ToString()))),
	];

	private sealed class Device
	{
		/// <summary>Null for mouse and keyboard.</summary>
		public JsonEncodedText? Alias { get; init; }

		public required ImmutableArray<RuntimeControl> Controls { get; init; }

		/// <summary>By control: its name as a profile writes it, as finished JSON.</summary>
		public required ImmutableArray<byte[]> Names { get; init; }

		/// <summary>The place of the first control in a frame. They follow each other there.</summary>
		public int Start { get; init; }

		/// <summary>Null for what the runtime reads itself.</summary>
		public JoystickReader? Reader { get; init; }

		public required ControlSample[] Now { get; init; }
		public required ControlSample[] Sent { get; init; }

		/// <summary>How often each button had gone down at the last message. See <see cref="RuntimeTraceFrame.ControlPresses"/>.</summary>
		public required int[] Presses { get; init; }
		public bool HasChanged;

		/// <summary>So that a device without one sends what it always did.</summary>
		public bool HasHats { get; init; }

		/// <summary>
		/// If it can be read. Its controls don't all have to agree: the one that is there now can lack some of those that
		/// the one before it had.
		/// </summary>
		public bool IsAvailable
		{
			get
			{
				foreach (ref readonly var sample in Now.AsSpan())
				{
					if (sample.IsAvailable)
					{
						return true;
					}
				}

				return false;
			}
		}
	}

	private readonly ImmutableArray<Device> _Joysticks;
	private readonly Device? _Mouse;
	private readonly Device? _Keyboard;
	private readonly Device? _Computed;
	private readonly Device? _Programs;
	private readonly ImmutableArray<(JsonEncodedText Program, JsonEncodedText Condition)> _ProgramNames;

	/// <summary>
	/// By id, with the control that has the value: in <see cref="_Computed"/>, or the button or program that a state
	/// stands for. Two ids can share one.
	/// </summary>
	private readonly ImmutableArray<(JsonEncodedText Id, Device Device, int Index)> _ComputedIds;

	private bool _IsFull = true;

	/// <param name="controls">The controls that the runtime reads.</param>
	/// <param name="aliases">The profile's devices by device id.</param>
	/// <param name="unusedDevices">The devices that the runtime doesn't read.</param>
	/// <param name="computed">The profile's ids of computed sources, and which controls have their values.</param>
	/// <param name="conditions">See <see cref="ITraceableRuntime.Conditions"/>.</param>
	public TelemetryControls(ImmutableArray<RuntimeControl> controls, ImmutableDictionary<int, string> aliases,
		ImmutableArray<JoystickDevice> unusedDevices, ImmutableArray<(string Id, RuntimeControl Control)> computed,
		ImmutableArray<IConditionSource> conditions)
	{
		_Computed = computed.Any(static source => IsComputed(source.Control.Kind)) ? Create(controls, static control => IsComputed(control.Kind)) : null;
		_Programs = Create(controls, control => control.Kind == RuntimeControlKind.Condition && conditions[control.Number] is ProcessCondition);
		_ProgramNames = _Programs is null
			? []
			:
			[
				.._Programs.Controls.Select(control => (ProcessCondition)conditions[control.Number])
					.Select(static program => (JsonEncodedText.Encode(program.ProcessName),
						JsonEncodedText.Encode(program.Kind == ProcessConditionKind.Running ? "running" : "focused"))),
			];
		_Joysticks =
		[
			..controls.Where(static control => IsJoystick(control.Kind))
				.Select(static control => control.DeviceId).Distinct()
				.Where(aliases.ContainsKey)
				.Select(id => Create(controls, control => IsJoystick(control.Kind) && control.DeviceId == id, aliases[id])!),
			..unusedDevices.Select(static device => new JoystickReader(device))
				.Where(static reader => !reader.Controls.IsEmpty)
				.Select(reader => Create(reader.Controls, static _ => true, aliases[reader.Controls[0].DeviceId], reader)!),
		];
		_Mouse = Create(controls, static control => control.Kind is RuntimeControlKind.MouseAxis or RuntimeControlKind.MouseButton);
		_Keyboard = Create(controls, static control => control.Kind == RuntimeControlKind.Key);
		HasReaders = _Joysticks.Any(static device => device.Reader is not null);
		var devices = Devices.ToArray();
		_ComputedIds =
		[
			..from source in computed
			from device in devices
			let index = device.Controls.IndexOf(source.Control)
			where index >= 0
			select (JsonEncodedText.Encode(source.Id), device, index),
		];
	}

	private IEnumerable<Device> Devices => _Joysticks.Concat(new[] { _Mouse, _Keyboard, _Computed, _Programs }.OfType<Device>());

	public bool IsEmpty => !Devices.Any();

	/// <summary>Whether there are devices that have to be asked, because the runtime doesn't read them.</summary>
	public bool HasReaders { get; }

	/// <summary>
	/// The last <see cref="Read(RuntimeTraceFrame)"/> gave a button as pressed that is up again, because it was down in
	/// between, or a hat as pushed. Reading once more, even the same frame, takes it back.
	/// </summary>
	public bool HasTaps { get; private set; }

	/// <summary>The next message has every control again.</summary>
	public void Restart() => _IsFull = true;

	/// <summary>Takes over a frame and asks the other devices.</summary>
	/// <returns>Whether there is something to send.</returns>
	public bool Read(RuntimeTraceFrame frame)
	{
		HasTaps = false;
		var hasChanged = _IsFull;
		foreach (var device in _Joysticks)
		{
			hasChanged |= Read(device, frame);
		}

		hasChanged |= _Mouse is not null && Read(_Mouse, frame);
		hasChanged |= _Keyboard is not null && Read(_Keyboard, frame);
		hasChanged |= _Computed is not null && Read(_Computed, frame);
		hasChanged |= _Programs is not null && Read(_Programs, frame);
		return hasChanged;
	}

	/// <summary>Writes what has changed since the last call into an open object.</summary>
	public void Write(Utf8JsonWriter json)
	{
		json.WriteBoolean("full"u8, _IsFull);
		json.WriteStartArray("devices"u8);
		foreach (var device in _Joysticks)
		{
			if (device.HasChanged)
			{
				json.WriteStartObject();
				json.WriteString("device"u8, device.Alias!.Value);
				json.WriteBoolean("available"u8, device.IsAvailable);
				WriteList(json, "axes"u8, device, RuntimeControlKind.Axis);
				WriteList(json, "buttons"u8, device, RuntimeControlKind.Button);
				if (device.HasHats)
				{
					WriteList(json, "hats"u8, device, RuntimeControlKind.Hat);
				}

				json.WriteEndObject();
			}
		}

		json.WriteEndArray();
		if (_Mouse is { HasChanged: true } mouse)
		{
			json.WriteStartObject("mouse"u8);
			json.WriteBoolean("available"u8, mouse.IsAvailable);
			WriteList(json, "axes"u8, mouse, RuntimeControlKind.MouseAxis);
			WriteList(json, "buttons"u8, mouse, RuntimeControlKind.MouseButton);
			json.WriteEndObject();
		}

		if (_Keyboard is { HasChanged: true } keyboard)
		{
			json.WriteStartObject("keyboard"u8);
			json.WriteBoolean("available"u8, keyboard.IsAvailable);
			WriteList(json, "keys"u8, keyboard, RuntimeControlKind.Key);
			json.WriteEndObject();
		}

		WriteComputed(json);
		if (_Programs is { HasChanged: true } programs)
		{
			WritePrograms(json, programs);
		}

		// Only now: a state can have the value of one of the controls above.
		foreach (var device in _Joysticks)
		{
			Keep(device);
		}

		Keep(_Mouse);
		Keep(_Keyboard);
		Keep(_Computed);
		Keep(_Programs);

		_IsFull = false;
	}

	private static bool IsJoystick(RuntimeControlKind kind) =>
		kind is RuntimeControlKind.Axis or RuntimeControlKind.Button or RuntimeControlKind.Hat;
	private static bool IsComputed(RuntimeControlKind kind) => kind is RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedButton;

	// Not like a device: each one is available or not by itself.
	private void WriteComputed(Utf8JsonWriter json)
	{
		var isStarted = false;
		foreach (var (id, device, index) in _ComputedIds)
		{
			var sample = device.Now[index];
			if (!_IsFull && sample == device.Sent[index])
			{
				continue;
			}

			if (!isStarted)
			{
				isStarted = true;
				json.WriteStartArray("computed"u8);
			}

			json.WriteStartObject();
			json.WriteString("source"u8, id);
			json.WriteBoolean("available"u8, sample.IsAvailable);
			if (sample.IsAvailable)
			{
				if (device.Controls[index].Kind == RuntimeControlKind.ComputedAxis)
				{
					json.WriteNumber("value"u8, sample.Position);
				}
				else
				{
					json.WriteBoolean("pressed"u8, sample.Value != 0);
				}
			}

			json.WriteEndObject();
		}

		if (isStarted)
		{
			json.WriteEndArray();
		}
	}

	/// <summary>The programs that routes, modes and states watch. The names are those of the profile's <c>process</c> sources.</summary>
	private void WritePrograms(Utf8JsonWriter json, Device device)
	{
		json.WriteStartArray("programs"u8);
		for (var index = 0; index < device.Controls.Length; index++)
		{
			if (!_IsFull && device.Now[index] == device.Sent[index])
			{
				continue;
			}

			json.WriteStartObject();
			json.WriteString("program"u8, _ProgramNames[index].Program);
			json.WriteString("condition"u8, _ProgramNames[index].Condition);
			json.WriteBoolean("active"u8, device.Now[index].Value != 0);
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	private static Device? Create(ImmutableArray<RuntimeControl> all, Func<RuntimeControl, bool> belongs, string? alias = null,
		JoystickReader? reader = null)
	{
		ImmutableArray<RuntimeControl> controls = [..all.Where(belongs)];
		return controls.IsEmpty
			? null
			: new()
			{
				Alias = alias is null ? null : JsonEncodedText.Encode(alias),
				Controls = controls,
				Names = [..controls.Select(NameOf)],
				Start = all.IndexOf(controls[0]),
				Reader = reader,
				HasHats = controls.Any(static control => control.Kind == RuntimeControlKind.Hat),
				Now = new ControlSample[controls.Length],
				Sent = new ControlSample[controls.Length],
				Presses = new int[controls.Length],
			};
	}

	private bool Read(Device device, RuntimeTraceFrame frame)
	{
		if (device.Reader is { } reader)
		{
			reader.Read(device.Now);
		}
		else
		{
			frame.Controls.AsSpan(device.Start, device.Now.Length).CopyTo(device.Now);
			var presses = frame.ControlPresses.Slice(device.Start, device.Now.Length);
			for (var index = 0; index < presses.Length; index++)
			{
				if (device.Now[index] is { Position: not 0 } moved)
				{
					// What isn't written isn't a change either.
					device.Now[index] = moved with { Position = Math.Round(moved.Position, TelemetryReporter.Decimals) };
				}

				// The first message only says how things are.
				if (presses[index] != device.Presses[index] && !_IsFull && device.Now[index] is { IsAvailable: true, Value: 0 })
				{
					device.Now[index] = new(true, device.Controls[index].Kind == RuntimeControlKind.Hat ? RuntimeTraceFrame.LastPushOf(presses[index]) : 1);
					HasTaps = true;
				}
			}

			presses.CopyTo(device.Presses);
		}

		return device.HasChanged = _IsFull || !device.Now.AsSpan().SequenceEqual(device.Sent);
	}

	private static void Keep(Device? device) => device?.Now.CopyTo(device.Sent, 0);

	private void WriteList(Utf8JsonWriter json, ReadOnlySpan<byte> name, Device device, RuntimeControlKind kind)
	{
		json.WriteStartArray(name);
		var count = device.IsAvailable ? device.Controls.Length : 0;
		for (var index = 0; index < count; index++)
		{
			var sample = device.Now[index];
			// One that isn't there is only named once, to take its value back.
			if (device.Controls[index].Kind != kind || (_IsFull ? !sample.IsAvailable : sample == device.Sent[index]))
			{
				continue;
			}

			json.WriteStartObject();
			json.WritePropertyName(kind switch
			{
				RuntimeControlKind.Axis or RuntimeControlKind.MouseAxis => "axis"u8,
				RuntimeControlKind.Key => "key"u8,
				RuntimeControlKind.Hat => "hat"u8,
				_ => "button"u8,
			});
			json.WriteRawValue(device.Names[index], skipInputValidation: true);
			switch (kind)
			{
				case RuntimeControlKind.Axis when !sample.IsAvailable:
					json.WriteNull("raw"u8);
					break;
				case RuntimeControlKind.Axis:
					json.WriteNumber("raw"u8, sample.Value);
					json.WriteNumber("rawMin"u8, sample.Min);
					json.WriteNumber("rawMax"u8, sample.Max);
					break;
				case RuntimeControlKind.MouseAxis:
					json.WriteNumber("raw"u8, sample.Value);
					break;
				// Null at rest.
				case RuntimeControlKind.Hat:
					if (JoystickControls.HatDirectionOf(sample.Value) is { } direction)
					{
						json.WriteString("direction"u8, _Directions[(int)direction]);
					}
					else
					{
						json.WriteNull("direction"u8);
					}

					break;
				default:
					json.WriteBoolean("pressed"u8, sample.Value != 0);
					break;
			}

			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	/// <summary>The name of any key, also of a media key, which is no control.</summary>
	internal static byte[] NameOf(Key key)
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var json = new Utf8JsonWriter(buffer))
		{
			new KeyJsonConverter().Write(json, key, _NoOptions);
		}

		return buffer.WrittenSpan.ToArray();
	}

	/// <summary>The name of a control as a profile writes it, as finished JSON.</summary>
	internal static byte[] NameOf(RuntimeControl control)
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var json = new Utf8JsonWriter(buffer))
		{
			switch (control.Kind)
			{
				case RuntimeControlKind.Axis:
					json.WriteStringValue(((Axis)control.Number).ToStringFast().ToLowerInvariant());
					break;
				case RuntimeControlKind.MouseAxis:
					json.WriteStringValue((MouseAxis)control.Number switch
					{
						MouseAxis.X => "x",
						MouseAxis.Y => "y",
						_ => "wheel",
					});
					break;
				case RuntimeControlKind.Button or RuntimeControlKind.Hat:
					json.WriteNumberValue(control.Number);
					break;
				// Not through the serializer: that one indents, and a message is one line.
				case RuntimeControlKind.MouseButton:
					new MouseButtonJsonConverter().Write(json, new(control.Number), _NoOptions);
					break;
				// They have ids or programs instead.
				case RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedButton or RuntimeControlKind.Condition:
					json.WriteNullValue();
					break;
				default:
					new KeyJsonConverter().Write(json, Key.FromKeyboard(control.Number), _NoOptions);
					break;
			}
		}

		return buffer.WrittenSpan.ToArray();
	}
}
