using System.ComponentModel;
using System.Diagnostics;

namespace SharpSticks.InputSynthesis.Linux.Calls;

/// <summary>spd-say while it runs, or something made up in its place.</summary>
internal interface ISpeechProgram : IDisposable
{
	/// <summary>Only once it has ended.</summary>
	int ExitCode { get; }

	/// <returns>Whether it has ended.</returns>
	bool WaitForExit(int milliseconds);

	void Kill();
}

internal sealed class SpeechProgram(Process process) : ISpeechProgram
{
	public int ExitCode => process.ExitCode;

	public static ISpeechProgram Start(ProcessStartInfo command)
	{
		try
		{
			return new SpeechProgram(Process.Start(command)!);
		}
		catch (Win32Exception exception)
		{
			throw new InvalidOperationException(LinuxSpeechCall.Missing, exception);
		}
	}

	public bool WaitForExit(int milliseconds) => process.WaitForExit(milliseconds);
	public void Kill() => process.Kill();
	public void Dispose() => process.Dispose();
}
