namespace SharpSticks.VJoy;

/// <summary>What <see cref="VJoyDevice"/> does with its slot, so that tests can see it without the driver.</summary>
internal interface IVJoyDriver
{
	bool AcquireVJD(uint deviceId);
	void RelinquishVJD(uint deviceId);
	bool SetAxis(int value, uint deviceId, uint axisUsage);
	bool SetBtn(bool pressed, uint deviceId, uint buttonNumber);
}

internal sealed class VJoyDriver : IVJoyDriver
{
	public static VJoyDriver Instance { get; } = new();

	public bool AcquireVJD(uint deviceId) => VJoyNative.AcquireVJD(deviceId);
	public void RelinquishVJD(uint deviceId) => VJoyNative.RelinquishVJD(deviceId);
	public bool SetAxis(int value, uint deviceId, uint axisUsage) => VJoyNative.SetAxis(value, deviceId, axisUsage);
	public bool SetBtn(bool pressed, uint deviceId, uint buttonNumber) => VJoyNative.SetBtn(pressed, deviceId, buttonNumber);
}
