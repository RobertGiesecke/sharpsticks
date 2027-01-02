namespace Globals.Extensions;

/// <summary>Writes the name of the profile into a file for as long as it runs. A streaming program can show it.</summary>
[DeriveConfig("globals.nowRunning")]
[ProfileSwitch("Write the name of this profile into a file while it runs")]
public sealed record NowRunning : IProfileCompanion
{
	/// <summary>The file with its whole path. Its text is replaced.</summary>
	public required string FilePath { get; init; }

	public CompanionAnswer Start(CompanionRequest request)
	{
		try
		{
			File.WriteAllText(FilePath, request.ProfileName ?? "A profile without a name");
			return CompanionAnswer.Ready(new Running(FilePath));
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return CompanionAnswer.Failed($"The name can’t be written into {FilePath}.");
		}
	}

	private sealed class Running(string path) : IDisposable
	{
		public void Dispose() => File.WriteAllText(path, string.Empty);
	}
}
