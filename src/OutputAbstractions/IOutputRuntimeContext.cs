namespace SharpSticks.OutputAbstractions;

public interface IOutputRuntimeContext<TInputDevice, TOutputDevice> : IRuntimeContext<TInputDevice>, IDisposable
	where TInputDevice : JoystickDevice
	where TOutputDevice : OutputDevice
{
	string Name { get; }
	ImmutableArray<TOutputDevice> OutputDevices { get; }
	void Run(CancellationToken cancellationToken, DebugLogger? debugLogger = null);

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
}