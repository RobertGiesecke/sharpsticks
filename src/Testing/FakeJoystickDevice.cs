using Collections.Pooled;

namespace SharpSticks.Testing;

/// <summary>
/// In-memory <see cref="JoystickDevice"/> for deterministic tests. Axis values
/// are stored as already-normalized doubles (the conventional [-1, 1] for
/// signed bindings, [0, 1] for unsigned) and surfaced as-is through
/// <see cref="ReadAxisDebugSample"/> — so tests don't have to reason about
/// device ranges, deadzones, or decoder kinds.
/// </summary>
public sealed class FakeJoystickDevice : JoystickDevice, IFakeDevice
{
	private readonly PooledDictionary<Axis, double> _NormalizedAxes = new();
	private readonly bool[] _Buttons;
	private HatStates _Hats;
	private readonly AutoResetEvent _DataAvailable;
	private bool _Disposed;

	[SetsRequiredMembers]
	public FakeJoystickDevice(
		int deviceId,
		string name,
		ImmutableArray<Axis> axes,
		int buttonCount = 32,
		string? instanceName = null,
		Guid? instanceGuid = null,
		Guid? productGuid = null,
		int hatCount = 0)
	{
		_DataAvailable = new(initialState: false);
		_Buttons = new bool[Math.Max(buttonCount, 1)];

		DeviceId = deviceId;
		Name = name;
		InstanceName = instanceName ?? name;
		InstanceGuid = instanceGuid ?? Guid.CreateVersion7();
		ProductGuid = productGuid ?? Guid.Empty;
		Capabilities = new((uint)axes.Length, (uint)buttonCount, (uint)hatCount);
		PhysicalAxes = axes;
		DataAvailable = _DataAvailable;
	}

	/// <summary>
	/// Sets the normalized value reported for the given axis and signals
	/// <see cref="JoystickDevice.DataAvailable"/> so a <c>Run</c> loop wakes up.
	/// Tests that drive <see cref="IOutputRuntimeContext{TInputDevice, TOutputDevice}.ProcessFrame"/>
	/// directly don't need the signal — they can ignore it.
	/// </summary>
	public void SetAxisValue(Axis axis, double normalizedValue)
	{
		_NormalizedAxes[axis] = normalizedValue;
		_DataAvailable.Set();
	}
	
	public double GetAxisValue(Axis axis) => _NormalizedAxes.GetValueOrDefault(axis);

	/// <summary>When set, the next reads fail with this error, as if the device was unplugged.</summary>
	public string? FailWith { get; set; }

	/// <summary>
	/// Reads like a real device: a value is the position over the whole travel, from -1 to 1, whatever the
	/// mode of the binding, and the binding's deadzone counts. Off by default, see the class.
	/// </summary>
	public bool ReadsTravel { get; init; }

	public void PressButton(int buttonNumber) => SetButtonState(buttonNumber, pressed: true);

	public void ReleaseButton(int buttonNumber) => SetButtonState(buttonNumber, pressed: false);

	public void SetButtonState(int buttonNumber, bool pressed)
	{
		ValidateButtonNumber(buttonNumber);
		_Buttons[buttonNumber - 1] = pressed;
		_DataAvailable.Set();
	}

	/// <summary>Pushes a hat, or lets it go with null.</summary>
	/// <param name="hatNumber">From 1.</param>
	/// <param name="direction">Null for at rest.</param>
	public void SetHat(int hatNumber, HatDirection? direction)
	{
		if (hatNumber < 1 || hatNumber > Capabilities.NumPovs)
		{
			throw new ArgumentOutOfRangeException(nameof(hatNumber));
		}

		_Hats = _Hats.With(hatNumber, direction);
		_DataAvailable.Set();
	}

	public HatDirection? GetHat(int hatNumber) => _Hats[hatNumber];

	public bool GetButtonState(int buttonNumber)
	{
		ValidateButtonNumber(buttonNumber);
		return _Buttons[buttonNumber - 1];
	}

	private void ValidateButtonNumber(int buttonNumber)
	{
		if (buttonNumber < 1 || buttonNumber > _Buttons.Length)
		{
			throw new ArgumentOutOfRangeException(nameof(buttonNumber));
		}
	}

	/// <summary>
	/// While set, the device can't be read, as if it had been unplugged, and this is the error it reports.
	/// Setting or clearing it signals <see cref="JoystickDevice.DataAvailable"/>.
	/// </summary>
	public string? ReadError
	{
		get;
		set
		{
			field = value;
			_DataAvailable.Set();
		}
	}

	/// <summary>How often the device was read, failures included.</summary>
	public int Reads { get; private set; }

	public bool IsDisposed => _Disposed;

	public override bool TryReadState(out JoystickState state, out string? error)
	{
		Reads++;
		if ((ReadError ?? FailWith) is { } failure)
		{
			state = default;
			error = failure;
			return false;
		}

		ulong low = 0;
		ulong high = 0;
		for (var i = 0; i < _Buttons.Length; i++)
		{
			if (!_Buttons[i])
			{
				continue;
			}

			if (i < 64)
			{
				low |= 1UL << i;
			}
			else
			{
				high |= 1UL << (i - 64);
			}
		}

		state = new(
			ToInt(Axis.X), ToInt(Axis.Y), ToInt(Axis.Z),
			ToInt(Axis.Rx), ToInt(Axis.Ry), ToInt(Axis.Rz),
			ToInt(Axis.Slider1), ToInt(Axis.Slider2),
			low,
			high) { Hats = _Hats };
		error = null;
		return true;

		int ToInt(Axis a) =>
			_NormalizedAxes.TryGetValue(a, out var v)
				? (int)Math.Round(Math.Clamp(v, -1.0, 1.0) * 32767.0)
				: 0;
	}

	public override double ReadNormalizedAxisValue(in JoystickState state, AxisBinding binding) =>
		ReadAxisDebugSample(state, binding).NormalizedValue;

	public override AxisDebugSample ReadAxisDebugSample(in JoystickState state, AxisBinding binding)
	{
		var value = _NormalizedAxes.GetValueOrDefault(binding.Axis, 0.0);
		if (ReadsTravel)
		{
			value = AxisArithmetic.Read(AxisArithmetic.FromTravel(value, binding.Mode), binding);
		}
		else
		{
			value = binding.Mode == AxisMode.Unsigned
				? Math.Clamp(value, 0.0, 1.0)
				: Math.Clamp(value, -1.0, 1.0);

			if (binding.Invert)
			{
				value = AxisArithmetic.Invert(value, binding.Mode);
			}
		}

		return new(
			state.GetAxisValue(binding.Axis),
			RangeMin: -32767,
			RangeMax: 32767,
			value,
			binding.Mode == AxisMode.Unsigned ? AxisDecoderKind.Unsigned : AxisDecoderKind.NativeSigned);
	}

	public override void Dispose()
	{
		if (_Disposed)
		{
			return;
		}

		_Disposed = true;
		_NormalizedAxes.Dispose();
		_DataAvailable.Dispose();
	}
}
