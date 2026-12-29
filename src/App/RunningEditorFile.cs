namespace SharpSticks.App;

/// <summary>
/// Where the app that runs says how its editor is reached, for systems without a tray icon: a second start reads it
/// and opens the editor, also when the first one runs without a terminal after a login.
/// </summary>
/// <param name="folder">A folder that only the user can read: the address lets anybody in.</param>
internal sealed class RunningEditorFile(string folder)
{
	private string File => Path.Combine(folder, "editor-url");

	/// <summary>XDG_RUNTIME_DIR, which is the user's alone and gone after the logout. A folder for temporary files otherwise.</summary>
	public static string DefaultFolder => FolderOf(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"), Path.GetTempPath(), Environment.UserName);

	internal static string FolderOf(string? runtimeFolder, string temporaryFolder, string user) =>
		runtimeFolder is { Length: > 0 } ? Path.Combine(runtimeFolder, "sharpsticks") : Path.Combine(temporaryFolder, $"sharpsticks-{user}");

	public void Write(string url)
	{
		if (OperatingSystem.IsWindows())
		{
			Directory.CreateDirectory(folder);
			System.IO.File.WriteAllText(File, url);
			return;
		}

		// Nobody else may read it, wherever the folder is.
		Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		System.IO.File.Delete(File);
		using var stream = new FileStream(File, new FileStreamOptions
		{
			Mode = FileMode.CreateNew,
			Access = FileAccess.Write,
			UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
		});
		using var writer = new StreamWriter(stream);
		writer.Write(url);
	}

	/// <summary>Null if no app has written one.</summary>
	public string? Read()
	{
		try
		{
			return System.IO.File.ReadAllText(File).Trim() is { Length: > 0 } url ? url : null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public void Remove()
	{
		try
		{
			System.IO.File.Delete(File);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// It is only read while an app runs.
		}
	}
}
