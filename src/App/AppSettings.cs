namespace SharpSticks.App;

/// <summary>The app's settings in one file next to the profile folder. Read anew each time, so it can be edited by hand.</summary>
internal sealed class AppSettingsFile(string path) : IAppSettings
{
	private readonly Lock _Gate = new();

	/// <summary>
	/// SHARPSTICKS_SETTINGS names another file. Otherwise it is next to the profile folder, so that trying things with
	/// other profiles doesn't touch the real settings either.
	/// </summary>
	public static string DefaultPath { get; } =
		Environment.GetEnvironmentVariable("SHARPSTICKS_SETTINGS") is { Length: > 0 } file
			? Path.GetFullPath(file)
			: Path.Combine(Path.GetDirectoryName(ProfileCatalog.DefaultFolder) ?? ProfileCatalog.DefaultFolder, "settings.json");

	public event Action? Changed;

	/// <summary>Empty if there is no file yet, and also if it can't be read: a broken file must not keep profiles from running.</summary>
	public AppSettingsDocument Read()
	{
		lock (_Gate)
		{
			try
			{
				return ReadFile();
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				return new();
			}
		}
	}

	/// <exception cref="IOException">Nobody knows what is in it, so it must not be written over.</exception>
	/// <exception cref="UnauthorizedAccessException">As above.</exception>
	private AppSettingsDocument ReadFile()
	{
		try
		{
			return SafeRead.TextOrNull(path) is { } text ? ProfileJson.ParseSettings(text) : new();
		}
		catch (ProfileException)
		{
			return new();
		}
	}

	public void Change(Func<AppSettingsDocument, AppSettingsDocument> change)
	{
		lock (_Gate)
		{
			try
			{
				var old = ReadFile();
				var changed = change(old);
				if (ProfileJson.Write(changed) == ProfileJson.Write(old))
				{
					return;
				}

				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				SafeWrite.Replace(path, ProfileJson.Write(changed) + "\n");
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				throw new ProfileException(new ProfileProblem
				{
					Severity = ProblemSeverity.Error, Code = "settings.write", Path = string.Empty,
					Message = $"The settings can't be saved: {exception.Message}",
				});
			}
		}

		Changed?.Invoke();
	}
}

/// <summary>Settings that are gone with the program, for tests and for looking at the page.</summary>
internal sealed class AppSettingsInMemory : IAppSettings
{
	private AppSettingsDocument _Document = new();

	public event Action? Changed;

	public AppSettingsDocument Read() => Volatile.Read(ref _Document);

	public void Change(Func<AppSettingsDocument, AppSettingsDocument> change)
	{
		Volatile.Write(ref _Document, change(Read()));
		Changed?.Invoke();
	}
}
