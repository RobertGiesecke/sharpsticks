using System.Diagnostics.CodeAnalysis;
using Collections.Pooled;

namespace SharpSticks.Profiles;

/// <summary>Where the controls of the simulated devices are. Everything not set is at rest.</summary>
internal sealed class SimulatedControls : ITimeSource
{
	private readonly Dictionary<(string Device, Axis Axis), double> _Axes = [];
	private readonly HashSet<(string Device, int Button)> _Buttons = [];
	private readonly Dictionary<string, HatStates> _Hats = [];
	private readonly HashSet<(string Program, ProcessConditionKind Kind)> _Programs = [];

	// The mouse counts whole steps. What is left over goes into the next movement.
	private readonly double[] _Rest = new double[3];

	/// <summary>In ticks. Only moves when somebody moves it, so nothing depends on how fast this PC is.</summary>
	public long Now { get; set; }

	public long Frequency => TimeSpan.TicksPerSecond;
	public long GetTimestamp() => Now;

	public MouseState Mouse { get; private set; }
	public KeyboardState Keyboard { get; private set; }

	public double? Axis(string device, Axis axis) => _Axes.TryGetValue((ProfileIds.Normalize(device), axis), out var position) ? position : null;

	/// <param name="device">Alias of the device.</param>
	/// <param name="axis">Which axis.</param>
	/// <param name="position">-1 to 1 over the whole travel, whatever a source makes of it.</param>
	public void SetAxis(string device, Axis axis, double position) => _Axes[(ProfileIds.Normalize(device), axis)] = Math.Clamp(position, -1.0, 1.0);

	public (ulong Low, ulong High) Buttons(string device)
	{
		ulong low = 0, high = 0;
		foreach (var (owner, button) in _Buttons)
		{
			if (owner != ProfileIds.Normalize(device))
			{
				continue;
			}

			if (button <= 64)
			{
				low |= 1UL << (button - 1);
			}
			else
			{
				high |= 1UL << (button - 65);
			}
		}

		return (low, high);
	}

	public HatStates Hats(string device) => _Hats.GetValueOrDefault(ProfileIds.Normalize(device));

	/// <param name="device">Alias of the device.</param>
	/// <param name="hat">From 1.</param>
	/// <param name="direction">Null lets it go.</param>
	public void SetHat(string device, int hat, HatDirection? direction) =>
		_Hats[ProfileIds.Normalize(device)] = Hats(device).With(hat, direction);

	public void SetButton(string device, int button, bool isPressed) => Set(_Buttons, (ProfileIds.Normalize(device), button), isPressed);
	public void SetKey(Key key, bool isPressed) => Keyboard = Keyboard.WithKey(key.Usage, isPressed);
	public void SetMouseButton(MouseButton button, bool isPressed) => Mouse = Mouse.WithButton(button, isPressed);

	public bool IsActive(ProcessCondition condition) => _Programs.Contains((Name(condition.ProcessName), condition.Kind));
	public void SetProgram(string program, ProcessConditionKind kind, bool isActive) => Set(_Programs, (Name(program), kind), isActive);

	public void MoveMouse(MouseAxis axis, double counts)
	{
		var sum = _Rest[(int)axis] + counts;
		var whole = (long)Math.Clamp(Math.Round(sum), int.MinValue, int.MaxValue);
		_Rest[(int)axis] = Math.Clamp(sum - whole, -1.0, 1.0);
		Mouse = axis switch
		{
			MouseAxis.X => Mouse with { X = Mouse.X + whole },
			MouseAxis.Y => Mouse with { Y = Mouse.Y + whole },
			_ => Mouse with { Wheel = Mouse.Wheel + whole },
		};
	}

	private static string Name(string program)
	{
		var name = program.Trim().ToUpperInvariant();
		return name.EndsWith(".EXE", StringComparison.Ordinal) ? name[..^4] : name;
	}

	private static void Set<T>(HashSet<T> all, T item, bool isIn)
	{
		if (isIn)
		{
			all.Add(item);
		}
		else
		{
			all.Remove(item);
		}
	}
}

internal sealed class SimulatedInput : JoystickDevice
{
	internal static readonly ManualResetEvent Never = new(false);

	private const int Range = 32767;
	private const uint ButtonCount = 128;
	private readonly string _Alias;
	private readonly DeviceDto _Device;
	private readonly SimulatedControls _Controls;

	[SetsRequiredMembers]
	public SimulatedInput(int deviceId, string alias, DeviceDto device, SimulatedControls controls)
	{
		(_Alias, _Device, _Controls) = (alias, device, controls);
		DeviceId = deviceId;
		Name = InstanceName = device.Name ?? string.Empty;
		InstanceGuid = ProductGuid = Guid.Empty;
		PhysicalAxes = [Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz, Axis.Slider1, Axis.Slider2];
		Capabilities = new((uint)PhysicalAxes.Length, ButtonCount, HatStates.MaxHats);
		DataAvailable = Never;
	}

	public override bool TryReadState(out JoystickState state, out string? error)
	{
		var (low, high) = _Controls.Buttons(_Alias);
		state = new(At(Axis.X), At(Axis.Y), At(Axis.Z), At(Axis.Rx), At(Axis.Ry), At(Axis.Rz), At(Axis.Slider1), At(Axis.Slider2), low, high) { Hats = _Controls.Hats(_Alias) };
		error = null;
		return true;

		int At(Axis axis) => (int)Math.Round(Position(axis) * Range);
	}

	public override double ReadNormalizedAxisValue(in JoystickState state, AxisBinding binding) =>
		ReadAxisDebugSample(state, binding).NormalizedValue;

	public override AxisDebugSample ReadAxisDebugSample(in JoystickState state, AxisBinding binding)
	{
		var value = AxisArithmetic.Read(AxisArithmetic.FromTravel(Position(binding.Axis), binding.Mode), binding);
		return new(state.GetAxisValue(binding.Axis), -Range, Range, value, AxisDecoderKind.NativeSigned);
	}

	private double Position(Axis axis) => _Controls.Axis(_Alias, axis) ?? AxisReading.Entry(_Device, axis)?.Neutral switch
	{
		{ Kind: NeutralKind.Min } => -1,
		{ Kind: NeutralKind.Max } => 1,
		{ Kind: NeutralKind.Value, Value: { } value } => value,
		_ => 0,
	};
}

/// <summary>Writes down what would be sent, as the macro steps that do the same.</summary>
internal sealed class SimulatedSink(ImmutableSortedDictionary<string, OutputDto>? outputs) : IInputSynthesizer
{
	private readonly List<MacroActionDto> _Sent = [];
	private readonly HashSet<(uint Device, int Button)> _Down = [];

	private readonly Dictionary<(uint Device, int Hat), HatDirection> _Pushed = [];

	public bool IsAnyButtonDown => _Down.Count > 0 || _Pushed.Count > 0;

	public void Add(MacroActionDto action) => _Sent.Add(action);
	public void Clear() => _Sent.Clear();

	/// <summary>What was sent since the last time.</summary>
	public ImmutableArray<MacroActionDto> Take()
	{
		ImmutableArray<MacroActionDto> sent = [.._Sent];
		_Sent.Clear();
		return sent;
	}

	public void SetButton(uint device, int button, bool isPressed)
	{
		if (!(isPressed ? _Down.Add((device, button)) : _Down.Remove((device, button)))
		    || outputs?.FirstOrDefault(output => output.Value.DeviceId == device).Key is not { } name)
		{
			return;
		}

		Add(isPressed ? new PressDto { Output = name, Button = button } : new ReleaseDto { Output = name, Button = button });
	}

	/// <summary>A hat only tells where it is. So up that becomes up-right is right that was pressed.</summary>
	public void SetHat(uint device, int hat, HatDirection? direction)
	{
		HatDirection? before = _Pushed.TryGetValue((device, hat), out var pushed) ? pushed : null;
		if (before == direction)
		{
			return;
		}

		if (direction is { } now)
		{
			_Pushed[(device, hat)] = now;
		}
		else
		{
			_Pushed.Remove((device, hat));
		}

		if (outputs?.FirstOrDefault(output => output.Value.DeviceId == device).Key is not { } name)
		{
			return;
		}

		if (before is not { } from || direction is not { } to)
		{
			if (before is { } released)
			{
				Add(new ReleaseHatDto { Output = name, Hat = hat, Direction = released });
			}
			else if (direction is { } pressed)
			{
				Add(new PressHatDto { Output = name, Hat = hat, Direction = pressed });
			}

			return;
		}

		var (old, next) = (default(HatStates).With(1, from), default(HatStates).With(1, to));
		foreach (var part in (HatDirection[])[HatDirection.Up, HatDirection.Right, HatDirection.Down, HatDirection.Left])
		{
			if (old.IsPressed(1, part) != next.IsPressed(1, part))
			{
				Add(next.IsPressed(1, part) ? new PressHatDto { Output = name, Hat = hat, Direction = part } : new ReleaseHatDto { Output = name, Hat = hat, Direction = part });
			}
		}
	}

	public void KeyDown(Key key) => Add(new PressKeyDto { Key = key });
	public void KeyUp(Key key) => Add(new ReleaseKeyDto { Key = key });
	public void MouseButtonDown(OutputMouseButton button) => Add(new PressMouseButtonDto { Button = button });
	public void MouseButtonUp(OutputMouseButton button) => Add(new ReleaseMouseButtonDto { Button = button });
	public void MoveMouseRelative(int dx, int dy) => Add(new MoveMouseDto { Dx = dx, Dy = dy });
	public void MoveMouseAbsolute(double x, double y) => Add(new MoveMouseToDto { X = x, Y = y });

	public void Scroll(int vertical, int horizontal, MouseScrollUnit unit = MouseScrollUnit.Notch)
	{
		Add(vertical, ScrollDirection.Up, ScrollDirection.Down);
		Add(horizontal, ScrollDirection.Right, ScrollDirection.Left);

		void Add(int amount, ScrollDirection positive, ScrollDirection negative)
		{
			if (amount != 0)
			{
				_Sent.Add(new ScrollDto { Direction = amount > 0 ? positive : negative, Amount = Math.Abs(amount), Unit = unit });
			}
		}
	}

	public void Flush()
	{
	}
}

/// <summary>An output that only tells the <see cref="SimulatedSink"/> about its buttons.</summary>
internal sealed class SimulatedOutput(uint deviceId, SimulatedSink sink) : OutputDevice(deviceId)
{
	public override void SetAxisValue(Axis axis, double normalizedValue)
	{
	}

	public override void SetButtonState(int buttonNumber, bool pressed) => sink.SetButton(DeviceId, buttonNumber, pressed);

	public override void SetHatState(int hatNumber, HatDirection? direction) => sink.SetHat(DeviceId, hatNumber, direction);

	protected override void OnDispose()
	{
	}

	public sealed class Factory(SimulatedSink sink) : IOutputDeviceFactory<SimulatedOutput>
	{
		public IInputSynthesizer InputSynthesizer => sink;

		public PooledList<SimulatedOutput> EnumerateConnectedOutputDevices(IReadOnlyCollection<OutputDeviceRequest> requests,
			IReadOnlyList<JoystickDevice> availableInputs)
		{
			var devices = new PooledList<SimulatedOutput>(requests.Count);
			foreach (var request in requests)
			{
				devices.Add(new(request.DeviceId, sink));
			}

			return devices;
		}
	}
}

/// <summary>A mouse, a keyboard and programs that only do what <see cref="SimulatedControls"/> says.</summary>
internal sealed class SimulatedHostInput(SimulatedControls controls) : IHostInputFactory
{
	public MouseDevice OpenMouse() => new Mouse(controls);
	public KeyboardDevice OpenKeyboard() => new Keyboard(controls);
	public IRuntimeCondition OpenProcessCondition(ProcessCondition condition) => new Condition(controls, condition);

	private sealed class Mouse(SimulatedControls controls) : MouseDevice
	{
		public override WaitHandle DataAvailable => SimulatedInput.Never;

		public override bool TryReadState(out MouseState state, out string? error)
		{
			(state, error) = (controls.Mouse, null);
			return true;
		}

		public override void Dispose()
		{
		}
	}

	private sealed class Keyboard(SimulatedControls controls) : KeyboardDevice
	{
		public override WaitHandle DataAvailable => SimulatedInput.Never;

		public override bool TryReadState(out KeyboardState state, out string? error)
		{
			(state, error) = (controls.Keyboard, null);
			return true;
		}

		public override void Dispose()
		{
		}
	}

	private sealed class Condition(SimulatedControls controls, ProcessCondition condition) : IRuntimeCondition
	{
		public bool IsActive => controls.IsActive(condition);
		public WaitHandle? Changed => null;

		public void Dispose()
		{
		}
	}
}
