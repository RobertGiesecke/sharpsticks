namespace SharpSticks.InputAbstractions;

/// <summary>
/// The runtime side of a "button-like output": applies an aggregated pressed/released
/// state to a concrete sink. Built once from an <see cref="IButtonSinkContext"/> (so it
/// caches its device/synthesizer references) and then called every frame the state
/// changes — no per-frame lookup.
///
/// <para>Level sinks (vJoy button, keyboard key, mouse button) act on both edges. The
/// scroll sink is edge-only: <c>SetButtonState(true)</c> emits one wheel increment and
/// <c>SetButtonState(false)</c> is a no-op.</para>
/// </summary>
/// <remarks>
/// <para>
/// A sink of your own that opens something, such as a device, also implements <see cref="IDisposable"/>. Letting go and
/// closing are two things: at the end of a run the runtime sets whatever is pressed to released, and closes the sink
/// afterwards. So closing changes nothing at the device, but waits until the last state has reached it.
/// </para>
/// <para>
/// When a profile is applied anew, the sinks of the new version are made while the old ones are still open. For the same
/// device they should share one connection and count who uses it. What both versions press, with equal targets, is pressed
/// in the new sink before the old one is closed, and is never let go in between. Everything else is let go in the old one
/// first.
/// </para>
/// </remarks>
public interface IButtonStateSink
{
    /// <summary>
    /// Called on the frame loop, only when the state changes. It must not wait for a device, and shouldn't allocate: a
    /// slow device gets a thread of its own, which writes the newest state.
    /// </summary>
    void SetButtonState(bool pressed);
}
