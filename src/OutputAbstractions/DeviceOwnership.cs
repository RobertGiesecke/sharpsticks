namespace SharpSticks.OutputAbstractions;

/// <summary>Who closes the devices of a runtime.</summary>
public enum DeviceOwnership
{
	/// <summary>
	/// The runtime: building it closes the connected devices it doesn't use, and all of them if it fails. When it
	/// stops running, it releases the keys and mouse buttons it holds and closes its output devices, and
	/// disposing it closes the input devices.
	/// </summary>
	Runtime,

	/// <summary>
	/// Whoever built it. The runtime closes neither input nor output devices and releases nothing by itself, so that
	/// another runtime can be built on the same devices and take over without the outputs letting go, see
	/// <see cref="IHandoverRuntime"/>. Give the builds an output device factory that hands out the same devices
	/// again, such as <see cref="KeptOutputDevices{TOutputDevice}"/>, and the same
	/// <see cref="SharpSticks.InputSynthesis.HeldInputSynthesizer"/>.
	/// </summary>
	Caller,
}

/// <summary>A runtime that can take the outputs over from the one it replaces, or give them up for a while.</summary>
public interface IHandoverRuntime
{
	/// <summary>
	/// Takes the place of another runtime on the same output devices, between two frames: the other one has stopped
	/// running and is not disposed yet. Goes on in its layer and with what it kept (see
	/// <see cref="ITraceableRuntime.ContinueFrom"/>), processes one frame, and then releases every output button,
	/// key and mouse button that the other one held and this one doesn't. Axes that this one doesn't drive keep
	/// their value. What a modifier held, such as the offset of a blended curve, starts over.
	/// </summary>
	/// <param name="previous">Built with <see cref="DeviceOwnership.Caller"/> on the same devices and synthesizer.</param>
	void TakeOverFrom(IHandoverRuntime previous);

	/// <summary>Releases every key and mouse button that the runtime holds down. Only while it doesn't run.</summary>
	void ReleaseHeldInputs();

	/// <summary>
	/// Gives the output devices up, for another process that needs them, and releases held keys and mouse buttons.
	/// The runtime stays as it is. Only while it doesn't run.
	/// </summary>
	void ReleaseOutputs();

	/// <summary>
	/// Takes the output devices back after <see cref="ReleaseOutputs"/>. The next frame writes every output again.
	/// </summary>
	/// <exception cref="InvalidOperationException">A device is taken. None is claimed then.</exception>
	void ReclaimOutputs();

	/// <summary>
	/// What a runtime in another process needs to go on from here. Only while this one doesn't run, and before
	/// <see cref="ReleaseOutputs"/>.
	/// </summary>
	/// <param name="names">For the toggles and virtual sticks of the mouse that are to go along.</param>
	RuntimeHandover CaptureHandover(HandoverNames? names = null);

	/// <summary>
	/// Takes the place of a runtime of another process that has given its output devices up, before the first frame:
	/// build this one with <see cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.KeepOutputValues"/>. Goes
	/// on in the other one's layer, or in the nearest one below it that is still there, and with what modifiers kept.
	/// Then processes one frame and releases every output button that the other one held and this one doesn't.
	/// </summary>
	/// <param name="handover">From <see cref="CaptureHandover"/> of the other one.</param>
	/// <param name="names">What this runtime has under the names that the other one gave. A name that only one of them has is left out.</param>
	void TakeOver(RuntimeHandover handover, HandoverNames? names = null);
}
