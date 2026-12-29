namespace SharpSticks.App;

/// <summary>Looks for what a build needs beyond the app itself.</summary>
/// <param name="processes">Starts nothing but the finder that Visual Studio has installed.</param>
internal sealed class BuildTools(IScriptProcessRunner processes)
{
	private static readonly TimeSpan _Patience = TimeSpan.FromSeconds(20);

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
