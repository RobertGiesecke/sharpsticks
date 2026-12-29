using System.Diagnostics;

namespace SharpSticks.App;

/// <summary>A profile's process as its parent sees it. Tests have one without a process.</summary>
internal interface IRunnerProcess : IDisposable
{
	TextWriter Input { get; }
	TextReader Output { get; }
	TextReader Errors { get; }
	Task WaitForExitAsync();
	void Kill();
}

/// <param name="Path">The profile's file.</param>
/// <param name="IsWatch">Only reads the inputs. See <see cref="ProfileWatcher"/>.</param>
internal sealed record RunnerCommand(string Path, bool IsWatch)
{
	/// <summary>Status and live values on stdout; stdin says when to stop and what to report. See <see cref="SupervisedRunnerHost"/>.</summary>
	public const string SupervisedOption = "--supervised";

	/// <summary>No output device is opened, and neither the mouse nor the keyboard is used.</summary>
	public const string WatchOption = "--watch";

	/// <summary>The profile opens its devices and waits: everything is let go until it is told to go on.</summary>
	public const string PausedOption = "--paused";

	/// <summary>Keys and mouse actions are worked out and not sent, until it is told otherwise.</summary>
	public const string HeldBackOption = "--held-back";

	/// <summary>The program with the user's code, for a profile that needs it. Null for the app itself.</summary>
	public HostProgram? Host { get; init; }

	/// <summary>How it starts. A profile that is only watched sends nothing anyway.</summary>
	public RunSteering Steering { get; init; }

	public string[] Arguments => IsWatch
		? ["run", Path, SupervisedOption, WatchOption]
		: ["run", Path, SupervisedOption, ..Steering.IsPaused ? [PausedOption] : (ReadOnlySpan<string>)[], ..Steering.HoldsInputBack ? [HeldBackOption] : (ReadOnlySpan<string>)[]];
}

/// <summary>A program that the app has built. It takes the same arguments as the app's own <c>run</c>.</summary>
/// <param name="Dotnet">The path of dotnet, which runs it.</param>
/// <param name="Library">The path of the program.</param>
internal sealed record HostProgram(string Dotnet, string Library);

/// <param name="process">What was started.</param>
/// <param name="job">Ends with the process, and takes along what the process has started itself.</param>
internal sealed class RunnerProcess(Process process, IDisposable? job = null) : IRunnerProcess
{
	public TextWriter Input => process.StandardInput;
	public TextReader Output => process.StandardOutput;
	public TextReader Errors => process.StandardError;

	/// <param name="executable">This program, which runs a profile when asked to.</param>
	/// <param name="command">What it does.</param>
	/// <exception cref="System.ComponentModel.Win32Exception">It can't be started.</exception>
	public static RunnerProcess Start(string executable, RunnerCommand command) =>
		command.Host is { } host ? new(Start(host, command.Arguments)) : new(Start(executable, command.Arguments));

	/// <summary>Starts this program for something else than a profile.</summary>
	/// <exception cref="System.ComponentModel.Win32Exception">It can't be started.</exception>
	public static RunnerProcess StartSelf(string executable, string[] arguments) => new(Start(executable, arguments));

	/// <summary>Starts a program for something else than a profile.</summary>
	/// <param name="host">The program.</param>
	/// <param name="arguments">What it does.</param>
	/// <param name="contain">Puts the process into a job. Null if the system has none.</param>
	/// <exception cref="System.ComponentModel.Win32Exception">It can't be started.</exception>
	public static RunnerProcess Start(HostProgram host, string[] arguments, Func<Process, IDisposable?> contain)
	{
		var process = Start(host, arguments);
		return new(process, contain(process));
	}

	private static Process Start(HostProgram host, string[] arguments) => Start(host.Dotnet, [host.Library, ..arguments]);

	private static Process Start(string file, string[] arguments) =>
		Process.Start(new ProcessStartInfo(file, arguments)
		{
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true,
		})!;

	public Task WaitForExitAsync() => process.WaitForExitAsync();
	public void Kill() => process.Kill();

	public void Dispose()
	{
		process.Dispose();
		job?.Dispose();
	}
}
