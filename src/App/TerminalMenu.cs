namespace SharpSticks.App;

/// <summary>The tray menu as text, for systems without a tray icon yet.</summary>
internal sealed class TerminalMenu(ProfileCatalog catalog, ProfileSupervisor supervisor)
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
					await supervisor.StopAsync();
					break;
				case "o":
					ProfileFolder.Open(catalog.Folder);
					break;
				case { } text when int.TryParse(text, out var number) && number >= 1 && number <= profiles.Length && !profiles[number - 1].HasTwin:
					await supervisor.SwitchToAsync(profiles[number - 1]);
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
			Console.WriteLine($"{mark} {index + 1} {profile.Name}{(profile.Obstacle is { } obstacle ? $" ({obstacle})" : "")}");
		}

		Console.WriteLine("  s Stop   o Open profile folder   Enter Refresh   q Quit");
		return profiles;
	}
}
