namespace SharpSticks.App;

/// <summary>The app ends, because the user quits or logs off. A process that stayed would hold its output devices.</summary>
/// <param name="automation">Null where programs start nothing.</param>
/// <param name="supervisor">Has the processes.</param>
internal sealed class AppEnd(ProfileAutomation? automation, ProfileSupervisor supervisor)
{
	/// <summary>Completes when no profile has a process anymore. None starts afterwards.</summary>
	public Task StopAllAsync()
	{
		// First, because it would start the next one as soon as one has stopped.
		automation?.Dispose();
		return supervisor.EndAsync();
	}

	/// <param name="close">Closes the window, at the very end: the app goes with it.</param>
	public async Task QuitAsync(Action close)
	{
		try
		{
			await StopAllAsync().ConfigureAwait(false);
		}
		finally
		{
			close();
		}
	}
}
