using Collections.Pooled;

namespace SharpSticks.VJoy;

public sealed class VJoyDevice : OutputDevice, IOutputDeviceWithFactory<VJoyDevice>
{
	private readonly FrozenDictionary<Axis, AxisLimits> _AxisLimits;
	private readonly PooledDictionary<Axis, int> _LastAxisValues;
	private readonly PooledDictionary<int, bool> _LastButtonValues;

	/// <summary>What was written last before the slot was given up, for <see cref="RestoreValues"/>.</summary>
	private readonly Dictionary<Axis, int> _AxisValuesBefore = [];

	private readonly Dictionary<int, bool> _ButtonValuesBefore = [];

	/// <summary>Another one only in tests.</summary>
	internal IVJoyDriver Driver { private get; init; } = VJoyDriver.Instance;

	public const uint MaxButtonCount = 128;
	static uint IOutputDeviceWithFactory<VJoyDevice>.MaxButtonCount => MaxButtonCount;

	public static VJoyDeviceFactory Factory => VJoyDeviceFactory.Instance;
	static IOutputDeviceFactory<VJoyDevice> IOutputDeviceWithFactory<VJoyDevice>.Factory => Factory;

	public VJoyDevice(uint deviceId, FrozenDictionary<Axis, AxisLimits> axisLimits, int? inputDeviceId)
		: base(deviceId)
	{
		InputDeviceId = inputDeviceId;
		_AxisLimits = axisLimits;
		_LastAxisValues = new(axisLimits.Count);
		_LastButtonValues = new(128);
	}


	public override void SetAxisValue(Axis axis, double normalizedValue)
	{
		ThrowIfDisposed();
		ThrowIfFrozen();

		if (!_AxisLimits.TryGetValue(axis, out var limits))
		{
			throw new InvalidOperationException($"Axis '{axis}' was not initialized.");
		}

		normalizedValue = AxisArithmetic.Output(normalizedValue);
		var translated = limits.TranslateSigned(normalizedValue);

		if (_LastAxisValues.TryGetValue(axis, out var lastValue) && lastValue == translated)
		{
			return;
		}

		if (!Driver.SetAxis(translated, DeviceId, axis.GetVJoyAxisId()))
		{
			throw new InvalidOperationException($"Failed writing axis '{axis}' to vJoy device {DeviceId}.");
		}

		_LastAxisValues[axis] = translated;
	}

	public override void SetButtonState(int buttonNumber, bool pressed)
	{
		ThrowIfDisposed();
		ThrowIfFrozen();

		if (_LastButtonValues.TryGetValue(buttonNumber, out var lastState) && lastState == pressed)
		{
			return;
		}

		if (!Driver.SetBtn(pressed, DeviceId, (uint)buttonNumber))
		{
			throw new InvalidOperationException($"Failed writing button {buttonNumber} to vJoy device {DeviceId}.");
		}

		_LastButtonValues[buttonNumber] = pressed;
	}

	// Another feeder can take the slot from here on. The driver keeps what was written last.
	protected override void OnRelease() => Driver.RelinquishVJD(DeviceId);

	// Without ResetVJD, which would move every axis and release every button before the first frame.
	protected override void OnReclaim()
	{
		if (!Driver.AcquireVJD(DeviceId))
		{
			throw new OutputDeviceInUseException(
				$"Failed to acquire vJoy device {DeviceId} again. Current status: {VJoyNative.GetVJDStatus(DeviceId)}.", DeviceId);
		}

		// It may have been taken back before and given up again without being used. Then the values from before that still count.
		foreach (var (axis, value) in _LastAxisValues)
		{
			_AxisValuesBefore[axis] = value;
		}

		foreach (var (button, isPressed) in _LastButtonValues)
		{
			_ButtonValuesBefore[button] = isPressed;
		}

		// Whoever had it in between may have written anything, so the next frame writes everything.
		_LastAxisValues.Clear();
		_LastButtonValues.Clear();
	}

	public override void RestoreValues()
	{
		ThrowIfDisposed();
		if (IsReleased)
		{
			throw new InvalidOperationException($"vJoy device {DeviceId} was given up. Its values can only be written after it was taken back.");
		}

		foreach (var (axis, limits) in _AxisLimits)
		{
			if (_LastAxisValues.ContainsKey(axis))
			{
				continue;
			}

			var value = _AxisValuesBefore.TryGetValue(axis, out var before) ? before : limits.TranslateSigned(0);
			if (!Driver.SetAxis(value, DeviceId, axis.GetVJoyAxisId()))
			{
				throw new InvalidOperationException($"Failed writing axis '{axis}' to vJoy device {DeviceId}.");
			}

			_LastAxisValues[axis] = value;
		}

		for (var button = 1; button <= MaxButtonCount; button++)
		{
			if (_LastButtonValues.ContainsKey(button))
			{
				continue;
			}

			var isOwn = _ButtonValuesBefore.TryGetValue(button, out var isPressed);
			if (Driver.SetBtn(isPressed, DeviceId, (uint)button))
			{
				_LastButtonValues[button] = isPressed;
			}
			else if (isOwn)
			{
				throw new InvalidOperationException($"Failed writing button {button} to vJoy device {DeviceId}.");
			}

			// The slot may have fewer buttons, and then the driver refuses the rest.
		}
	}

	public override void ReleaseButtons()
	{
		if (Disposed || IsReleased)
		{
			return;
		}

		for (var button = 1; button <= MaxButtonCount; button++)
		{
			// One that the driver refuses is no reason to leave the others down.
			if (_LastButtonValues.GetValueOrDefault(button) && Driver.SetBtn(false, DeviceId, (uint)button))
			{
				_LastButtonValues[button] = false;
			}
		}
	}

	/// <summary>
	/// Lets every button of a slot go that nobody has, because whoever pressed them has ended without doing that. Axes stay where they are.
	/// </summary>
	/// <returns>False if somebody has the slot. Then nothing is touched.</returns>
	internal static bool ReleaseButtonsOf(uint deviceId, IVJoyDriver driver)
	{
		if (!driver.AcquireVJD(deviceId))
		{
			return false;
		}

		try
		{
			for (var button = 1u; button <= MaxButtonCount; button++)
			{
				driver.SetBtn(false, deviceId, button);
			}
		}
		finally
		{
			driver.RelinquishVJD(deviceId);
		}

		return true;
	}

	protected override void OnDispose()
	{
		if (!IsReleased)
		{
			Driver.RelinquishVJD(DeviceId);
		}

		_LastAxisValues.Dispose();
		_LastButtonValues.Dispose();
	}
}