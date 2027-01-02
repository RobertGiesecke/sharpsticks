namespace SharpSticks.App;

/// <summary>Whether the app starts when the user logs in. The menu of the icon and the settings page of the editor both read and set it here, so they say the same.</summary>
internal interface IStartAtLogin
{
	/// <exception cref="IOException">The system doesn't take it.</exception>
	/// <exception cref="UnauthorizedAccessException">The same.</exception>
	bool IsEnabled { get; set; }
}

/// <summary>
/// For looking at the page and checking it: SHARPSTICKS_LOGIN_FILE names a file that is there while "start at login"
/// is on. Nothing of the system is touched.
/// </summary>
internal sealed class StartAtLoginFile(string path) : IStartAtLogin
{
	public static StartAtLoginFile? FromEnvironment() =>
		Environment.GetEnvironmentVariable("SHARPSTICKS_LOGIN_FILE") is { Length: > 0 } path ? new(path) : null;

	public bool IsEnabled
	{
		get => File.Exists(path);
		set
		{
			if (value)
			{
				File.WriteAllText(path, string.Empty);
			}
			else
			{
				File.Delete(path);
			}
		}
	}
}

/// <summary>
/// Start at login on a Linux desktop: a .desktop file in the user's autostart folder, which GNOME, KDE and the others
/// read (the XDG autostart specification). Needs no administrator, like the Run key on Windows.
/// </summary>
/// <param name="configHome">The user's folder for settings, see <see cref="DefaultConfigHome"/>.</param>
/// <param name="executable">The program to start.</param>
/// <param name="options">How this run was started. Switched on, the next login starts it in the same way.</param>
//TODO: never tried on a real Linux desktop: log in with the entry there, and see the app run without a terminal.
internal sealed class AutostartEntry(string configHome, string executable, TrayOptions? options = null) : IStartAtLogin
{
	public const string FileName = "sharpsticks.desktop";

	/// <summary>XDG_CONFIG_HOME if it is a full path, as its specification wants, and ~/.config otherwise.</summary>
	public static string DefaultConfigHome => ConfigHomeOf(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"),
		Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

	internal static string ConfigHomeOf(string? xdgConfigHome, string home) =>
		xdgConfigHome is { Length: > 0 } && xdgConfigHome[0] == '/' ? xdgConfigHome : home.TrimEnd('/', '\\') + "/.config";

	public string File => $"{configHome.TrimEnd('/', '\\')}/autostart/{FileName}";

	/// <summary>No terminal: the app then runs without its menu, and a second start opens the editor. This one doesn't, because of the option.</summary>
	public string Content =>
		$"""
		[Desktop Entry]
		Type=Application
		Name=SharpSticks
		Comment=Runs joystick profiles with their programs
		{ExecKey}{(options ?? new()).CommandOf(Quote(executable))}{AtLogin}
		Terminal=false

		""".ReplaceLineEndings("\n");

	private const string ExecKey = "Exec=";
	private const string AtLogin = " " + TrayOptions.AtLoginOption;

	/// <summary>False if another copy of the program is registered, so that switching it on takes over. An entry without <see cref="AtLogin"/> is from before there was one.</summary>
	public bool IsEnabled
	{
		get
		{
			try
			{
				return System.IO.File.ReadLines(File).Any(line => line.StartsWith(ExecKey, StringComparison.Ordinal)
					&& TrayOptions.IsCommandOf(Quote(executable), line.EndsWith(AtLogin, StringComparison.Ordinal) ? line[ExecKey.Length..^AtLogin.Length] : line[ExecKey.Length..], StringComparison.Ordinal));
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
