using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SharpSticks.App.Windows;

/// <summary>The user's own list of programs that Windows starts at login. Needs no administrator.</summary>
/// <param name="options">How this run was started. Switched on, the next login starts it in the same way.</param>
[SupportedOSPlatform("windows")]
internal sealed class StartAtLogin(TrayOptions options) : IStartAtLogin
{
	private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
	private const string ValueName = "SharpSticks";

	private static string Program => $"\"{Environment.ProcessPath}\"";

	/// <summary>False if another copy of the program is registered, so that switching it on takes over.</summary>
	public bool IsEnabled
	{
		get
		{
			using var key = Registry.CurrentUser.OpenSubKey(RunKey);
			return TrayOptions.IsCommandOf(Program, key?.GetValue(ValueName) as string, StringComparison.OrdinalIgnoreCase);
		}
		set
		{
			using var key = Registry.CurrentUser.CreateSubKey(RunKey);
			if (value)
			{
				key.SetValue(ValueName, options.CommandOf(Program));
			}
			else
			{
				key.DeleteValue(ValueName, throwOnMissingValue: false);
			}
		}
	}
}