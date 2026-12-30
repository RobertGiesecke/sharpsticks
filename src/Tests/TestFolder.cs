namespace SharpSticks.Tests;

/// <summary>A folder of a test.</summary>
internal static class TestFolder
{
	/// <summary>
	/// Deletes it with all that is in it. Windows lets go of the files of a program only a moment after somebody has ended it, so
	/// this tries again until then.
	/// </summary>
	/// <param name="path">It doesn't need to be there.</param>
	/// <param name="patience">After that it fails like <see cref="Directory.Delete(string, bool)"/>: something still uses the folder.</param>
	public static void Delete(string path, TimeSpan patience)
	{
		for (var begin = TimeProvider.System.GetTimestamp(); Directory.Exists(path);)
		{
			try
			{
				Directory.Delete(path, recursive: true);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && TimeProvider.System.GetElapsedTime(begin) < patience)
			{
				Thread.Sleep(50);
			}
		}
	}
}
