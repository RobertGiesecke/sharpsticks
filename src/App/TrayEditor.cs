namespace SharpSticks.App;

/// <summary>How the app with the tray icon, or with the menu in a terminal, is started.</summary>
internal sealed class TrayOptions
{
	public const string NoEditorOption = "--no-editor";

	/// <summary>False: nothing listens on a port. Profiles still start, pause and stop with their programs.</summary>
	public bool HasEditor { get; init; } = true;

	/// <summary>In the entry that starts the app at login on Linux, where it opens the editor otherwise, see <see cref="FirstStart"/>.</summary>
	public const string AtLoginOption = "--at-login";

	public bool IsAtLogin { get; init; }

	/// <returns>Null if these arguments don't start that app.</returns>
	public static TrayOptions? FromArguments(ReadOnlySpan<string> arguments) => arguments switch
	{
		[] => new(),
		// Whatever comes with the link: any page in a browser can have one.
		[var first, ..] when StartLink.IsLink(first) => new(),
		[NoEditorOption] => new() { HasEditor = false },
		[AtLoginOption] => new() { IsAtLogin = true },
		[NoEditorOption, AtLoginOption] => new() { HasEditor = false, IsAtLogin = true },
		_ => null,
	};

	/// <summary>The command that starts the app in the same way.</summary>
	/// <param name="program">The exe, in quotes as the system wants them.</param>
	public string CommandOf(string program) => HasEditor ? program : $"{program} {NoEditorOption}";

	/// <summary>Whether a command starts this program as the app with the tray icon, with the editor or without.</summary>
	public static bool IsCommandOf(string program, string? command, StringComparison comparison) =>
		string.Equals(command, program, comparison) || string.Equals(command, $"{program} {NoEditorOption}", comparison);
}

/// <summary>The editor as the tray icon and the menu in a terminal offer it, also where the app runs without one.</summary>
internal sealed class TrayEditor : IDisposable
{
	/// <summary>What a second start says. Also true for an app that was published without the page.</summary>
	public const string RunsWithout = "SharpSticks is already running, without the editor.";

	/// <param name="options">How the app was started.</param>
	/// <param name="create">Makes the server. Never called for an app without the editor.</param>
	public TrayEditor(TrayOptions options, Func<EditorServer> create) => Server = options.HasEditor ? create() : null;

	/// <summary>Null if the app was started without the editor.</summary>
	public EditorServer? Server { get; }

	public bool CanOpen => Server is { IsAvailable: true };

	/// <summary>The entry in the tray menu. The ampersand marks the letter to press.</summary>
	public string MenuText => Server is null ? $"Open &editor (started with {TrayOptions.NoEditorOption})" : "Open &editor";

	/// <param name="page">As for <see cref="EditorServer.Open"/>.</param>
	public void Open(string? page = null)
	{
		if (CanOpen)
		{
			Server!.Open(page);
		}
	}

	/// <summary>The user has started the app again while this one runs.</summary>
	/// <param name="wantsEditor">False if that was with <see cref="TrayOptions.NoEditorOption"/>: then no editor opens.</param>
	/// <returns>What to say. Null if the editor was opened.</returns>
	public string? OnSecondStart(bool wantsEditor)
	{
		if (Server is null)
		{
			return RunsWithout;
		}

		if (!wantsEditor || !CanOpen)
		{
			return "SharpSticks is already running. Click this icon to pick a profile.";
		}

		Open();
		return null;
	}

	public void Dispose() => Server?.Dispose();
}