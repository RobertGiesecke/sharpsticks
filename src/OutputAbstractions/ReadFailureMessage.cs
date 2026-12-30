namespace SharpSticks.OutputAbstractions;

/// <summary>
/// Writes to the standard error output why something can't be read. Not in the frame that finds out: whoever reads the
/// output can keep the writer waiting. There is one per device, made before the first frame.
/// </summary>
internal sealed class ReadFailureMessage : IThreadPoolWorkItem
{
	private string? _Text;

	/// <summary>Returns at once.</summary>
	public void Write(string text)
	{
		// One that still waits is replaced: the newest reason is the one that counts.
		if (Interlocked.Exchange(ref _Text, text) is null)
		{
			ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
		}
	}

	/// <summary>Writes what is still waiting, also when the runtime ends.</summary>
	public void Execute()
	{
		if (Interlocked.Exchange(ref _Text, null) is { } text)
		{
			Console.Error.WriteLine(text);
		}
	}
}
