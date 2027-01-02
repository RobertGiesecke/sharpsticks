namespace SharpSticks.OutputAbstractions;

public interface IOutputRuntimeContext<TInputDevice, TOutputDevice> : IRuntimeContext<TInputDevice>, IDisposable
	where TInputDevice : JoystickDevice
	where TOutputDevice : OutputDevice
{
	string Name { get; }
	ImmutableArray<TOutputDevice> OutputDevices { get; }
	void Run(CancellationToken cancellationToken, DebugLogger? debugLogger = null);

	/// <summary>
	/// The same as <see cref="IDisposable.Dispose"/>, except that the sources, outputs and connections of extensions stay open. Their
	/// outputs are released already. It is for a runtime that has just been replaced by another one on the same thread: closing a
	/// connection can take long, and the new one shouldn't wait for it.
	/// </summary>
	/// <returns>Closes the rest. Dispose it once, on any thread.</returns>
	IDisposable DisposeAllButExtensions();

	/// <summary>
	/// Process exactly one frame: read every device's current state and apply
	/// all button/axis routes. Intended for deterministic tests; production
	/// code should use <see cref="Run"/>, which waits on device WaitHandles.
	/// </summary>
	void ProcessFrame(DebugLogger? debugLogger = null);

	/// <summary>
	/// The <see cref="Run"/> loop's next wait timeout in milliseconds (<see cref="Timeout.Infinite"/>
	/// = wait for a device event). Floored to <c>UpdateInterval</c> while a continuous
	/// integrator is active. Exposed so tests can assert the steady-tick behavior without
	/// driving the real wait loop.
	/// </summary>
	int ComputeWaitTimeoutMs();

	/// <summary>Whether <see cref="Pause"/> was called and <see cref="Resume"/> wasn't yet.</summary>
	bool IsPaused { get; }

	/// <summary>
	/// Lets everything go, without anything happening because of it: macros end without their release part, keys,
	/// mouse buttons and output buttons go up, and each output axis goes to what its route gives for a neutral input,
	/// or to what <c>WhilePaused</c> says. The layer stays. <see cref="Run"/> does this by itself for
	/// <c>PauseWhen</c> and <c>PauseUnless</c>; call it only if you call <see cref="ProcessFrame"/> yourself, and
	/// then no frame until <see cref="Resume"/>.
	/// </summary>
	void Pause();

	/// <summary>
	/// Goes on with one frame: positions are read fresh, layer holds follow the buttons as they are now, and a
	/// button that is down is no new press.
	/// </summary>
	void Resume(DebugLogger? debugLogger = null);

	/// <summary>
	/// The ids of the input devices that the routes read: those of <see cref="IRuntimeContext{TInputDevice}.Devices"/>
	/// and those that were missing when the runtime was built (<see cref="MissingDevices.Unavailable"/>). Routes point to
	/// these ids and never to an object, so only the device behind an id changes.
	/// </summary>
	ImmutableArray<int> DeviceSlotIds { get; }

	/// <summary>Whether a device is behind the id now. From any thread.</summary>
	bool HasDevice(int slotId);

	/// <summary>
	/// Puts a device behind an id, or with null takes it away. From any thread: it takes effect between two frames,
	/// and a frame runs at once. The device belongs to the runtime from here on, which closes the one it replaces.
	/// Nothing else changes: the selected layer, what modifiers and macros remember, and all other devices carry on.
	/// Buttons that are held on the new device when it is first read count from their next press.
	/// </summary>
	/// <param name="slotId">One of <see cref="DeviceSlotIds"/>.</param>
	/// <param name="device">Opened and ready to be read. Its own id doesn't matter.</param>
	void SetDevice(int slotId, TInputDevice? device);

	/// <summary>
	/// Raised by the frame loop, with one of <see cref="DeviceSlotIds"/>. A handler must return at once, and it
	/// may call <see cref="SetDevice"/>.
	/// </summary>
	event Action<int, InputDeviceStatus>? DeviceStatusChanged;

	/// <summary>
	/// The button that pauses has begun to do that, or no longer does. Raised on the thread of the loop, which goes on afterwards: once when
	/// the loop begins, and then with each change. Never raised by a runtime that nothing pauses.
	/// </summary>
	event Action<bool>? PauseButtonChanged;
}