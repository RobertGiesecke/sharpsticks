namespace SharpSticks.DirectInput;

/// <summary>
/// The DirectInput system mouse (every mouse merged), read in relative mode. DirectInput
/// reports the movement since the previous read; this sums it into the running counts
/// <see cref="MouseDevice"/> promises.
/// </summary>
public sealed unsafe class DirectInputMouseDevice : MouseDevice
{
	private const int ButtonCount = 8;

	private readonly nint _Device;
	private readonly AutoResetEvent _DataAvailable;
	private readonly ReadFailureText _Failure = new("the system mouse");
	private long _X;
	private long _Y;
	private long _Wheel;
	private bool _Disposed;

	private DirectInputMouseDevice(nint device, AutoResetEvent dataAvailable)
	{
		_Device = device;
		_DataAvailable = dataAvailable;
	}

	public override WaitHandle DataAvailable => _DataAvailable;

	public static DirectInputMouseDevice Open()
	{
		// c_dfDIMouse2: three relative axes, eight buttons.
		Span<SystemObjectFormat> objects = stackalloc SystemObjectFormat[3 + ButtonCount];
		const uint axis = DirectInputNative.DiDftAxis | DirectInputNative.DiDftAnyInstance;
		objects[0] = new(DirectInputNative.GuidXAxis, 0, axis);
		objects[1] = new(DirectInputNative.GuidYAxis, 4, axis);
		objects[2] = new(DirectInputNative.GuidZAxis, 8, axis | DirectInputNative.DiDftOptional);
		for (var button = 0; button < ButtonCount; button++)
		{
			objects[3 + button] = new(null, (uint)(12 + button),
				DirectInputNative.DiDftButton | DirectInputNative.DiDftAnyInstance | DirectInputNative.DiDftOptional);
		}

		var device = DirectInputSystemDevice.Open("mouse", DirectInputNative.GuidSysMouse, objects,
			DirectInputNative.DiDfRelAxis, (uint)sizeof(MouseState2), out var dataAvailable);
		return new(device, dataAvailable);
	}

	public override bool TryReadState(out MouseState state, out string? error)
	{
		MouseState2 raw;
		var result = DirectInputSystemDevice.ReadState(_Device, sizeof(MouseState2), &raw);
		if (!DirectInputNative.Succeeded(result))
		{
			state = new(_X, _Y, _Wheel, 0);
			error = _Failure.Of("GetDeviceState", result);
			return false;
		}

		_X += raw.X;
		_Y += raw.Y;
		_Wheel += raw.Z;
		ulong buttons = 0;
		for (var button = 0; button < ButtonCount; button++)
		{
			if ((raw.Buttons[button] & 0x80) != 0)
			{
				buttons |= 1UL << button;
			}
		}

		state = new(_X, _Y, _Wheel, buttons);
		error = null;
		return true;
	}

	public override void Dispose()
	{
		if (_Disposed)
		{
			return;
		}

		_Disposed = true;
		DirectInputSystemDevice.Close(_Device, _DataAvailable);
	}

	/// <summary>DIMOUSESTATE2.</summary>
	[StructLayout(LayoutKind.Sequential)]
	private struct MouseState2
	{
		public int X;
		public int Y;
		public int Z;
		public fixed byte Buttons[ButtonCount];
	}
}