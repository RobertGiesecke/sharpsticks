namespace SharpSticks.VJoy;

/// <summary>What <see cref="VJoyDevice"/> does with its slot, so that tests can see it without the driver.</summary>
internal interface IVJoyDriver
{
	bool AcquireVJD(uint deviceId);
	void RelinquishVJD(uint deviceId);
	bool SetAxis(int value, uint deviceId, uint axisUsage);
	bool SetBtn(bool pressed, uint deviceId, uint buttonNumber);

	/// <param name="value">The angle in hundredths of a degree, clockwise from up, or -1 at rest.</param>
	/// <param name="deviceId">The slot.</param>
	/// <param name="hatNumber">From 1.</param>
	bool SetContPov(int value, uint deviceId, byte hatNumber);
}

internal sealed class VJoyDriver : IVJoyDriver
{
	public static VJoyDriver Instance { get; } = new();

	public bool AcquireVJD(uint deviceId) => VJoyNative.AcquireVJD(deviceId);
	public void RelinquishVJD(uint deviceId) => VJoyNative.RelinquishVJD(deviceId);
	public bool SetAxis(int value, uint deviceId, uint axisUsage) => VJoyNative.SetAxis(value, deviceId, axisUsage);
	public bool SetBtn(bool pressed, uint deviceId, uint buttonNumber) => VJoyNative.SetBtn(pressed, deviceId, buttonNumber);
	public bool SetContPov(int value, uint deviceId, byte hatNumber) => VJoyNative.SetContPov(value, deviceId, hatNumber);
}
