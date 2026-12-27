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
			case ["run", var path, ProfileRunner.SupervisedOption]:
				return ProfileRunner.Run(path, new SupervisedRunnerHost());
			case ["check", var path]:
				return Check(path);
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
		""";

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

		await using var supervisor = new ProfileSupervisor(
			Environment.ProcessPath ?? throw new InvalidOperationException("The path of this program is unknown."),
			// On Linux the keys belong to a virtual device of the profile's process and go up with it.
			OperatingSystem.IsWindows() ? PlatformDefaultOutputDevice.Factory.InputSynthesizer : null);

		if (OperatingSystem.IsWindows())
		{
			using var tray = new TrayIcon(catalog, supervisor);
			tray.Run();
		}
		else
		{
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
