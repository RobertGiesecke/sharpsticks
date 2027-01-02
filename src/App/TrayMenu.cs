namespace SharpSticks.App;

/// <summary>What a line of the menu of the tray icon does.</summary>
internal enum TrayCommand
{
	/// <summary>Nothing: a separator, or a text that only says something.</summary>
	None,
	Profile,
	Automatic,
	Stop,
	StopAll,
	OpenEditor,
	Settings,
	OpenFolder,
	StartAtLogin,
	Quit,

	/// <summary>Opens <see cref="TrayLine.More"/>.</summary>
	Question,

	/// <summary>Lets the packages of <see cref="TrayLine.Request"/> run, and starts the profile.</summary>
	Allow,
}

/// <summary>A line of the menu of the tray icon.</summary>
/// <param name="Command">What it does.</param>
/// <param name="Text">An ampersand marks the letter to press, and a real one is there twice. Empty for a separator.</param>
internal readonly record struct TrayLine(TrayCommand Command, string Text)
{
	public static TrayLine Separator => new(TrayCommand.None, string.Empty);

	public bool IsSeparator => Text.Length == 0;

	/// <summary>Null for a line that never has a mark.</summary>
	public bool? IsChecked { get; init; }

	public bool IsEnabled { get; init; } = true;

	/// <summary>For <see cref="TrayCommand.Profile"/>.</summary>
	public ProfileEntry? Profile { get; init; }

	/// <summary>For <see cref="TrayCommand.Question"/>: the menu beside it, in which nothing opens another one.</summary>
	public ImmutableArray<TrayLine> More { get; init; }

	/// <summary>For <see cref="TrayCommand.Allow"/>, and for the line that opens the menu with it.</summary>
	public PackageRequest? Request { get; init; }

	/// <summary>An ampersand marks the letter to press, so one in a name has to be doubled.</summary>
	public static string Escape(string text) => text.Replace("&", "&&").ReplaceLineEndings(" ").Replace('\t', ' ');
}

/// <summary>The menu of the tray icon, the same on each system. How it is drawn is up to <c>TrayIcon</c> and <see cref="DBusTray"/>.</summary>
/// <param name="catalog">The profiles.</param>
/// <param name="runs">Knows which ones run.</param>
/// <param name="editor">Opens the editor.</param>
/// <param name="login">Start at login.</param>
/// <param name="automation">Starts profiles with their programs. Without it, they only start from this menu.</param>
internal sealed class TrayMenu(ProfileCatalog catalog, IProfileRuns runs, TrayEditor editor, IStartAtLogin login, ProfileAutomation? automation = null)
{
	/// <param name="Lines">From top to bottom.</param>
	/// <param name="Profiles">What they were made from. "Stop" means the profile that is in there.</param>
	internal sealed record Shown(ImmutableArray<TrayLine> Lines, ProfileMenu Profiles);

	/// <summary>Starts a profile that has no id, or any without an automation. Says what is wrong if it can't.</summary>
	public required Func<ProfileEntry, Task> Start { get; init; }

	/// <summary>Extensions that wait for a permission, where no editor can ask. Null where it does.</summary>
	public PackageRequests? Requests { get; init; }

	/// <summary>Stops the profiles and ends the app. Returns at once.</summary>
	public required Action Quit { get; init; }

	/// <summary>What the icon says under the pointer.</summary>
	public string Tip => runs.Running is { } running ? $"SharpSticks: {running.Name}" : "SharpSticks: no profile running";

	/// <param name="ran">See <see cref="ProfileMenu.Of"/>.</param>
	public Shown Read(ProfileEntry? ran = null)
	{
		var profiles = ProfileMenu.Of(catalog.Read(), runs, automation, ran);
		var lines = ImmutableArray.CreateBuilder<TrayLine>();
		if (profiles.Lines.IsEmpty)
		{
			lines.Add(new(TrayCommand.None, "No profiles yet") { IsEnabled = false });
		}

		foreach (var (profile, text, isMarked) in profiles.Lines)
		{
			// The editor can give one of the two a new id. One that can't be read can still be chosen: the message then says why.
			lines.Add(new(TrayCommand.Profile, TrayLine.Escape(text)) { IsChecked = isMarked, IsEnabled = !profile.HasTwin, Profile = profile });
		}

		foreach (var request in Requests?.Open ?? [])
		{
			lines.Add(new(TrayCommand.Question, TrayLine.Escape(request.Title)) { Request = request, More = Question(request) });
		}

		lines.Add(TrayLine.Separator);
		if (automation is not null)
		{
			// Checked while programs decide. After a profile was picked by hand, this gives it back to them.
			lines.Add(new(TrayCommand.Automatic, "&Automatic") { IsChecked = automation.IsAutomatic });
		}

		lines.Add(new(TrayCommand.Stop, profiles is { HasStopAll: true, Stops: { } stops } ? $"&Stop “{TrayLine.Escape(stops.Name)}”" : "&Stop profile")
		{
			IsEnabled = profiles.Stops is not null,
		});
		if (profiles.HasStopAll)
		{
			lines.Add(new(TrayCommand.StopAll, "Stop a&ll"));
		}

		lines.Add(TrayLine.Separator);
		if (editor.IsPartOfApp)
		{
			lines.Add(new(TrayCommand.OpenEditor, editor.MenuText) { IsEnabled = editor.CanOpen });
			lines.Add(new(TrayCommand.Settings, "Se&ttings") { IsEnabled = editor.CanOpen });
		}

		lines.Add(new(TrayCommand.OpenFolder, "&Open profile folder"));
		lines.Add(new(TrayCommand.StartAtLogin, "Start at &login") { IsChecked = login.IsEnabled });
		lines.Add(TrayLine.Separator);
		lines.Add(new(TrayCommand.Quit, "&Quit"));
		return new(lines.ToImmutable(), profiles);
	}

	private static ImmutableArray<TrayLine> Question(PackageRequest request) =>
	[
		..request.Lines.Select(static text => new TrayLine(TrayCommand.None, TrayLine.Escape(text)) { IsEnabled = false }),
		TrayLine.Separator,
		new(TrayCommand.Allow, TrayLine.Escape(request.Answer)) { Request = request },
	];

	/// <param name="shown">The menu as the user saw it, which may be older than what is true now.</param>
	/// <param name="line">The line that was chosen.</param>
	public void Choose(Shown shown, TrayLine line)
	{
		switch (line.Command)
		{
			case TrayCommand.Stop:
				_ = shown.Profiles.StopAsync(runs, automation);
				break;
			case TrayCommand.StopAll:
				_ = ProfileMenu.StopAllAsync(runs, automation);
				break;
			case TrayCommand.Automatic:
				automation?.Automatic();
				break;
			case TrayCommand.OpenEditor:
				editor.Open();
				break;
			case TrayCommand.Settings:
				editor.Open(IEditorPage.Settings);
				break;
			case TrayCommand.OpenFolder:
				catalog.EnsureFolder();
				ProfileFolder.Open(catalog.Folder);
				break;
			case TrayCommand.StartAtLogin:
				login.IsEnabled = line.IsChecked != true;
				break;
			case TrayCommand.Quit:
				Quit();
				break;
			case TrayCommand.Profile when line.Profile is { } picked:
				Run(picked);
				break;
			case TrayCommand.Allow when line.Request is { } request:
				Requests?.Allow(request);
				Run(request.Profile);
				break;
		}
	}

	// One that can't be read has no id. Starting it says why.
	private void Run(ProfileEntry picked) => _ = automation is not null && picked.Id is { } id ? automation.RunByHandAsync(id) : Start(picked);
}
