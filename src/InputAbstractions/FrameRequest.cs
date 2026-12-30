namespace SharpSticks.InputAbstractions;

/// <summary>
/// For a modifier whose output only goes on changing for a while after its input has stopped. It asks in each frame
/// whether another one is needed, and the runtime waits for the next event again as soon as nobody has asked.
/// One that never comes to rest is an <see cref="IContinuousRuntimeModifier"/> instead.
/// </summary>
/// <remarks>From <see cref="IRuntimeContext.FrameRequest"/>. Only the thread of the frames uses it.</remarks>
public sealed class FrameRequest
{
	/// <summary>
	/// Set by a modifier in a frame that is not the last one it needs, and not in <see cref="ApplyMode.Peek"/>. The
	/// runtime takes it back before each frame. Set at first: what a new runtime took over may be on its way.
	/// </summary>
	public bool IsWanted { get; set; } = true;
}