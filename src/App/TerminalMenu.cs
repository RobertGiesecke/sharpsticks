namespace SharpSticks.App;

/// <summary>The tray menu as text, for systems without a tray icon yet.</summary>
/// <param name="catalog">The profiles.</param>
/// <param name="supervisor">Runs them.</param>
/// <param name="automation">Starts profiles with their programs. Without it, they only start from this menu.</param>
/// <param name="input">What is typed. The console if null.</param>
/// <param name="output">Where the menu is written. The console if null.</param>
internal sealed class TerminalMenu(ProfileCatalog catalog, ProfileSupervisor supervisor, ProfileAutomation? automation = null,
	TextReader? input = null, TextWriter? output = null)
{
	private TextWriter Out => output ?? Console.Out;

	public async Task RunAsync()
	{
		supervisor.Failed += (entry, message) => Out.WriteLine($"{entry.Name}: {message}");
		while (true)
		{
			var profiles = Print();
			switch ((input ?? Console.In).ReadLine()?.Trim())
			{
				case null or "q":
					return;
				case "s":
					await (automation?.StopByHandAsync() ?? supervisor.StopAsync());
					break;
				case "a":
					automation?.Automatic();
					break;
				case "o":
					ProfileFolder.Open(catalog.Folder);
					break;
				case { } text when int.TryParse(text, out var number) && number >= 1 && number <= profiles.Length && !profiles[number - 1].HasTwin:
					var picked = profiles[number - 1];
					await (automation is not null && picked.Id is { } id ? automation.RunByHandAsync(id) : supervisor.SwitchToAsync(picked));
					break;
			}
		}
	}

	private ImmutableArray<ProfileEntry> Print()
	{
		var profiles = catalog.Read();
		Out.WriteLine();
		if (profiles.IsEmpty)
		{
			Out.WriteLine($"There are no profiles in {catalog.Folder}");
		}

		for (var index = 0; index < profiles.Length; index++)
		{
			var profile = profiles[index];
			var mark = profile.Path == supervisor.Current?.Path ? '*' : ' ';
			var state = profile.Id is { } id ? automation?.StatusOf(id) : null;
			var text = state?.State switch
			{
				ProfileRunState.Paused => $" (paused, {state.Program} is not in focus)",
				ProfileRunState.Waiting => $" (waiting for {state.Program})",
				ProfileRunState.Queued => " (not running, another profile goes first)",
				ProfileRunState.Blocked => " (can't run)",
				_ => string.Empty,
			};
			Out.WriteLine($"{mark} {index + 1} {profile.Name}{(profile.Obstacle is { } obstacle ? $" ({obstacle})" : text)}");
		}

		Out.WriteLine(automation is null
			? "  s Stop   o Open profile folder   Enter Refresh   q Quit"
			: $"  s Stop   a Automatic{(automation.IsAutomatic ? " (on)" : string.Empty)}   o Open profile folder   Enter Refresh   q Quit");
		return profiles;
	}
}
