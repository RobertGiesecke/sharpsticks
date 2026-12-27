using System.Runtime.Versioning;

namespace SharpSticks.App.Windows;

[SupportedOSPlatform("windows")]
internal static class ParentConsole
{
	/// <summary>Writes into the terminal that started this program, if there is one.</summary>
	public static void Attach()
	{
		// Redirected output already has somewhere to go.
		if (!Console.IsOutputRedirected)
		{
			NativeMethods.AttachConsole(NativeMethods.AttachParentProcess);
		}
	}
}
