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

	public string[] Arguments => IsWatch ? ["run", Path, SupervisedOption, WatchOption] : ["run", Path, SupervisedOption];
}

internal sealed class RunnerProcess(Process process) : IRunnerProcess
{
	public TextWriter Input => process.StandardInput;
	public TextReader Output => process.StandardOutput;
	public TextReader Errors => process.StandardError;

	/// <param name="executable">This program, which runs a profile when asked to.</param>
	/// <param name="command">What it does.</param>
	/// <exception cref="System.ComponentModel.Win32Exception">It can't be started.</exception>
	public static RunnerProcess Start(string executable, RunnerCommand command) =>
		new(Process.Start(new ProcessStartInfo(executable, command.Arguments)
		{
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true,
		})!);

	public Task WaitForExitAsync() => process.WaitForExitAsync();
	public void Kill() => process.Kill();
	public void Dispose() => process.Dispose();
}
