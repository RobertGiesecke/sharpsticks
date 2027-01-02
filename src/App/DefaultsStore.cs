using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Writes what is set for all profiles of this PC. The programs that run a profile only read it.</summary>
/// <param name="path">For tests.</param>
internal sealed class DefaultsStore(string? path = null) : IEditorDefaults
{
	private readonly string _Path = path ?? DefaultsFile.DefaultPath;
	private readonly Lock _Gate = new();

	public StoredDefaults Read()
	{
		lock (_Gate)
		{
			return DefaultsFile.Read(_Path);
		}
	}

	public void Change(Func<StoredDefaults, StoredDefaults> change)
	{
		lock (_Gate)
		{
			// One that can't be read is not overwritten.
			var before = DefaultsFile.Read(_Path);
			var after = change(before);
			if (after.Equals(before))
			{
				return;
			}

			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(_Path)!);
				SafeWrite.Replace(_Path, DefaultsFile.ToJson(after) + "\n");
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				throw new ProfileException(new ProfileProblem
				{
					Severity = ProblemSeverity.Error, Code = "defaults.write", Path = string.Empty,
					Message = $"What counts for all profiles can’t be stored: {exception.Message}",
				});
			}
		}
	}
}
