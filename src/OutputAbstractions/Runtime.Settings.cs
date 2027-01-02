namespace SharpSticks.OutputAbstractions;

// Settings that are set once, and followed by everything that uses them.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>Null in a setup that sets none. Then everything has the usual values, and nothing can change.</summary>
	private readonly SettingsSource? _Settings;

	/// <inheritdoc cref="IRuntimeContext.Follow{T}"/>
	public FollowedSettings<T> Follow<T>(T? chosen = null) where T : SharedSettings<T>, new()
	{
		var followed = new FollowedSettings<T>(chosen);
		_Settings?.Add(followed);
		return followed;
	}

}
