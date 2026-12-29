namespace SharpSticks.InputAbstractions;

/// <summary>Says when an input device may have been plugged in or pulled out.</summary>
public interface IDeviceWatcher : IDisposable
{
	/// <summary>
	/// A hint and nothing more: it is always followed by an enumeration, which says what is there. Raised on a thread
	/// of the watcher, several times for one plug, and also for devices that are none of the listener's business. A
	/// handler must return at once.
	/// </summary>
	event Action? DevicesMayHaveChanged;
}
