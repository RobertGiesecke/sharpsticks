using SharpSticks.App.Windows;
using SharpSticks.LinuxNative;

namespace SharpSticks.App;

internal static class Program
{
	private const int Success = 0;
	private const int Failure = 1;
	private const int WrongUsage = 2;

	private static async Task<int> Main(string[] args)
	{
		if (OperatingSystem.IsLinux() && CommandNames.WhyNotAsRoot(args, Environment.IsPrivilegedProcess, Environment.GetEnvironmentVariable) is { } notAsRoot)
		{
			Console.Error.WriteLine(notAsRoot);
			return Failure;
		}

		if (TrayOptions.FromArguments(args) is { } trayOptions)
		{
			// Without the console of a terminal, which would end the app when it is closed.
			return await RunTrayAsync(trayOptions);
		}

		if (OperatingSystem.IsWindows())
		{
			// The exe has no console of its own, so that starting the tray doesn't open one.
			ParentConsole.Attach();
		}

		if (WrongSystem() is { } message)
		{
			Console.Error.WriteLine(message);
			return Failure;
		}

		switch (args)
		{
			// Only on its own. As a path, it would be a strange name for a profile.
			case var _ when args.Contains(TrayOptions.NoEditorOption):
				goto default;
			case ["run", var path]:
				return await RunAsync(path);
			case ["run", var path, RunnerCommand.SupervisedOption, RunnerCommand.WatchOption]:
				return ProfileRunner.Watch(path, null, SupervisedRunnerHost.OnConsole());
			case ["run", var path, RunnerCommand.SupervisedOption, RunnerCommand.WatchOption, var deviceFolder]:
				return ProfileRunner.Watch(path, deviceFolder, SupervisedRunnerHost.OnConsole());
			case ["run", var path, RunnerCommand.SupervisedOption, .. var options] when RunSteering.FromOptions(options) is { } steering:
				return ProfileRunner.Run(path, SupervisedRunnerHost.OnConsole(steering));
			case ["check", var path]:
				await SayWhatIsMissingAsync();
				return Check(path);
			case ["editor"]:
				return ServeEditor(listDevices: false);
			case ["editor", "--devices"]:
				return ServeEditor(listDevices: true);
			case [DeviceArguments.Verb]:
				// Not where the app reads the list for its editor.
				if (!Console.IsErrorRedirected)
				{
					await SayWhatIsMissingAsync();
				}

				return DeviceCommand.Run(notToAsk: null);
			case [SetupCommand.Verb, .. var more] when SetupCommand.Run(more) is { } exitCode:
				return exitCode;
			case [DeviceArguments.Verb, DeviceArguments.StatusOption]:
				return DeviceCommand.Run(notToAsk: []);
			case [DeviceArguments.Verb, DeviceArguments.StatusOption, var without] when DeviceArguments.ReadNotToAsk(without) is { } notToAsk:
				return DeviceCommand.Run(notToAsk);
			case [ButtonRelease.Verb, var devices] when OperatingSystem.IsWindows() && DeviceArguments.ReadNotToAsk(devices) is { } ids:
				return ButtonRelease.Run(ids);
			case [ListenCommand.Verb, var accept]:
				return ListenCommand.Run(accept);
			case [ListenCommand.Verb, var accept, var without]:
				return ListenCommand.Run(accept, without);
			case [StartLink.RemoveVerb]:
				return RemoveLink();
			case [CustomCommand.Verb, .. var more] when CustomCommand.Run(more) is { } exitCode:
				return exitCode;
			case ["help" or "--help" or "-h"]:
				Console.WriteLine(Usage);
				return Success;
			default:
				if (CommandNames.SayUnknown(args) is { } unknown)
				{
					Console.Error.WriteLine(unknown);
				}

				Console.Error.WriteLine(Usage);
				return WrongUsage;
		}
	}

	// On Linux, the profiles are in a menu in the terminal too, see RunTrayAsync.
	private static string Usage =>
		$"""
		sharpsticks                 {(OperatingSystem.IsWindows()
			? "Show the tray icon with the profiles in ~/sharpsticks/profiles"
			: "Show the tray icon and a menu with the profiles in ~/sharpsticks/profiles. Without a terminal, open the editor too")}
		sharpsticks --no-editor     The same without the editor, so nothing listens on a port. Profiles still start,
		                            pause and stop with their programs
		sharpsticks run <file>      Run one profile until Ctrl+C
		sharpsticks check <file>    List the problems of a profile without running it
		sharpsticks editor          Serve only the editor and print its address
		                            With --devices, it also looks for connected devices
		sharpsticks devices         Print the connected devices as JSON
		                            With --output-status, it also asks vJoy which devices are in use
		sharpsticks listen <kinds>  Print a line for each control that is pressed or moved, until its input ends
		                            The kinds are button, axis, key, mouseButton and mouseAxis, with commas
		sharpsticks setup           Linux: allow virtual sticks on this PC. Shows what it runs as root and asks before
		                            With --check, it only looks. It ends with 1 if something is missing
		                            With --yes, it doesn't ask, and with sudo neither. With --remove, it takes the rule away again
		sharpsticks custom --id <id>
		                            Create the code of an extension with this package id, such as
		                            YourName.Extensions, and print its folder
		                            With --profile <file>, that profile uses it. With --global, all profiles do
		sharpsticks remove-link     Remove the link sharpsticks: from Windows, before you delete SharpSticks
		""";

	/// <summary>It would start, and find no device without saying why.</summary>
	private static string? WrongSystem()
	{
#if WINDOWS
		return OperatingSystem.IsWindows() ? null : "This SharpSticks was built for Windows. It can't read or make any device here. Build it with -r linux-x64.";
#elif LINUX
		return OperatingSystem.IsLinux() ? null : "This SharpSticks was built for Linux. It can't read or make any device here. Build it with -r win-x64.";
#else
		return null;
#endif
	}

	/// <summary>On stderr, because other programs read what these commands print.</summary>
	private static Task SayWhatIsMissingAsync() => FirstStart.OnThisPc()?.SayAsync(Console.Error) ?? Task.CompletedTask;

	private static int RemoveLink()
	{
		var link = StartLinkFile.FromEnvironment() ?? (OperatingSystem.IsWindows() ? new WindowsStartLink() : (IStartLink?)null);
		var (isGone, message) = StartLink.Remove(link, Environment.ProcessPath!);
		(isGone ? Console.Out : Console.Error).WriteLine(message);
		return isGone ? Success : Failure;
	}

	/// <summary>Runs a profile for somebody at a terminal. One with custom code runs in its own program, as with the tray.</summary>
	private static async Task<int> RunAsync(string path)
	{
		HostProgram? program;
		try
		{
			var profile = LoadedProfile.Load(path);
			if (!CustomCodeNeed.UsesCustomTypes(profile))
			{
				return ProfileRunner.Run(path, new ConsoleRunnerHost());
			}

			using var builds = CustomCommand.CreateBuilds(CustomCommand.Create());
			var building = ((IProfileHosts)builds).GetAsync(profile);
			if (!building.IsCompleted)
			{
				Console.WriteLine("Building the profile's own code…");
			}

			program = (await building).Program;
		}
		catch (ProfileException exception)
		{
			Console.Error.WriteLine(exception.Message);
			return Failure;
		}

		return program is null ? ProfileRunner.Run(path, new ConsoleRunnerHost()) : RunnerProcess.RunAtTerminal(program, ["run", path]);
	}

	/// <summary>The editor without the tray, to look at profiles. Nothing runs, so every edit goes to the profile's file.</summary>
	private static int ServeEditor(bool listDevices)
	{
		var catalog = new ProfileCatalog(ProfileCatalog.DefaultFolder);
		// The parts of EditorServices that work without a running profile go here.
		using var programs = SimulatedPrograms.FromEnvironment();
		var madeUpPc = SimulatedPcSetup.FromEnvironment();
		var run = SimulatedTelemetry.SimulatesRun || programs is not null
			? new SimulatedRun(catalog, startsFirst: programs is null) { WhyNot = () => madeUpPc?.WhyNot }
			: null;
		// Programs that a file names start and pause what only pretends to run, to look at the page.
		using var automation = programs is null ? null : new ProfileAutomation(catalog.Read, run!, programs, new AppSettingsFile(AppSettingsFile.DefaultPath))
		{
			Say = Console.WriteLine,
			CanMakeSticks = () => madeUpPc is not { CanMakeSticks: false },
		};
		if (madeUpPc is not null && automation is not null)
		{
			madeUpPc.Ready = automation.Look;
		}

		using var address = new EditorAddress(EditorAddress.PathOf(EditorAddress.Command));
		var pictures = new PictureFiles(catalog.Folder);
		var sent = new SentPackages(SentPackages.DefaultFolder);
		var store = new ProfileStore(catalog, () => run?.Current) { Pictures = pictures, Paused = () => run?.Paused ?? [], Starts = path => run?.StartsOf(path) ?? 0 };
		using var simulated = SimulatedTelemetry.FromEnvironment(store);
		var custom = CustomCommand.Create();
		using var builds = CustomCommand.CreateBuilds(custom);
		using var simulatedBuilds = SimulatedBuilds.FromEnvironment(custom);
		using var feed = new NuGetFeed();
		using var news = simulatedBuilds is null ? PackageNewsFile.Open(feed, store.Settings) : new(simulatedBuilds) { IsOn = () => store.Settings.Current.LooksForNewer };
		using var simulatedListener = SimulatedListener.FromEnvironment();
		using var listener = simulatedListener is null && listDevices ? ListenProcess.Of(Environment.ProcessPath!) : null;
		store.GlobalsOf = simulatedBuilds is null ? builds.GlobalsOf : simulatedBuilds.GlobalsOf;
		if (simulatedBuilds is null)
		{
			builds.MakeProgramsFor(store);
		}

		builds.NewestWithoutRecord = store.NewestWithoutGlobals;
		var devices = DeviceSources.FromFile() ?? (listDevices ? DeviceSources.FromChild(Environment.ProcessPath!) : null);
		using var plugs = new SimulatedPlugs(simulated is null ? null : devices, store, () => run?.Current?.Id);
		if (simulated is not null && devices is not null)
		{
			simulated.Plugs = plugs;
		}

		// This run ends with Ctrl+C. Only a made-up PC can say that it has no icon.
		var quit = madeUpPc is { HasNoIcon: true } ? new EditorQuit(static () => Task.CompletedTask) : null;
		var services = new EditorServices
		{
			Telemetry = simulated,
			Quit = quit is null ? null : quit.Begin,
			Status = automation is null ? run : automation,
			Programs = automation,
			Running = run is null ? null : plugs,
			Scripts = ScriptImport.Create(feed),
			PackageFolder = simulatedBuilds is null ? CustomCommand.Packages().FolderOf : simulatedBuilds.FolderOf,
			ShowFolder = simulatedBuilds is null ? CodePrograms.Show : static folder => Console.WriteLine($"show {folder}"),
			ShowFile = simulatedBuilds is null ? CodePrograms.ShowFile : static file => Console.WriteLine($"show {file}"),
			PictureSize = pictures.SizeOf,
			SentPackages = sent,
			Custom = simulatedBuilds is null ? custom : simulatedBuilds.Code,
			Builds = simulatedBuilds is null ? builds : simulatedBuilds,
			Feed = simulatedBuilds is null ? feed : simulatedBuilds,
			News = news,
			VersionPrograms = simulatedBuilds is null ? new VersionPrograms(builds, store, CodePrograms.Show) : simulatedBuilds.ProgramsOf(store),
			// This run is not the one that would start at login. A file can stand in for it, to look at the page.
			Settings = new SettingsForEditor(store.Settings, PackageFiles.DefaultFolder, CustomCommand.Programs, StartAtLoginFile.FromEnvironment()),
			// A made-up one is a PC with Linux.
			IsLinux = madeUpPc is not null || OperatingSystem.IsLinux(),
			Pc = (IPcSetup?)madeUpPc ?? PcSetup.OnThisPc(store.Settings),
			Connections = new ConnectionStore(),
			// Only when asked for: this is mostly used to work on the page, which must not touch the devices of a running game.
			Devices = devices,
			Listener = (IInputListener?)simulatedListener ?? listener,
			Key = address.IsKept ? address : null,
		};
		IProfileControl? control = automation is null ? run : new AutomationControl(automation, run!.RestartIfRunning);
		// The link starts the app with the icon, so this run only writes it into the file of a check.
		var link = StartLinkFile.FromEnvironment();
		using var editor = new EditorServer(EditorServer.DefaultRoot, store, control, services, pictures, address)
		{
			Packages = sent,
			Started = () =>
			{
				if (link is not null)
				{
					StartLink.Register(link, Environment.ProcessPath!);
				}
			},
		};
		if (automation is not null)
		{
			services.Sessions.FileChanged += automation.FileChanged;
			services.Sessions.ListChanged += automation.Refresh;
			automation.Start();
		}

		if (!editor.IsAvailable)
		{
			Console.Error.WriteLine($"The editor's files are missing in {EditorServer.DefaultRoot}.");
			return Failure;
		}

		using var files = new ProfileFolderWatcher(catalog, store, services.Sessions);
		using var saver = new ProfileSaver(store, services);
		editor.Start();
		Console.WriteLine(editor.Url);
		Console.WriteLine("Ctrl+C ends it.");
		using var ended = new ManualResetEventSlim();
		Console.CancelKeyPress += (_, args) =>
		{
			args.Cancel = true;
			ended.Set();
		};
		if (quit is not null)
		{
			quit.LeavePages = async () =>
			{
				await editor.EndAsync();
				ended.Set();
			};
		}

		ended.Wait();
		return Success;
	}

	private static async Task<int> RunTrayAsync(TrayOptions options)
	{
		// One per login session on Windows. Local on Linux would mean one per terminal.
		var scope = OperatingSystem.IsWindows() ? @"Local\" : @"Global\";
		using var singleInstance = new Mutex(false, $"{scope}SharpSticks.Tray.{Environment.UserName}", out var isFirst);
		if (!isFirst)
		{
			if (OperatingSystem.IsWindows())
			{
				return TrayIcon.ShowRunningInstance(options.HasEditor) ? Success : Failure;
			}

			// On Linux, the app that runs says in a file how its editor is reached.
			var url = new RunningEditorFile(RunningEditorFile.DefaultFolder).Read();
			if (options.HasEditor && url is not null)
			{
				OpenInBrowser(url);
				return Success;
			}

			Console.Error.WriteLine(url is null ? TrayEditor.RunsWithout : "SharpSticks is already running.");
			return Failure;
		}

		var catalog = new ProfileCatalog(ProfileCatalog.DefaultFolder);
		catalog.EnsureFolder();

		var executable = Environment.ProcessPath ?? throw new InvalidOperationException("The path of this program is unknown.");
		// The same for the menu and for the settings page.
		IStartAtLogin login = OperatingSystem.IsWindows() ? new StartAtLogin(options)
			: StartAtLoginFile.FromEnvironment() ?? (IStartAtLogin)new AutostartEntry(AutostartEntry.DefaultConfigHome, executable, options);
		var custom = CustomCommand.Create();
		using var builds = CustomCommand.CreateBuilds(custom);
		using var feed = new NuGetFeed();
		await using var supervisor = new ProfileSupervisor(
			command => RunnerProcess.Start(executable, command),
			// On Linux the keys belong to a virtual device of the profile's process and go up with it.
			OperatingSystem.IsWindows() ? PlatformDefaultOutputDevice.Factory.InputSynthesizer : null,
			builds)
		{
			// A uinput device is gone with the process that had it.
			ReleaseButtons = OperatingSystem.IsWindows() ? ids => ButtonRelease.InChildAsync(executable, ids) : null,
			ReleaseExtensions = OutputRelease.RunAsync,
		};

		using var address = options.HasEditor ? new EditorAddress(EditorAddress.PathOf(EditorAddress.App)) : null;
		var pictures = new PictureFiles(catalog.Folder);
		var sent = new SentPackages(SentPackages.DefaultFolder);
		var store = new ProfileStore(catalog, () => supervisor.Running)
		{
			GlobalsOf = builds.GlobalsOf, Pictures = pictures, Paused = () => supervisor.Paused, Starts = supervisor.StartsOf,
		};
		builds.NewestWithoutRecord = store.NewestWithoutGlobals;
		builds.MakeProgramsFor(store);
		using var news = PackageNewsFile.Open(feed, store.Settings);
		using var runningOutputs = new RunningOutputs(supervisor);
		using var simulatedListener = SimulatedListener.FromEnvironment();
		using var listener = ListenProcess.Of(executable);
		var telemetry = new TelemetryHub(store.Revision);
		supervisor.ReportTo(telemetry, store.FindWatched);
		using var programs = SimulatedPrograms.FromEnvironment()
		                     // The same watcher that a profile uses for a program as a button. It touches no device.
		                     ?? (IProgramWatch)new HostProgramWatch(PlatformDefaultInputDevice.Factory.HostInput);
		Action<string>? notify = null;
		using var automation = new ProfileAutomation(catalog.Read, supervisor, programs, new AppSettingsFile(AppSettingsFile.DefaultPath))
		{
			HasEditor = options.HasEditor,
			CanMakeSticks = static () => !OperatingSystem.IsLinux() || UinputAccess.CanWrite(UinputAccess.DevicePath),
			// Nobody may be looking at the editor when two profiles want to run: a line for a terminal, a notification and a sound.
			Say = message =>
			{
				Console.WriteLine(message);
				if (notify is not null)
				{
					notify(message);
				}
				else if (store.Settings.Current.PlaysSound)
				{
					// What the terminal does with it is up to the terminal.
					Console.Write('\a');
				}
			},
		};
		// On Windows, the icon has an entry for it. On Linux nobody knows whether the desktop shows the icon.
		var quit = OperatingSystem.IsWindows() ? null : new EditorQuit(new AppEnd(automation, supervisor).StopAllAsync);
		var services = new EditorServices
		{
			Telemetry = telemetry,
			Quit = quit is null ? null : quit.Begin,
			Status = automation,
			Programs = automation,
			Running = supervisor,
			Scripts = ScriptImport.Create(feed),
			PackageFolder = CustomCommand.Packages().FolderOf,
			ShowFolder = CodePrograms.Show,
			ShowFile = CodePrograms.ShowFile,
			PictureSize = pictures.SizeOf,
			SentPackages = sent,
			Custom = custom,
			Builds = builds,
			Feed = feed,
			News = news,
			VersionPrograms = new VersionPrograms(builds, store, CodePrograms.Show),
			Settings = new SettingsForEditor(store.Settings, PackageFiles.DefaultFolder, CustomCommand.Programs, login),
			Pc = PcSetup.OnThisPc(store.Settings, automation.Look),
			Connections = new ConnectionStore(),
			Devices = DeviceSources.FromFile() ?? DeviceSources.FromChild(Environment.ProcessPath!, runningOutputs),
			Listener = (IInputListener?)simulatedListener ?? listener,
			Key = address is { IsKept: true } ? address : null,
		};
		// A profile that runs keeps running as it was started. The values of one that doesn't run follow its file.
		services.Sessions.FileChanged += supervisor.RestartWatcher;
		services.Sessions.FileChanged += automation.FileChanged;
		services.Sessions.ListChanged += automation.Refresh;
		using var files = new ProfileFolderWatcher(catalog, store, services.Sessions);
		using var saver = new ProfileSaver(store, services);
		var byHand = new SupervisorControl(store, supervisor);
		// A test run with files of its own must not take the link from the copy that the user has.
		var link = StartLinkFile.FromEnvironment() ?? (OperatingSystem.IsWindows() && !EditorAddress.IsOfTestRun ? new WindowsStartLink() : (IStartLink?)null);
		using var editor = new TrayEditor(options, () => new(EditorServer.DefaultRoot, store, new AutomationControl(automation, byHand.RestartIfRunning), services, pictures, address)
		{
			Packages = sent,
			Started = () =>
			{
				if (link is not null)
				{
					StartLink.Register(link, executable);
				}
			},
		});
		if (OperatingSystem.IsWindows())
		{
			using var tray = new TrayIcon(catalog, supervisor, editor, login, automation) { PlaysSound = () => store.Settings.Current.PlaysSound };
			notify = tray.Notify;
			automation.Start();
			editor.Server?.StartIfKnown();
			tray.Run();
		}
		else
		{
			var first = FirstStart.OnThisPc(store.Settings.Current.SaysSdkIsMissing);
			if (first is not null)
			{
				// First, because without it no profile can start.
				await first.BeginAsync(Console.In, Console.Out);
			}

			var bar = new TrayMenu(catalog, supervisor, editor, login, automation) { Start = supervisor.SwitchToAsync, Quit = quit!.Begin };
			// Null without a desktop. On one without a tray, there is still the menu in the terminal, and a second start, which opens the editor.
			using var tray = await DBusTray.ConnectAsync(Tmds.DBus.Protocol.DBusAddress.Session, bar, () => store.Settings.Current.PlaysSound);
			if (tray is not null)
			{
				notify = message => _ = NotifyAsync(tray, "SharpSticks", message);
				supervisor.Failed += (entry, message) => _ = tray.NotifyAsync(entry.Name, message);
				supervisor.ApplyFailed += (entry, message) => _ = tray.NotifyAsync(entry.Name, message);
				supervisor.Changed += tray.Refresh;
				automation.Changed += tray.Refresh;
				services.Sessions.ListChanged += tray.Refresh;
			}

			automation.Start();
			var running = new RunningEditorFile(RunningEditorFile.DefaultFolder);
			if (address is not null && editor.Server is { IsAvailable: true } server)
			{
				server.Start();
				running.Write(server.Url);
				address.Changed += () => running.Write(server.Url);
			}
			else
			{
				// What a crash left would send a second start to an address where nobody answers.
				running.Remove();
			}

			try
			{
				var menu = new TerminalMenu(catalog, supervisor, automation)
				{
					OpenEditor = editor is { CanOpen: true, Server: { } shown } ? () => OpenInBrowser(shown.Url) : null,
					Autostart = login,
				};
				if (first?.OpensEditor(options) == true)
				{
					menu.OpenEditor?.Invoke();
				}

				quit.LeavePages = () => editor.Server?.EndAsync() ?? Task.CompletedTask;
				// It waits for the next line in the terminal, also when the editor ends the app.
				var menuEnded = Task.Run(menu.RunAsync);
				if (await Task.WhenAny(menuEnded, quit.Ended) == quit.Ended)
				{
					Console.WriteLine("SharpSticks has ended.");
				}
				else
				{
					await menuEnded;
					if (!menu.HasQuit && Console.IsInputRedirected)
					{
						// Started without a terminal: it runs until the editor or the session ends it.
						await EndAsync(quit.Ended);
					}
				}
			}
			finally
			{
				running.Remove();
			}
		}

		return Success;
	}

	/// <summary>A bell in the terminal where the desktop shows no notifications.</summary>
	private static async Task NotifyAsync(DBusTray tray, string title, string message)
	{
		if (!await tray.NotifyAsync(title, message) && tray.PlaysSound())
		{
			Console.Write('\a');
		}
	}

	/// <summary>Says the address too: not every terminal has a desktop with a browser behind it.</summary>
	private static void OpenInBrowser(string url)
	{
		Console.WriteLine(url);
		try
		{
			using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
		{
			Console.WriteLine("No browser could be started. Open the address in one.");
		}
	}

	/// <summary>Completes when the system or the user ends the process, so that everything is released on the way out.</summary>
	/// <param name="quit">Completes when the editor ends it.</param>
	private static async Task EndAsync(Task quit)
	{
		var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var terminated = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, context =>
		{
			context.Cancel = true;
			ended.TrySetResult();
		});
		Console.CancelKeyPress += (_, args) =>
		{
			args.Cancel = true;
			ended.TrySetResult();
		};
		await Task.WhenAny(quit, ended.Task);
	}

	private static int Check(string path)
	{
		ImmutableArray<ProfileProblem> problems;
		try
		{
			var profile = LoadedProfile.Load(path);
			if (CustomCodeNeed.UsesCustomTypes(profile))
			{
				Console.WriteLine("Building the profile's own code…");
				using var builds = CustomCommand.CreateBuilds(CustomCommand.Create());
				problems = builds.ValidateAsync(profile, CancellationToken.None).GetAwaiter().GetResult();
			}
			else
			{
				problems = ProfileValidator.Validate(profile);
			}
		}
		catch (ProfileException exception)
		{
			problems = exception.Problems;
		}

		foreach (var problem in problems)
		{
			Console.WriteLine($"{(problem.Severity == ProblemSeverity.Error ? "error" : "warning")} {problem.Code}: {problem}");
		}

		if (problems.Any(static problem => problem.Severity == ProblemSeverity.Error))
		{
			return Failure;
		}

		Console.WriteLine("The profile can run.");
		return Success;
	}
}
