namespace SharpSticks.OutputAbstractions;

// Settings that are set once, and followed by everything that uses them.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <inheritdoc cref="IRuntimeContext.Follow{T}"/>
	//TODO: the levels behind it: named ones, the mode, the profile and this PC.
	public FollowedSettings<T> Follow<T>(T? chosen = null) where T : SharedSettings<T>, new() => new(chosen ?? new());
}