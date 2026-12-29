using System.Collections.Frozen;
using System.IO;

namespace SharpSticks.LinuxInput;

/// evdev-backed <see cref="JoystickDevice"/>. Direct libc P/Invoke; no userspace
/// library between us and the kernel. NativeAOT-compatible (LibraryImport, no reflection).
public sealed class LinuxInputJoystickDevice : JoystickDevice, IJoystickDeviceWithFactory<LinuxInputJoystickDevice>
{
	private readonly int _Fd;
	private readonly FrozenDictionary<Axis, AxisRange> _AxisRanges;
	private readonly FrozenDictionary<ushort, int> _ButtonCodeToIndex;
	private readonly int _Hats;
	private MutableState _CurrentState;
	private byte[] _ReadBuffer = new byte[LinuxInputEvent.Size * 64];
	private bool _Disposed;

	// The device is gone: reads fail from now on, and the event loop no longer watches it.
	private string? _Gone;

	public static LinuxInputJoystickDeviceFactory Factory => LinuxInputJoystickDeviceFactory.Instance;
	static IJoystickDeviceFactory<LinuxInputJoystickDevice> IJoystickDeviceWithFactory<LinuxInputJoystickDevice>.Factory => Factory;

	[SetsRequiredMembers]
	private LinuxInputJoystickDevice(
		LinuxInputDeviceInfo info,
		int fd,
		FrozenDictionary<Axis, AxisRange> axisRanges,
		FrozenDictionary<ushort, int> buttonCodeToIndex,
		AutoResetEvent dataAvailable)
	{
		_Fd = fd;
		_AxisRanges = axisRanges;
		_ButtonCodeToIndex = buttonCodeToIndex;
		DeviceId = info.DeviceId;
		Name = info.ProductName;
		InstanceName = info.InstanceName;
		InstanceGuid = info.InstanceGuid;
		FormerInstanceGuid = info.FormerInstanceGuid;
		ProductGuid = info.ProductGuid;
		PhysicalAxes = info.Axes;
		Capabilities = new(
			(uint)info.Axes.Length,
			(uint)Math.Min(info.ButtonCodes.Length, 128),
			(uint)info.Hats
		);
		_Hats = info.Hats;
		DataAvailable = dataAvailable;
		_CurrentState = default;

		ReadCurrentPosition();
		LinuxInputEventLoop.Register(_Fd, dataAvailable);
	}

	public override void Dispose()
	{
		if (_Disposed)
		{
			return;
		}

		_Disposed = true;
		if (_Gone is null)
		{
			LinuxInputEventLoop.Unregister(_Fd);
		}

		LinuxLibc.Close(_Fd);
		((AutoResetEvent)DataAvailable).Dispose();
	}

	public override bool TryReadState(out JoystickState state, out string? error)
	{
		if (_Gone is null)
		{
			DrainEvents();
		}

		if (_Gone is not null)
		{
			state = default;
			error = _Gone;
			return false;
		}

		state = _CurrentState.ToImmutable();
		error = null;
		return true;
	}

	public override double ReadNormalizedAxisValue(in JoystickState state, AxisBinding binding)
	{
		return ReadAxisDebugSample(state, binding).NormalizedValue;
	}

	public override AxisDebugSample ReadAxisDebugSample(in JoystickState state, AxisBinding binding)
	{
		var rawValue = state.GetAxisValue(binding.Axis);
		if (!_AxisRanges.TryGetValue(binding.Axis, out var range))
		{
			range = new(-1, 1);
		}

		var normalized = Normalize(rawValue, range, binding.Mode, binding.Invert, binding.Deadzone, out var decoder);
		return new(rawValue, range.Min, range.Max, normalized, decoder);
	}

	private void DrainEvents()
	{
		Span<byte> buffer = _ReadBuffer.AsSpan();
		while (true)
		{
			var bytesRead = LinuxLibc.Read(_Fd, ref MemoryMarshal.GetReference(buffer), (nuint)buffer.Length);
			if (bytesRead <= 0)
			{
				// Nothing more to read is the normal end. Anything else, ENODEV after unplugging above all, is the
				// end of the device: a dead descriptor would otherwise stay readable for epoll and wake the loop forever.
				if (bytesRead < 0 && LinuxLibc.LastError is var errno and not (ErrnoAgain or ErrnoInterrupted))
				{
					_Gone = errno == ErrnoNoDevice
						? $"'{Name}' is no longer there (ENODEV)."
						: $"'{Name}' can't be read, errno {errno}.";
					LinuxInputEventLoop.Unregister(_Fd);
				}

				return;
			}

			var events = MemoryMarshal.Cast<byte, LinuxInputEvent>(buffer[..(int)bytesRead]);
			foreach (ref readonly var ev in events)
			{
				ApplyEvent(in ev);
			}
		}
	}

	private const int ErrnoInterrupted = 4;
	private const int ErrnoAgain = 11;
	private const int ErrnoNoDevice = 19;

	// KEY_MAX of the kernel: the size of the answer to EVIOCGKEY.
	private const int KeyMax = 0x2ff;

	// Events only tell what changes. Where the axes stand and which buttons are down when the device is opened has
	// to be asked, or a device that comes back would read as centred and let go until every control has moved.
	private void ReadCurrentPosition()
	{
		foreach (var axis in PhysicalAxes)
		{
			var info = default(LinuxAbsInfo);
			if (AbsCodeOf(axis) is var code and not NoAbsCode && LinuxLibc.IoctlAbsInfo(_Fd, EvdevIoctls.EviocgAbs(code), ref info) >= 0)
			{
				ApplyAbsEvent(code, info.Value);
			}
		}

		Span<byte> keys = stackalloc byte[(KeyMax + 8) / 8];
		keys.Clear();
		if (LinuxLibc.IoctlBuffer(_Fd, EvdevIoctls.EviocgKey((uint)keys.Length), ref MemoryMarshal.GetReference(keys)) < 0)
		{
			return;
		}

		foreach (var code in _ButtonCodeToIndex.Keys)
		{
			if (code / 8 < keys.Length && (keys[code / 8] & (1 << (code % 8))) != 0)
			{
				ApplyKeyEvent(code, 1);
			}
		}
	}

	private void ApplyEvent(in LinuxInputEvent ev)
	{
		switch (ev.Type)
		{
			case EvType.Abs:
				ApplyAbsEvent(ev.Code, ev.Value);
				break;
			case EvType.Key:
				ApplyKeyEvent(ev.Code, ev.Value);
				break;
		}
	}

	private void ApplyAbsEvent(ushort code, int value)
	{
		switch (code)
		{
			case LinuxEventCodes.AbsX: _CurrentState.X = value; break;
			case LinuxEventCodes.AbsY: _CurrentState.Y = value; break;
			case LinuxEventCodes.AbsZ: _CurrentState.Z = value; break;
			case LinuxEventCodes.AbsRx: _CurrentState.Rx = value; break;
			case LinuxEventCodes.AbsRy: _CurrentState.Ry = value; break;
			case LinuxEventCodes.AbsRz: _CurrentState.Rz = value; break;
			case LinuxEventCodes.AbsThrottle: _CurrentState.Slider1 = value; break;
			case LinuxEventCodes.AbsRudder: _CurrentState.Slider2 = value; break;
			case >= LinuxEventCodes.AbsHat0X and <= LinuxEventCodes.AbsHat3Y:
				ApplyHatEvent(code - LinuxEventCodes.AbsHat0X, value);
				break;
		}
	}

	// Two axes per hat, X before Y, each below zero, zero or above.
	private void ApplyHatEvent(int offset, int value)
	{
		var hat = offset / 2;
		if (hat >= _Hats)
		{
			return;
		}

		_CurrentState.Hats = _CurrentState.Hats.WithAxis(hat + 1, isVertical: offset % 2 != 0, value);
	}

	private void ApplyKeyEvent(ushort code, int value)
	{
		if (!_ButtonCodeToIndex.TryGetValue(code, out var index))
		{
			return;
		}

		var pressed = value != 0;
		if (index < 64)
		{
			var bit = 1UL << index;
			if (pressed)
			{
				_CurrentState.ButtonBitsLow |= bit;
			}
			else
			{
				_CurrentState.ButtonBitsLow &= ~bit;
			}
		}
		else if (index < 128)
		{
			var bit = 1UL << (index - 64);
			if (pressed)
			{
				_CurrentState.ButtonBitsHigh |= bit;
			}
			else
			{
				_CurrentState.ButtonBitsHigh &= ~bit;
			}
		}
	}

	private static double Normalize(
		int rawValue,
		AxisRange range,
		AxisMode mode,
		bool invert,
		double deadzone,
		out AxisDecoderKind decoder)
	{
		if (range.Max <= range.Min)
		{
			decoder = AxisDecoderKind.Unknown;
			return 0.0;
		}

		double normalized;
		if (mode == AxisMode.Unsigned)
		{
			decoder = AxisDecoderKind.Unsigned;
			normalized = (rawValue - range.Min) / (double)(range.Max - range.Min);
			normalized = Math.Clamp(normalized, 0.0, 1.0);
		}
		else
		{
			decoder = AxisDecoderKind.NativeSigned;
			normalized = (rawValue - range.Min) / (double)(range.Max - range.Min) * 2.0 - 1.0;
			normalized = Math.Clamp(normalized, -1.0, 1.0);
		}

		return AxisArithmetic.Read(normalized, mode, invert, deadzone);
	}

	public static PooledList<LinuxInputJoystickDevice> EnumerateConnected() =>
		LinuxInputJoystickDeviceFactory.Instance.EnumerateConnectedInputDevices();

	internal static LinuxInputJoystickDevice? OpenDevice(LinuxInputDeviceInfo info)
	{
		var fd = LinuxLibc.Open(
			info.EventPath,
			OpenFlags.ReadOnly | OpenFlags.NonBlock | OpenFlags.CloseOnExec
		);
		if (fd < 0)
		{
			return null;
		}

		AutoResetEvent? dataAvailable = null;
		try
		{
			var rangesBuilder = new Dictionary<Axis, AxisRange>(info.Axes.Length);
			foreach (var axis in info.Axes)
			{
				if (TryGetAbsRange(fd, axis, out var range))
				{
					rangesBuilder[axis] = range;
				}
			}

			var buttonMap = new Dictionary<ushort, int>(info.ButtonCodes.Length);
			for (var i = 0; i < info.ButtonCodes.Length && i < 128; i++)
			{
				buttonMap[info.ButtonCodes[i]] = i;
			}

			dataAvailable = new(false);
			return new(
				info,
				fd,
				rangesBuilder.ToFrozenDictionary(),
				buttonMap.ToFrozenDictionary(),
				dataAvailable
			);
		}
		catch
		{
			dataAvailable?.Dispose();
			LinuxLibc.Close(fd);
			throw;
		}
	}

	private const ushort NoAbsCode = 0xffff;

	private static ushort AbsCodeOf(Axis axis) =>
		axis switch
		{
			Axis.X => LinuxEventCodes.AbsX,
			Axis.Y => LinuxEventCodes.AbsY,
			Axis.Z => LinuxEventCodes.AbsZ,
			Axis.Rx => LinuxEventCodes.AbsRx,
			Axis.Ry => LinuxEventCodes.AbsRy,
			Axis.Rz => LinuxEventCodes.AbsRz,
			Axis.Slider1 => LinuxEventCodes.AbsThrottle,
			Axis.Slider2 => LinuxEventCodes.AbsRudder,
			_ => NoAbsCode,
		};

	private static bool TryGetAbsRange(int fd, Axis axis, out AxisRange range)
	{
		var absCode = AbsCodeOf(axis);
		var info = default(LinuxAbsInfo);
		if (absCode == NoAbsCode || LinuxLibc.IoctlAbsInfo(fd, EvdevIoctls.EviocgAbs(absCode), ref info) < 0)
		{
			range = default;
			return false;
		}

		range = new(info.Minimum, info.Maximum);
		return true;
	}

	internal static void DisposeAll(PooledList<LinuxInputJoystickDevice> devices)
	{
		foreach (var device in devices)
		{
			device.Dispose();
		}
	}

	private struct MutableState
	{
		public int X;
		public int Y;
		public int Z;
		public int Rx;
		public int Ry;
		public int Rz;
		public int Slider1;
		public int Slider2;
		public ulong ButtonBitsLow;
		public ulong ButtonBitsHigh;
		public HatStates Hats;

		public readonly JoystickState ToImmutable() =>
			new(X, Y, Z, Rx, Ry, Rz, Slider1, Slider2, ButtonBitsLow, ButtonBitsHigh) { Hats = Hats };
	}

	internal readonly record struct AxisRange(int Min, int Max);
}