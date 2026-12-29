// Also a global using of the app, but the test project compiles this file too.
using System.Diagnostics;

namespace SharpSticks.App;

internal static class ProfileFolder
{
	public static void Open(string path)
	{
		using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
	}
}
