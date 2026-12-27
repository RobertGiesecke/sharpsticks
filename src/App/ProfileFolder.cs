namespace SharpSticks.App;

internal static class ProfileFolder
{
	public static void Open(string path)
	{
		using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
	}
}
