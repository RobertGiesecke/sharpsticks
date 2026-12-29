namespace SharpSticks.App;

/// <summary>The tray menu as text, for systems without a tray icon yet.</summary>
/// <param name="catalog">The profiles.</param>
/// <param name="supervisor">Runs them.</param>
/// <param name="automation">Starts profiles with their programs. Without it, they only start from this menu.</param>
internal sealed class TerminalMenu(ProfileCatalog catalog, ProfileSupervisor supervisor, ProfileAutomation? automation = null)
{
	public async Task RunAsync()
	{
		supervisor.Failed += static (entry, message) => Console.WriteLine($"{entry.Name}: {message}");
		while (true)
		{
			var profiles = Print();
			switch (Console.ReadLine()?.Trim())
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
		Console.WriteLine();
		if (profiles.IsEmpty)
		{
			Console.WriteLine($"There are no profiles in {catalog.Folder}");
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
			Console.WriteLine($"{mark} {index + 1} {profile.Name}{(profile.Obstacle is { } obstacle ? $" ({obstacle})" : text)}");
		}

		Console.WriteLine(automation is null
			? "  s Stop   o Open profile folder   Enter Refresh   q Quit"
			: $"  s Stop   a Automatic{(automation.IsAutomatic ? " (on)" : string.Empty)}   o Open profile folder   Enter Refresh   q Quit");
		return profiles;
	}
}
