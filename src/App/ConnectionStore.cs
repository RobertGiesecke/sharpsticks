using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Writes the connections of this PC. The programs that run a profile only read them.</summary>
/// <param name="path">For tests.</param>
internal sealed class ConnectionStore(string? path = null) : IEditorConnections
{
	private readonly string _Path = path ?? ConnectionFile.DefaultPath;
	private readonly Lock _Gate = new();

	/// <summary>Another connection, setting or passphrase is stored.</summary>
	public event Action? Changed;

	public StoredConnections Read()
	{
		lock (_Gate)
		{
			return ConnectionFile.Read(_Path);
		}
	}

	public void Change(Func<StoredConnections, StoredConnections> change)
	{
		lock (_Gate)
		{
			// One that can't be read is not overwritten.
			var before = ConnectionFile.Read(_Path);
			var after = change(before);
			if (ReferenceEquals(before, after))
			{
				return;
			}

			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(_Path)!);
				SafeWrite.Replace(_Path, ConnectionFile.ToJson(after) + "\n", isPrivate: true);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				throw new ProfileException(new ProfileProblem
				{
					Severity = ProblemSeverity.Error, Code = "connections.write", Path = string.Empty,
					Message = $"The connections of this PC can’t be stored: {exception.Message}",
				});
			}
		}

		Changed?.Invoke();
	}
}
