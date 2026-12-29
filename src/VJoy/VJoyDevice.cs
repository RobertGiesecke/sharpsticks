using Collections.Pooled;

namespace SharpSticks.VJoy;

public sealed class VJoyDevice : OutputDevice, IOutputDeviceWithFactory<VJoyDevice>
{
	private readonly FrozenDictionary<Axis, AxisLimits> _AxisLimits;
	private readonly PooledDictionary<Axis, int> _LastAxisValues;
	private readonly PooledDictionary<int, bool> _LastButtonValues;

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

		if (!VJoyNative.SetAxis(translated, DeviceId, axis.GetVJoyAxisId()))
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

		if (!VJoyNative.SetBtn(pressed, DeviceId, (uint)buttonNumber))
		{
			throw new InvalidOperationException($"Failed writing button {buttonNumber} to vJoy device {DeviceId}.");
		}

		_LastButtonValues[buttonNumber] = pressed;
	}

	// Another feeder can take the slot from here on. The driver keeps what was written last.
	protected override void OnRelease() => VJoyNative.RelinquishVJD(DeviceId);

	// Without ResetVJD, which would move every axis and release every button before the first frame.
	protected override void OnReclaim()
	{
		if (!VJoyNative.AcquireVJD(DeviceId))
		{
			throw new InvalidOperationException(
				$"Failed to acquire vJoy device {DeviceId} again. Current status: {VJoyNative.GetVJDStatus(DeviceId)}.");
		}

		// Whoever had it in between may have written anything, so the next frame writes everything.
		_LastAxisValues.Clear();
		_LastButtonValues.Clear();
	}

	protected override void OnDispose()
	{
		if (!IsReleased)
		{
			VJoyNative.RelinquishVJD(DeviceId);
		}

		_LastAxisValues.Dispose();
		_LastButtonValues.Dispose();
	}
}