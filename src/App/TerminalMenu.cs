namespace SharpSticks.App;

/// <summary>The tray menu as text, for a terminal on Linux: not every desktop there has a tray.</summary>
/// <param name="catalog">The profiles.</param>
/// <param name="runs">Runs them.</param>
/// <param name="automation">Starts profiles with their programs. Without it, they only start from this menu.</param>
/// <param name="input">What is typed. The console if null.</param>
/// <param name="output">Where the menu is written. The console if null.</param>
internal sealed class TerminalMenu(ProfileCatalog catalog, IProfileRuns runs, ProfileAutomation? automation = null,
	TextReader? input = null, TextWriter? output = null)
{
	private TextWriter Out => output ?? Console.Out;

	/// <summary>Opens the editor. Without it, the menu has no entry for it.</summary>
	public Action? OpenEditor { get; init; }

	/// <summary>Start at login. Without it, the menu has no entry for it.</summary>
	public IStartAtLogin? Autostart { get; init; }

	/// <summary>Extensions that wait for a permission, where no editor can ask. Null where it does.</summary>
	public PackageRequests? Requests { get; init; }

	/// <summary>False if the input only ended, as it does at once for an app that was started without a terminal.</summary>
	public bool HasQuit { get; private set; }

	public async Task RunAsync()
	{
		runs.Failed += (entry, message) => Out.WriteLine($"{entry.Name}: {message}");
		runs.ApplyFailed += (entry, message) => Out.WriteLine($"{entry.Name}: {message}");
		while (true)
		{
			var menu = Print();
			var lines = menu.Lines;
			switch ((input ?? Console.In).ReadLine()?.Trim())
			{
				case null:
					return;
				case "q":
					HasQuit = true;
					return;
				case "e":
					OpenEditor?.Invoke();
					break;
				case "l" when Autostart is not null:
					Autostart.IsEnabled = !Autostart.IsEnabled;
					break;
				case "s":
					await menu.StopAsync(runs, automation);
					break;
				case "x" when menu.HasStopAll:
					await ProfileMenu.StopAllAsync(runs, automation);
					break;
				case "a":
					automation?.Automatic();
					break;
				case "p" when Requests?.Open is { IsEmpty: false } open:
					await AllowAsync(open);
					break;
				case "o":
					ProfileFolder.Open(catalog.Folder);
					break;
				case { } text when int.TryParse(text, out var number) && number >= 1 && number <= lines.Length && !lines[number - 1].Profile.HasTwin:
					await RunAsync(lines[number - 1].Profile);
					break;
			}
		}
	}

	/// <summary>Asks about one profile after the other, and starts the last one that was allowed.</summary>
	private async Task AllowAsync(ImmutableArray<PackageRequest> open)
	{
		ProfileEntry? last = null;
		foreach (var request in open)
		{
			Out.WriteLine();
			Out.WriteLine($"{request.Profile.Name}:");
			foreach (var line in request.Lines)
			{
				Out.WriteLine($"  {line}");
			}

			if (!PackageRequests.IsYes(open.Length == 1 ? $"{request.Answer}?" : "Allow this on this PC?", input ?? Console.In, Out))
			{
				continue;
			}

			try
			{
				Requests!.Allow(request);
				last = request.Profile;
			}
			catch (ProfileException exception)
			{
				Out.WriteLine(exception.Message);
			}
		}

		if (last is not null)
		{
			await RunAsync(last);
		}
	}

	private Task RunAsync(ProfileEntry picked) => automation is not null && picked.Id is { } id ? automation.RunByHandAsync(id) : SwitchAsync(picked);

	private async Task SwitchAsync(ProfileEntry picked)
	{
		if (await runs.SwitchToAsync(picked, default) is { } obstacle)
		{
			Out.WriteLine($"{picked.Name}: {obstacle}");
		}
	}

	private ProfileMenu Print()
	{
		var profiles = catalog.Read();
		Out.WriteLine();
		if (profiles.IsEmpty)
		{
			Out.WriteLine($"There are no profiles in {catalog.Folder}");
		}

		var menu = ProfileMenu.Of(profiles, runs, automation);
		for (var index = 0; index < menu.Lines.Length; index++)
		{
			var line = menu.Lines[index];
			Out.WriteLine($"{(line.IsMarked ? '*' : ' ')} {index + 1} {line.Text}");
		}

		foreach (var request in Requests?.Open ?? [])
		{
			Out.WriteLine($"  p {request.Title}");
		}

		var automatic = automation is null ? string.Empty : $"   a Automatic{(automation.IsAutomatic ? " (on)" : string.Empty)}";
		var editor = OpenEditor is null ? string.Empty : "   e Editor";
		var login = Autostart is null ? string.Empty : $"   l Start at login{(Autostart.IsEnabled ? " (on)" : string.Empty)}";
		var stop = menu.HasStopAll ? $"s Stop “{menu.Stops?.Name}”   x Stop all" : "s Stop";
		Out.WriteLine($"  {stop}{automatic}{editor}{login}   o Open profile folder   Enter Refresh   q Quit");
		return menu;
	}
}
