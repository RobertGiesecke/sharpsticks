using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Writes which programs the steps of profiles may start on this PC. The programs that run a profile only read it.</summary>
/// <param name="path">For tests.</param>
internal sealed class ProgramPermissionStore(string? path = null) : IProgramPermissionStore
{
	private readonly string _Path = path ?? ProgramPermissionFile.DefaultPath;
	private readonly ProgramPermissionFile _File = new(path ?? ProgramPermissionFile.DefaultPath);
	private readonly Lock _Gate = new();

	public bool? Find(ProgramPermission command) => _File.Find(command);

	public void Set(ProgramPermission command)
	{
		lock (_Gate)
		{
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(_Path)!);
				SafeWrite.Replace(_Path, _File.With(command) + "\n");
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				throw ProgramPermissionFile.Problem($"This can’t be stored: {exception.Message}");
			}
		}
	}
}
