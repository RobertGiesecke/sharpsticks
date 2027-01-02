namespace SharpSticks.App;

/// <summary>Looks for what a build needs beyond the app itself.</summary>
/// <param name="processes">Starts nothing but the finder that Visual Studio has installed.</param>
internal sealed class BuildTools(IScriptProcessRunner processes)
{
	private static readonly TimeSpan _Patience = TimeSpan.FromSeconds(20);

	/// <summary>The start of the app waits for it.</summary>
	private static readonly TimeSpan _ShortPatience = TimeSpan.FromSeconds(5);

	/// <summary>The SDK that builds the user's code.</summary>
	private const int Sdk = 11;

	/// <summary>Whether the .NET SDK for the user's own code is there. The program dotnet alone isn't enough: it may only run programs, or be older.</summary>
	/// <returns>Also true if dotnet doesn't answer: nobody knows then.</returns>
	public async Task<bool> HasSdkAsync(CancellationToken cancellation)
	{
		if (processes.FindDotnet() is not { } dotnet)
		{
			return false;
		}

		try
		{
			var result = await processes.RunAsync(new() { File = dotnet, Arguments = ["--list-sdks"], Folder = Path.GetDirectoryName(dotnet)!, Timeout = _ShortPatience }, cancellation).ConfigureAwait(false);
			// Such as "11.0.100 [/usr/share/dotnet/sdk]".
			return result.End == ScriptProcessEnd.TimedOut || result.Output.Any(static line => int.TryParse(line.Split('.')[0], out var major) && major >= Sdk);
		}
		catch (ProfileException)
		{
			return false;
		}
	}

	/// <summary>
	/// Whether a program can be compiled ahead of time here: that needs the linker of the C++ build tools on Windows, and
	/// clang or gcc on Linux. The same places are searched by the .NET SDK for it.
	/// </summary>
	public async Task<bool> HasNativeAsync(CancellationToken cancellation)
	{
		if (!OperatingSystem.IsWindows())
		{
			return IsOnPath("clang") || IsOnPath("gcc");
		}

		var finder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
		if (!File.Exists(finder))
		{
			return false;
		}

		var architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "ARM64" : "x86.x64";
		var result = await processes.RunAsync(new()
		{
			File = finder, Folder = Path.GetDirectoryName(finder)!, Timeout = _Patience,
			Arguments = ["-latest", "-prerelease", "-products", "*", "-requires", $"Microsoft.VisualStudio.Component.VC.Tools.{architecture}", "-property", "installationPath"],
		}, cancellation).ConfigureAwait(false);
		return result.ExitCode == 0 && result.Output.Any(static line => !string.IsNullOrWhiteSpace(line));
	}

	private static bool IsOnPath(string name) =>
		(Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
		.Where(Path.IsPathFullyQualified).Any(folder => File.Exists(Path.Combine(folder, name)));
}
