namespace SharpSticks.App;

/// <summary>Replaces a file as a whole, so that a crash leaves either the old or the new one.</summary>
internal static class SafeWrite
{
	/// <summary>For a second: a busy PC can keep the reader that long.</summary>
	private const int Tries = 50;
	private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(20);

	/// <summary>
	/// Written next to the file and moved over it. While another program reads the old one, such as a backup or a
	/// virus scanner, Windows refuses that. Edits are saved all the time, so this happens, and is over in a moment.
	/// </summary>
	/// <exception cref="IOException">It can't be written, or somebody keeps it open for longer.</exception>
	/// <exception cref="UnauthorizedAccessException">As above.</exception>
	public static void Replace(string path, string text)
	{
		var temporary = path + ".new";
		File.WriteAllText(temporary, text);
		for (var left = Tries;; left--)
		{
			try
			{
				File.Move(temporary, path, overwrite: true);
				return;
			}
			catch (Exception exception) when (left > 1 && exception is IOException or UnauthorizedAccessException)
			{
				Thread.Sleep(Wait);
			}
		}
	}
}
