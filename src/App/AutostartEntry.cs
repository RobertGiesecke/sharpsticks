namespace SharpSticks.App;

/// <summary>
/// Start at login on a Linux desktop: a .desktop file in the user's autostart folder, which GNOME, KDE and the others
/// read (the XDG autostart specification). Needs no administrator, like the Run key on Windows.
/// </summary>
/// <param name="configHome">The user's folder for settings, see <see cref="DefaultConfigHome"/>.</param>
/// <param name="executable">The program to start.</param>
//TODO: never tried on a real Linux desktop: log in with the entry there, and see the app run without a terminal.
internal sealed class AutostartEntry(string configHome, string executable)
{
	public const string FileName = "sharpsticks.desktop";

	/// <summary>XDG_CONFIG_HOME if it is a full path, as its specification wants, and ~/.config otherwise.</summary>
	public static string DefaultConfigHome => ConfigHomeOf(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"),
		Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

	internal static string ConfigHomeOf(string? xdgConfigHome, string home) =>
		xdgConfigHome is { Length: > 0 } && xdgConfigHome[0] == '/' ? xdgConfigHome : home.TrimEnd('/', '\\') + "/.config";

	public string File => $"{configHome.TrimEnd('/', '\\')}/autostart/{FileName}";

	/// <summary>No terminal: the app then runs without its menu, and a second start opens the editor.</summary>
	public string Content =>
		$"""
		[Desktop Entry]
		Type=Application
		Name=SharpSticks
		Comment=Runs joystick profiles with their programs
		{ExecLine}
		Terminal=false

		""".ReplaceLineEndings("\n");

	private string ExecLine => $"Exec={Quote(executable)}";

	/// <summary>False if another copy of the program is registered, so that switching it on takes over.</summary>
	public bool IsEnabled
	{
		get
		{
			try
			{
				return System.IO.File.ReadLines(File).Contains(ExecLine, StringComparer.Ordinal);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				return false;
			}
		}
		set
		{
			if (value)
			{
				Directory.CreateDirectory(Path.GetDirectoryName(File)!);
				System.IO.File.WriteAllText(File, Content);
			}
			else
			{
				System.IO.File.Delete(File);
			}
		}
	}

	/// <summary>As the Exec key wants it: in double quotes, with a backslash before what a shell would read, and % doubled.</summary>
	internal static string Quote(string path)
	{
		var quoted = new System.Text.StringBuilder(path.Length + 8).Append('"');
		foreach (var character in path)
		{
			if (character is '"' or '`' or '$' or '\\')
			{
				quoted.Append('\\');
			}

			quoted.Append(character);
			if (character == '%')
			{
				quoted.Append('%');
			}
		}

		return quoted.Append('"').ToString();
	}
}
