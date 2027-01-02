using SharpSticks.App.Windows;

namespace SharpSticks.App;

// "sharpsticks editor". The version without the editor leaves it out.
internal static partial class Program
{
	/// <summary>The editor without the tray, to look at profiles. Nothing runs, so every edit goes to the profile's file.</summary>
	private static int ServeEditor(bool listDevices)
	{
		var catalog = new ProfileCatalog(ProfileCatalog.DefaultFolder);
		// The parts of EditorServices that work without a running profile go here.
		using var programs = SimulatedPrograms.FromEnvironment();
		var madeUpPc = SimulatedPcSetup.FromEnvironment();
		var run = SimulatedTelemetry.SimulatesRun || programs is not null
			? new SimulatedRun(catalog, startsFirst: programs is null) { WhyNot = entry => madeUpPc?.WhyNot ?? SimulatedBuilds.WhyNotFromEnvironment(entry), HasPauseButtonOn = () => programs?.IsPausedByButton == true }
			: null;
		var log = new AppLog();
		var errors = Console.Error;
		using var keeper = new LogKeeper(log).WithErrorOutput();
		if (run is not null)
		{
			keeper.With(run);
		}

		// Programs that a file names start and pause what only pretends to run, to look at the page.
		using var automation = programs is null ? null : new ProfileAutomation(catalog.Read, run!, programs, new AppSettingsFile(AppSettingsFile.DefaultPath))
		{
			Say = message =>
			{
				Console.WriteLine(message);
				log.Add(null, message);
			},
			CanMakeSticks = () => madeUpPc is not { CanMakeSticks: false },
		};
		if (madeUpPc is not null && automation is not null)
		{
			madeUpPc.Ready = automation.Look;
		}

		using var address = new EditorAddress(EditorAddress.PathOf(EditorAddress.Command));
		var connections = new ConnectionStore();
		var secrets = new LogSecrets(address, ConnectionFile.DefaultPath);
		connections.Changed += () => secrets.All();
		log.Secrets = secrets.All;
		var pictures = new PictureFiles(catalog.Folder);
		var sounds = new SoundFiles(catalog.Folder);
		var sent = new SentPackages(SentPackages.DefaultFolder);
		var store = new ProfileStore(catalog, () => run?.Current) { Pictures = pictures, Paused = () => run?.Paused ?? [], Starts = path => run?.StartsOf(path) ?? 0 };
		using var simulated = SimulatedTelemetry.FromEnvironment(store, errors);
		var custom = CustomCommand.Create();
		using var builds = CustomCommand.CreateBuilds(custom);
		using var simulatedBuilds = SimulatedBuilds.FromEnvironment(custom);
		using var feed = new NuGetFeed();
		using var news = simulatedBuilds is null ? PackageNewsFile.Open(feed, store.Settings) : new(simulatedBuilds) { IsOn = () => store.Settings.Current.LooksForNewer };
		using var list = simulatedBuilds is null ? PackageNewsFile.OpenCatalog(feed, store.Settings) : new(simulatedBuilds) { IsOn = () => store.Settings.Current.LooksForNewer };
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
			Imports = new(automation?.Settings ?? new AppSettingsFile(AppSettingsFile.DefaultPath)),
			PackageFolder = simulatedBuilds is null ? CustomCommand.Packages().FolderOf : simulatedBuilds.FolderOf,
			ShowFolder = simulatedBuilds is null ? CodePrograms.Show : static folder => Console.WriteLine($"show {folder}"),
			ShowFile = simulatedBuilds is null ? CodePrograms.ShowFile : static file => Console.WriteLine($"show {file}"),
			PictureSize = pictures.SizeOf,
			Sounds = sounds,
			Voices = simulatedBuilds is null ? static () => PlatformDefaultOutputDevice.Factory.CreateMacroHost()?.Voices() ?? [] : static () => ["Anna", "George"],
			Permissions = new ProgramPermissionStore(),
			SentPackages = sent,
			Custom = simulatedBuilds is null ? custom : simulatedBuilds.Code,
			Builds = simulatedBuilds is null ? builds : simulatedBuilds,
			Feed = simulatedBuilds is null ? feed : simulatedBuilds,
			News = news,
			Catalog = list,
			VersionPrograms = simulatedBuilds is null ? new VersionPrograms(builds, store, CodePrograms.Show) : simulatedBuilds.ProgramsOf(store),
			// This run is not the one that would start at login. A file can stand in for it, to look at the page.
			Settings = new SettingsForEditor(store.Settings, PackageFiles.DefaultFolder, CustomCommand.Programs, StartAtLoginFile.FromEnvironment()),
			// A made-up one is a PC with Linux.
			IsLinux = madeUpPc is not null || OperatingSystem.IsLinux(),
			Pc = (IPcSetup?)madeUpPc ?? PcSetup.OnThisPc(store.Settings),
			Defaults = new DefaultsStore(),
			Connections = connections,
			Log = log,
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
			Sounds = sounds,
			Started = () =>
			{
				if (link is not null)
				{
					StartLink.Register(link, Environment.ProcessPath!);
				}
			},
		};
		services.Sessions.DefaultsChanged += profile => control?.RestartIfRunning(profile);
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

		using var files = new ProfileFolderWatcher(catalog, store, () => services.Sessions.NoticeFiles(store));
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
}
