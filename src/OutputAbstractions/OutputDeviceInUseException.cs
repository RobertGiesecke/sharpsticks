namespace SharpSticks.OutputAbstractions;

/// <summary>Another program has an output device. It works as soon as that one gives it up.</summary>
/// <param name="message">What the driver says.</param>
/// <param name="deviceId">The number of the device.</param>
public sealed class OutputDeviceInUseException(string message, uint deviceId) : InvalidOperationException(message)
{
	public uint DeviceId => deviceId;
}
