namespace SharpSticks.App;

/// <summary>Ends the app from the editor, where there is no icon to do it with, and perhaps no terminal either.</summary>
/// <param name="stopProfiles">Completes when no profile has a process anymore.</param>
internal sealed class EditorQuit(Func<Task> stopProfiles)
{
	private readonly TaskCompletionSource _Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private int _HasBegun;

	/// <summary>Tells the pages that the app ends, and completes when they know it.</summary>
	public Func<Task> LeavePages { get; set; } = static () => Task.CompletedTask;

	/// <summary>Completes when all is done and the process can end.</summary>
	public Task Ended => _Ended.Task;

	/// <summary>Returns at once. Only the first call counts.</summary>
	public void Begin()
	{
		if (Interlocked.Exchange(ref _HasBegun, 1) == 0)
		{
			_ = Task.Run(EndAsync);
		}
	}

	private async Task EndAsync()
	{
		try
		{
			await stopProfiles().ConfigureAwait(false);
		}
		finally
		{
			try
			{
				await LeavePages().ConfigureAwait(false);
			}
			finally
			{
				// Whatever went wrong before: the user wants it to end.
				_Ended.SetResult();
			}
		}
	}
}
