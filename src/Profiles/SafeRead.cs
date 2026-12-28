namespace SharpSticks.Profiles;

/// <summary>Reads a file that may be replaced at this moment. The app does that with a profile's file at each edit.</summary>
public static class SafeRead
{
	private const int SharingViolation = unchecked((int)0x80070020);
	private const int Tries = 20;
	private static readonly TimeSpan _Wait = TimeSpan.FromMilliseconds(5);

	/// <summary>Windows refuses to open a file while another one is moved over it, which is over in a moment.</summary>
	/// <exception cref="IOException">It can't be read, or somebody keeps it for longer.</exception>
	/// <exception cref="UnauthorizedAccessException">As above.</exception>
	public static string Text(string path)
	{
		for (var left = Tries;; left--)
		{
			try
			{
				return File.ReadAllText(path);
			}
			catch (IOException exception) when (left > 1 && exception.HResult == SharingViolation)
			{
				Thread.Sleep(_Wait);
			}
		}
	}
}
