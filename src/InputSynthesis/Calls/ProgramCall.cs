using System.ComponentModel;
using System.Diagnostics;

namespace SharpSticks.InputSynthesis.Calls;

/// <summary>Starts a program. Nobody waits for it, and it goes on when the setup ends.</summary>
public sealed class ProgramCall : BackgroundCall
{
	private readonly StartProgramCall _Call;
	private readonly Action<ProcessStartInfo> _Start;

	public ProgramCall(StartProgramCall call)
		: this(call, static info => Process.Start(info)?.Dispose())
	{
	}

	// For tests, which start nothing.
	internal ProgramCall(StartProgramCall call, Action<ProcessStartInfo> start)
	{
		_Call = call;
		_Start = start;
		Problem = WhyNot(call);
	}

	/// <summary>What is wrong with the command itself. Null if nothing is.</summary>
	public static string? WhyNot(StartProgramCall call)
	{
		if (!IsWholePath(call.Program))
		{
			return $"'{call.Program}' is not the whole path of a program.";
		}

		// Windows would give them to cmd.exe, which reads the arguments by rules of its own.
		return Path.GetExtension(call.Program.TrimEnd('.', ' ')).ToLowerInvariant() is ".bat" or ".cmd"
			? $"'{call.Program}' is a batch file, and only a shell can run it. Start a program instead."
			: null;
	}

	/// <summary>A profile from Windows is looked at on Linux too, and the other way round.</summary>
	private static bool IsWholePath(string path) =>
		path.StartsWith('/') || path.StartsWith(@"\\", StringComparison.Ordinal) || path is [>= 'A' and <= 'Z' or >= 'a' and <= 'z', ':', '\\' or '/', _, ..];

	protected override void GetReady()
	{
		if (WhyNot(_Call) is { } problem)
		{
			throw new InvalidOperationException(problem);
		}
	}

	protected override void Work(int number)
	{
		if (WhyNot(_Call) is { } problem)
		{
			throw new InvalidOperationException(problem);
		}

		try
		{
			_Start(new()
			{
				FileName = _Call.Program,
				Arguments = _Call.Arguments,
				WorkingDirectory = _Call.Folder is { Length: > 0 } folder ? folder : Path.GetDirectoryName(_Call.Program) ?? string.Empty,
				UseShellExecute = false,
			});
		}
		catch (Win32Exception exception)
		{
			throw new InvalidOperationException($"'{_Call.Program}' could not be started: {exception.Message}", exception);
		}
	}
}