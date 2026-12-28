using SharpSticks.App.Windows;

namespace SharpSticks.App;

internal static class Program
{
	private const int Success = 0;
	private const int Failure = 1;
	private const int WrongUsage = 2;

	private static async Task<int> Main(string[] args)
	{
		if (args.Length > 0 && OperatingSystem.IsWindows())
		{
			// The exe has no console of its own, so that starting the tray doesn't open one.
			ParentConsole.Attach();
		}

		switch (args)
		{
			case []:
				return await RunTrayAsync();
			case ["run", var path]:
				return ProfileRunner.Run(path, new ConsoleRunnerHost());
			case ["run", var path, RunnerCommand.SupervisedOption]:
				return ProfileRunner.Run(path, SupervisedRunnerHost.OnConsole());
			case ["run", var path, RunnerCommand.SupervisedOption, RunnerCommand.WatchOption]:
				return ProfileRunner.Run(path, SupervisedRunnerHost.OnConsole(), isWatch: true);
			case ["check", var path]:
				return Check(path);
			case ["editor"]:
				return ServeEditor(listDevices: false);
			case ["editor", "--devices"]:
				return ServeEditor(listDevices: true);
			case [DeviceCommand.Verb]:
				return DeviceCommand.Run(withStatus: false);
			case [DeviceCommand.Verb, DeviceCommand.StatusOption]:
				return DeviceCommand.Run(withStatus: true);
			case ["help" or "--help" or "-h"]:
				Console.WriteLine(Usage);
				return Success;
			default:
				Console.Error.WriteLine(Usage);
				return WrongUsage;
		}
	}

	private const string Usage =
		"""
		sharpsticks                 Show the tray icon with the profiles in ~/sharpsticks/profiles
		sharpsticks run <file>      Run one profile until Ctrl+C
		sharpsticks check <file>    List the problems of a profile without running it
		sharpsticks editor          Serve the editor without the tray icon and print its address
		                            With --devices, it also looks for connected devices
		sharpsticks devices         Print the connected devices as JSON
		                            With --output-status, it also asks vJoy which devices are in use
		""";

	/// <summary>The editor without the tray, to look at profiles. Nothing runs, so nothing can be applied to a running profile.</summary>
	private static int ServeEditor(bool listDevices)
	{
		var catalog = new ProfileCatalog(ProfileCatalog.DefaultFolder);
		// The parts of EditorServices that work without a running profile go here.
		var store = new ProfileStore(catalog, static () => null);
		using var simulated = SimulatedTelemetry.FromEnvironment(store);
		using var editor = new EditorServer(EditorServer.DefaultRoot, store, services: new()
		{
			Telemetry = simulated,
			Scripts = ScriptImport.Create(),
			// Only when asked for: this is mostly used to work on the page, which must not touch the devices of a running game.
			Devices = DeviceSources.FromFile() ?? (listDevices ? DeviceSources.FromChild(Environment.ProcessPath!) : null),
		});
		if (!editor.IsAvailable)
		{
			Console.Error.WriteLine($"The editor's files are missing in {EditorServer.DefaultRoot}.");
			return Failure;
		}

		editor.Start();
		Console.WriteLine(editor.Url);
		Console.WriteLine("Ctrl+C ends it.");
		using var ended = new ManualResetEventSlim();
		Console.CancelKeyPress += (_, args) =>
		{
			args.Cancel = true;
			ended.Set();
		};
		ended.Wait();
		return Success;
	}

	private static async Task<int> RunTrayAsync()
	{
		// One per login session on Windows. Local on Linux would mean one per terminal.
		var scope = OperatingSystem.IsWindows() ? @"Local\" : @"Global\";
		using var singleInstance = new Mutex(false, $"{scope}SharpSticks.Tray.{Environment.UserName}", out var isFirst);
		if (!isFirst)
		{
			if (OperatingSystem.IsWindows())
			{
				TrayIcon.ShowRunningInstance();
			}
			else
			{
				Console.Error.WriteLine("SharpSticks is already running.");
			}

			return Failure;
		}

		var catalog = new ProfileCatalog(ProfileCatalog.DefaultFolder);
		catalog.EnsureFolder();

		var executable = Environment.ProcessPath ?? throw new InvalidOperationException("The path of this program is unknown.");
		await using var supervisor = new ProfileSupervisor(
			command => RunnerProcess.Start(executable, command),
			// On Linux the keys belong to a virtual device of the profile's process and go up with it.
			OperatingSystem.IsWindows() ? PlatformDefaultOutputDevice.Factory.InputSynthesizer : null);

		var store = new ProfileStore(catalog, () => supervisor.Current);
		using var runningOutputs = new RunningOutputs(supervisor);
		var telemetry = new TelemetryHub(store.Revision);
		supervisor.ReportTo(telemetry, store.Find);
		using var editor = new EditorServer(EditorServer.DefaultRoot, store, new SupervisorControl(store, supervisor), new()
		{
			Telemetry = telemetry,
			Status = supervisor,
			Scripts = ScriptImport.Create(),
			Devices = DeviceSources.FromFile() ?? DeviceSources.FromChild(Environment.ProcessPath!, runningOutputs),
		});
		if (OperatingSystem.IsWindows())
		{
			using var tray = new TrayIcon(catalog, supervisor, editor);
			tray.Run();
		}
		else
		{
			//TODO: an entry for the editor in the terminal menu. Until then: sharpsticks editor.
			await new TerminalMenu(catalog, supervisor).RunAsync();
		}

		return Success;
	}

	private static int Check(string path)
	{
		ImmutableArray<ProfileProblem> problems;
		try
		{
			problems = ProfileValidator.Validate(LoadedProfile.Load(path));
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
