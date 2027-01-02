namespace SharpSticks.Benchmarks;

/// <summary>Virtual clock the harness advances by one frame interval per frame.</summary>
internal sealed class ManualTimeSource : ITimeSource
{
	public long Frequency => TimeSpan.TicksPerSecond;
	public long Now;
	public long GetTimestamp() => Now;
}

/// <summary>
/// Pre-generated input: a ring of <see cref="JoystickState"/>s per device. Axes random-walk
/// and buttons flip occasionally, so modifiers, zones and button edges all see movement.
/// Reading is an array index, so the measured cost is the runtime's, not the device's.
/// </summary>
internal static class InputSequence
{
	public const int Length = 1024; // power of two: position wraps with a mask

	public static JoystickState[] Generate(int seed, int buttonCount)
	{
		var random = new Random(seed);
		var states = new JoystickState[Length];
		Span<int> axes = stackalloc int[8];
		ulong low = 0, high = 0;
		for (var frame = 0; frame < Length; frame++)
		{
			for (var axis = 0; axis < axes.Length; axis++)
				axes[axis] = Math.Clamp(axes[axis] + random.Next(-2000, 2001), -32767, 32767);

			for (var button = 0; button < buttonCount; button++)
			{
				if (random.Next(64) != 0) continue; // ~1.5 % flip chance per button per frame
				if (button < 64) low ^= 1UL << button;
				else high ^= 1UL << (button - 64);
			}

			states[frame] = new(axes[0], axes[1], axes[2], axes[3], axes[4], axes[5], axes[6], axes[7], low, high);
		}

		return states;
	}
}

/// <summary>Shared normalization, comparable in cost to the DirectInput device's.</summary>
internal static class BenchNormalization
{
	public static double Normalize(int raw, AxisBinding binding)
	{
		var value = Math.Clamp(raw / 32767.0, -1.0, 1.0);
		if (binding.Mode == AxisMode.Unsigned)
		{
			value = (value + 1.0) * 0.5;
			if (binding.Deadzone > 0)
				value = value <= binding.Deadzone ? 0.0 : (value - binding.Deadzone) / (1.0 - binding.Deadzone);
			return binding.Invert ? 1.0 - value : value;
		}

		if (binding.Deadzone > 0)
		{
			var magnitude = Math.Abs(value);
			value = magnitude <= binding.Deadzone
				? 0.0
				: Math.CopySign((magnitude - binding.Deadzone) / (1.0 - binding.Deadzone), value);
		}

		return binding.Invert ? -value : value;
	}
}

/// <summary>
/// Two concrete input classes on purpose: with a single constructed <see cref="JoystickDevice"/>
/// subtype NativeAOT can devirtualize the device calls, which a real app (several backends
/// linked in) may not get. Two keep the dispatch honest in both builds.
/// </summary>
internal sealed class BenchStick(JoystickState[] sequence) : JoystickDevice
{
	private int _Position;
	public void Advance() => _Position = (_Position + 1) & (InputSequence.Length - 1);

	public override bool TryReadState(out JoystickState state, out string? error)
	{
		state = sequence[_Position];
		error = null;
		return true;
	}

	public override double ReadNormalizedAxisValue(in JoystickState state, AxisBinding binding) =>
		BenchNormalization.Normalize(state.GetAxisValue(binding.Axis), binding);

	public override AxisDebugSample ReadAxisDebugSample(in JoystickState state, AxisBinding binding)
	{
		var raw = state.GetAxisValue(binding.Axis);
		return new(raw, -32767, 32767, BenchNormalization.Normalize(raw, binding), AxisDecoderKind.NativeSigned);
	}

	public override void Dispose() => DataAvailable.Dispose();
}

/// <inheritdoc cref="BenchStick"/>
internal sealed class BenchThrottle(JoystickState[] sequence) : JoystickDevice
{
	private int _Position;
	public void Advance() => _Position = (_Position + 1) & (InputSequence.Length - 1);

	public override bool TryReadState(out JoystickState state, out string? error)
	{
		state = sequence[_Position];
		error = null;
		return true;
	}

	public override double ReadNormalizedAxisValue(in JoystickState state, AxisBinding binding) =>
		BenchNormalization.Normalize(state.GetAxisValue(binding.Axis), binding);

	public override AxisDebugSample ReadAxisDebugSample(in JoystickState state, AxisBinding binding)
	{
		var raw = state.GetAxisValue(binding.Axis);
		return new(raw, -32767, 32767, BenchNormalization.Normalize(raw, binding), AxisDecoderKind.NativeSigned);
	}

	public override void Dispose() => DataAvailable.Dispose();
}

/// <summary>Array-backed output: records the last value, no driver call.</summary>
internal sealed class BenchOutputDevice(uint deviceId) : OutputDevice(deviceId)
{
	private readonly double[] _Axes = new double[8];
	private readonly bool[] _Buttons = new bool[129];

	public double Checksum
	{
		get
		{
			var sum = 0.0;
			foreach (var value in _Axes) sum += value;
			foreach (var pressed in _Buttons) sum += pressed ? 1 : 0;
			return sum;
		}
	}

	public override void SetAxisValue(Axis axis, double normalizedValue) =>
		_Axes[(int)axis] = Math.Clamp(normalizedValue, -1.0, 1.0);

	public override void SetButtonState(int buttonNumber, bool pressed) => _Buttons[buttonNumber] = pressed;

	public override void SetHatState(int hatNumber, HatDirection? direction) => _Buttons[0] = direction is not null;

	protected override void OnDispose()
	{
	}
}

internal sealed class BenchOutputDeviceFactory(ImmutableArray<BenchOutputDevice> devices)
	: IOutputDeviceFactory<BenchOutputDevice>
{
	public IInputSynthesizer? InputSynthesizer => null;

	public PooledList<BenchOutputDevice> EnumerateConnectedOutputDevices(
		IReadOnlyCollection<OutputDeviceRequest> requests,
		IReadOnlyList<JoystickDevice> availableInputs)
	{
		var result = new PooledList<BenchOutputDevice>(requests.Count);
		foreach (var request in requests)
			result.Add(devices.Single(device => device.DeviceId == request.DeviceId));
		return result;
	}
}
