namespace SharpSticks.Profiles;

/// <summary>Says when another profile runs or none does. What runs is in <see cref="IProfileStore.List"/>.</summary>
public interface IProfileStatus
{
	/// <summary>Raised on any thread.</summary>
	event Action? Changed;
}

// The event profiles.status (library design, section 6c): the same list as profiles.get, each time a
// profile starts or stops. The page gets it without asking for it.
public sealed partial class EditorSession
{
	private bool _WatchesStatus;

	private void WatchStatus()
	{
		if (_WatchesStatus || Services.Status is not { } status || Push is null)
		{
			return;
		}

		_WatchesStatus = true;
		status.Changed += PushStatus;
		OnClose(() => status.Changed -= PushStatus);
	}

	private void PushStatus()
	{
		string message;
		try
		{
			message = Message("profiles.status", null, WriteProfiles);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProfileException)
		{
			// The profile folder can't be read right now. That must not reach whoever starts the profile.
			return;
		}

		Push!(message);
		PushAsking();
	}
}
