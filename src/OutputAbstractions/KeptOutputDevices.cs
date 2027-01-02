using Collections.Pooled;
using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.OutputAbstractions;

/// <summary>
/// Opens each output device once and hands the same one out again, so that a runtime built with
/// <see cref="DeviceOwnership.Caller"/> can be replaced by another one without the device being closed in between.
/// Disposing it closes the devices.
/// </summary>
/// <remarks>
/// A device is opened for what the first request asks. A later build that needs more of it, such as an axis that
/// the device was not made with, fails when it writes there: whoever replaces a runtime has to check that the
/// outputs are still the same, and start over otherwise.
/// </remarks>
public sealed class KeptOutputDevices<TOutputDevice>(IOutputDeviceFactory<TOutputDevice> inner) : IOutputDeviceFactory<TOutputDevice>, IDisposable
	where TOutputDevice : OutputDevice
{
	private readonly Dictionary<uint, TOutputDevice> _Devices = [];

	public IInputSynthesizer? InputSynthesizer => inner.InputSynthesizer;

	public IMacroHost? CreateMacroHost() => inner.CreateMacroHost();

	/// <summary>The devices that are open.</summary>
	public IReadOnlyCollection<TOutputDevice> Devices => _Devices.Values;

	public PooledList<TOutputDevice> EnumerateConnectedOutputDevices(
		IReadOnlyCollection<OutputDeviceRequest> requests,
		IReadOnlyList<JoystickDevice> availableInputs)
	{
		using var missing = new PooledList<OutputDeviceRequest>(requests.Count);
		foreach (var request in requests)
		{
			if (!_Devices.ContainsKey(request.DeviceId))
			{
				missing.Add(request);
			}
		}

		if (missing.Count != 0)
		{
			using var opened = inner.EnumerateConnectedOutputDevices(missing, availableInputs);
			foreach (var device in opened)
			{
				_Devices.Add(device.DeviceId, device);
			}
		}

		var devices = new PooledList<TOutputDevice>(requests.Count);
		foreach (var request in requests)
		{
			devices.Add(_Devices[request.DeviceId]);
		}

		return devices;
	}

	public ImmutableArray<AvailableOutputDevice> EnumerateAvailableOutputs() => inner.EnumerateAvailableOutputs();

	public AvailableOutputDevice DescribeDeclaredOutput(uint deviceId, ImmutableArray<Axis> axes, uint buttonCount) =>
		inner.DescribeDeclaredOutput(deviceId, axes, buttonCount);

	public void Dispose()
	{
		foreach (var device in _Devices.Values)
		{
			device.Dispose();
		}

		_Devices.Clear();
	}
}
