using System.Diagnostics;

namespace SharpSticks.Profiles;

/// <summary>Reads a file that may be replaced at this moment. The app does that with a profile's file at each edit.</summary>
public static class SafeRead
{
	private const int SharingViolation = unchecked((int)0x80070020);
	private static readonly TimeSpan _Wait = TimeSpan.FromMilliseconds(5);

	/// <summary>On a busy PC the one that replaces the file can be stopped in the middle of it, until it is its turn again.</summary>
	private static readonly TimeSpan _Limit = TimeSpan.FromSeconds(1);

	/// <summary>Somebody else has the file open. It is there, and most likely can be read again in a moment.</summary>
	public static bool IsInUse(IOException exception) => exception.HResult == SharingViolation;

	/// <summary>
	/// Whoever moves another file over this one has it open for deleting for a moment, and Windows only lets those read it then who
	/// allow that. Others can have it for themselves, such as a virus scanner, which is over in a moment.
	/// </summary>
	/// <exception cref="IOException">It can't be read, or somebody keeps it for longer.</exception>
	/// <exception cref="UnauthorizedAccessException">As above.</exception>
	public static string Text(string path)
	{
		var start = Stopwatch.GetTimestamp();
		while (true)
		{
			try
			{
				using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 1);
				using var reader = new StreamReader(stream);
				return reader.ReadToEnd();
			}
			catch (IOException exception) when (IsInUse(exception) && Stopwatch.GetElapsedTime(start) < _Limit)
			{
				Thread.Sleep(_Wait);
			}
		}
	}
}
