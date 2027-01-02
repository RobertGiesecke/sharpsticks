namespace SharpSticks.Tests;

/// <summary>A whole path on the system of the tests, where the app looks at whether it is one.</summary>
internal static class PcPath
{
	/// <param name="path">As on Windows, such as C:\Scripts\one.cs.</param>
	public static string Of(string path) => OperatingSystem.IsWindows() ? path : path[2..].Replace('\\', '/');
}
