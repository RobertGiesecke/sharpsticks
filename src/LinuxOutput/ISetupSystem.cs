using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;

namespace SharpSticks.LinuxOutput;

/// <summary>Everything that the setup sees and does of the PC, so that tests can make one up.</summary>
internal interface ISetupSystem
{
	bool IsRoot { get; }

	/// <summary>Whether a user has started this with the rights of root, such as with sudo.</summary>
	bool IsElevated { get; }

	/// <summary>Whether somebody can read what is said and answer it.</summary>
	bool HasTerminal { get; }

	/// <summary>Whether this user may write to a device.</summary>
	bool CanWrite(string path);

	/// <summary>For root: whether the user who has started this, such as with sudo, may write to a device. Null if that can't be told.</summary>
	bool? CanUserWrite(string path);

	bool Exists(string path);

	/// <summary>The path of a program, or null if it isn't there.</summary>
	string? Find(string program);

	/// <summary>Runs a program to its end. It can ask for a password in the terminal. Nobody sees what it writes to its standard output.</summary>
	/// <param name="input">What it reads. Null: nothing of its own.</param>
	/// <returns>Its exit code, or -1 if it can't be started.</returns>
	int Run(string program, ImmutableArray<string> arguments, string? input);
}

internal sealed class LinuxSetupSystem : ISetupSystem
{
	// Those of the system first: a folder of the user must not decide what runs as root.
	private static readonly string[] _SystemFolders = ["/usr/sbin", "/usr/bin", "/sbin", "/bin"];

	public bool IsRoot => Environment.IsPrivilegedProcess;

	public bool IsElevated => IsRoot && new[] { "SUDO_USER", "DOAS_USER", "PKEXEC_UID" }.Any(static name => Environment.GetEnvironmentVariable(name) is { Length: > 0 });

	public bool HasTerminal => !Console.IsInputRedirected;

	public bool CanWrite(string path) => UinputAccess.CanWrite(path);

	public bool? CanUserWrite(string path) => UserBehindRoot.CanWrite(path);

	public bool Exists(string path) => Path.Exists(path);

	public string? Find(string program) =>
		_SystemFolders.Concat((Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)).Where(Path.IsPathFullyQualified)
			.Select(folder => Path.Combine(folder, program)).FirstOrDefault(File.Exists);

	public int Run(string program, ImmutableArray<string> arguments, string? input)
	{
		try
		{
			using var process = Process.Start(new ProcessStartInfo(Find(program) ?? program, arguments)
			{
				UseShellExecute = false,
				RedirectStandardInput = input is not null,
				RedirectStandardOutput = true,
			})!;
			if (input is not null)
			{
				process.StandardInput.Write(input);
				process.StandardInput.Close();
			}

			process.StandardOutput.ReadToEnd();
			process.WaitForExit();
			return process.ExitCode;
		}
		catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException)
		{
			return -1;
		}
	}
}
