namespace SharpSticks.LinuxOutput;

/// uinput-backed <see cref="OutputDevice"/>. The factory has already configured the device's
/// axes and buttons via ioctl and called UI_DEV_CREATE; this class just <c>write()</c>s
/// <c>input_event</c> bursts to push state changes through the kernel.
public sealed class LinuxOutputDevice : OutputDevice, IOutputDeviceWithFactory<LinuxOutputDevice>
{
	internal const int AxisRangeMin = -32767;
	internal const int AxisRangeMax = 32767;
	public const uint MaxButtonCount = LinuxOutputAxisCodes.MaxButtons;
	static uint IOutputDeviceWithFactory<LinuxOutputDevice>.MaxButtonCount => MaxButtonCount;

	private readonly IUinputDevice _Uinput;
	private readonly FrozenDictionary<Axis, ushort> _AxisCodes;
	private readonly FrozenDictionary<int, ushort> _ButtonCodes;
	private readonly PooledDictionary<Axis, int> _LastAxisValues;
	private readonly PooledDictionary<int, bool> _LastButtonValues;

	/// <summary>By number, from 0. Empty for a device without hats. The kernel has each of them at rest from the start.</summary>
	private readonly HatDirection?[] _LastHatValues;

	public static LinuxOutputDeviceFactory Factory => LinuxOutputDeviceFactory.Instance;
	static IOutputDeviceFactory<LinuxOutputDevice> IOutputDeviceWithFactory<LinuxOutputDevice>.Factory => Factory;

	internal LinuxOutputDevice(
		uint deviceId,
		IUinputDevice uinput,
		FrozenDictionary<Axis, ushort> axisCodes,
		FrozenDictionary<int, ushort> buttonCodes,
		int hatCount,
		int? inputDeviceId)
		: base(deviceId)
	{
		InputDeviceId = inputDeviceId;
		_Uinput = uinput;
		_AxisCodes = axisCodes;
		_ButtonCodes = buttonCodes;
		_LastAxisValues = new(axisCodes.Count);
		_LastButtonValues = new(buttonCodes.Count);
		_LastHatValues = hatCount == 0 ? [] : new HatDirection?[hatCount];
	}

	public override void SetAxisValue(Axis axis, double normalizedValue)
	{
		ThrowIfDisposed();
		ThrowIfFrozen();

		if (!_AxisCodes.TryGetValue(axis, out var code))
		{
			throw new InvalidOperationException($"Axis '{axis}' was not declared on this output device.");
		}

		normalizedValue = AxisArithmetic.Output(normalizedValue);
		var translated = (int)Math.Round(
			(normalizedValue + 1.0) / 2.0 * (AxisRangeMax - AxisRangeMin) + AxisRangeMin);

		if (_LastAxisValues.TryGetValue(axis, out var last) && last == translated)
		{
			return;
		}

		WriteBurst(EvType.Abs, code, translated);
		_LastAxisValues[axis] = translated;
	}

	public override void SetButtonState(int buttonNumber, bool pressed)
	{
		ThrowIfDisposed();
		ThrowIfFrozen();

		if (!_ButtonCodes.TryGetValue(buttonNumber, out var code))
		{
			throw new InvalidOperationException(
				$"Button {buttonNumber} was not declared on this output device.");
		}

		if (_LastButtonValues.TryGetValue(buttonNumber, out var last) && last == pressed)
		{
			return;
		}

		WriteBurst(EvType.Key, code, pressed ? 1 : 0);
		_LastButtonValues[buttonNumber] = pressed;
	}

	public override void SetHatState(int hatNumber, HatDirection? direction)
	{
		ThrowIfDisposed();
		ThrowIfFrozen();

		if (hatNumber < 1 || hatNumber > _LastHatValues.Length)
		{
			throw new InvalidOperationException($"Hat {hatNumber} was not declared on this output device.");
		}

		if (_LastHatValues[hatNumber - 1] == direction)
		{
			return;
		}

		// A hat is two axes. Both in one report, so that nobody sees it halfway.
		var (x, y) = LinuxOutputAxisCodes.GetHatPosition(direction);
		var code = LinuxOutputAxisCodes.GetHatCode(hatNumber);
		_Uinput.Write(
		[
			new() { Type = EvType.Abs, Code = code, Value = x },
			new() { Type = EvType.Abs, Code = (ushort)(code + 1), Value = y },
			new() { Type = EvType.Syn, Code = LinuxEventCodes.SynReport, Value = 0 },
		]);
		_LastHatValues[hatNumber - 1] = direction;
	}

	protected override void OnDispose()
	{
		_Uinput.Destroy();
		_LastAxisValues.Dispose();
		_LastButtonValues.Dispose();
	}

	private void WriteBurst(EvType type, ushort code, int value)
	{
		// Two events in one write(): the change + the SYN_REPORT terminator so the kernel
		// publishes immediately. Stackalloc'd; no allocation.
		Span<LinuxInputEvent> burst = stackalloc LinuxInputEvent[2];
		burst[0] = new() { Type = type, Code = code, Value = value };
		burst[1] = new()
		{
			Type = EvType.Syn,
			Code = LinuxEventCodes.SynReport,
			Value = 0,
		};

		_Uinput.Write(burst);
	}
}
