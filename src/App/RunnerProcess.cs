using System.Diagnostics;

namespace SharpSticks.App;

/// <summary>A profile's process as its parent sees it. Tests have one without a process.</summary>
internal interface IRunnerProcess : IDisposable
{
	TextWriter Input { get; }

	/// <summary>For a process that reads frames. The bytes of <see cref="Input"/>, so only one of them can be used.</summary>
	Stream Questions => ((StreamWriter)Input).BaseStream;

	/// <summary>For a process that writes lines.</summary>
	TextReader Output { get; }

	/// <summary>For a process that writes frames, see <see cref="RunnerFrameReader"/>. The bytes of <see cref="Output"/>, so only one of them can be used.</summary>
	Stream Frames => ((StreamReader)Output).BaseStream;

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

	/// <summary>See <see cref="ProfileEntry.DeviceFolder"/>. Only for one that is watched.</summary>
	public string? DeviceFolder { get; init; }

	/// <summary>The program with the user's code, for a profile that needs it. Null for the app itself.</summary>
	public HostProgram? Host { get; init; }

	/// <summary>How it starts. A profile that is only watched sends nothing anyway.</summary>
	public RunSteering Steering { get; init; }

	public string[] Arguments => IsWatch
		? ["run", Path, SupervisedOption, WatchOption, ..DeviceFolder is { } folder ? [folder] : (ReadOnlySpan<string>)[]]
		: ["run", Path, SupervisedOption, ..Steering.IsPaused ? [PausedOption] : (ReadOnlySpan<string>)[], ..Steering.HoldsInputBack ? [HeldBackOption] : (ReadOnlySpan<string>)[]];

	/// <summary>What the process before this one has handed over, see <see cref="RunnerMessage.HandoverVariable"/>. Null for a profile that starts.</summary>
	public string? Handover { get; init; }
}

/// <summary>A program that the app has built. It takes the same arguments as the app's own <c>run</c>.</summary>
/// <param name="File">What is started: dotnet, or the program itself.</param>
/// <param name="Library">The path of the program if dotnet runs it.</param>
internal sealed record HostProgram(string File, string? Library = null);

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
		command.Host is { } host
			? new(Start(host.File, ArgumentsOf(host, command.Arguments), command.Handover))
			: new(Start(executable, command.Arguments, command.Handover));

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

	private static Process Start(HostProgram host, string[] arguments) => Start(host.File, ArgumentsOf(host, arguments));

	private static string[] ArgumentsOf(HostProgram host, string[] arguments) => host.Library is { } library ? [library, ..arguments] : arguments;

	/// <summary>Runs a program in the terminal of this one, to its end. Ctrl+C is for that program: both get it, and this one waits.</summary>
	/// <returns>The exit code.</returns>
	/// <exception cref="System.ComponentModel.Win32Exception">It can't be started.</exception>
	public static int RunAtTerminal(HostProgram host, string[] arguments)
	{
		Console.CancelKeyPress += static (_, args) => args.Cancel = true;
		using var process = Process.Start(new ProcessStartInfo(host.File, ArgumentsOf(host, arguments)) { UseShellExecute = false })!;
		process.WaitForExit();
		return process.ExitCode;
	}

	private static Process Start(string file, string[] arguments, string? handover = null)
	{
		var start = new ProcessStartInfo(file, arguments)
		{
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true,
		};
		// Never inherited from whoever started the app.
		start.Environment.Remove(RunnerMessage.HandoverVariable);
		if (handover is not null)
		{
			start.Environment[RunnerMessage.HandoverVariable] = handover;
		}

		return Process.Start(start)!;
	}

	public Task WaitForExitAsync() => process.WaitForExitAsync();
	public void Kill() => process.Kill();

	public void Dispose()
	{
		process.Dispose();
		job?.Dispose();
	}
}
