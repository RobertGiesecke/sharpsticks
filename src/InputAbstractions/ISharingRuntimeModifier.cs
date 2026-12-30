namespace SharpSticks.InputAbstractions;

/// <summary>
/// The modifiers of several routes that work with one state, such as the two halves of a fine axis. It stands still only
/// while none of these routes works, so the runtime calls <see cref="ISuspendableRuntimeModifier.SkipInactiveTime"/> on
/// one of them, and only for that time.
/// </summary>
internal interface ISharingRuntimeModifier : ISuspendableRuntimeModifier
{
	/// <summary>The same object for all of them.</summary>
	object SharedState { get; }

	/// <summary>
	/// Between two frames, when one of the routes begins to work again: what another one has worked out in the last frame
	/// is not for it.
	/// </summary>
	void BeginFrame();
}