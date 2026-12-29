using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SharpSticks.App.Windows;

/// <summary>The user's own list of programs that Windows starts at login. Needs no administrator.</summary>
[SupportedOSPlatform("windows")]
internal static class StartAtLogin
{
	private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
	private const string ValueName = "SharpSticks";

	private static string Command => $"\"{Environment.ProcessPath}\"";

	/// <summary>False if another copy of the program is registered, so that switching it on takes over.</summary>
	public static bool IsEnabled
	{
		get
		{
			using var key = Registry.CurrentUser.OpenSubKey(RunKey);
			return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
		}
		set
		{
			using var key = Registry.CurrentUser.CreateSubKey(RunKey);
			if (value)
			{
				key.SetValue(ValueName, Command);
			}
			else
			{
				key.DeleteValue(ValueName, throwOnMissingValue: false);
			}
		}
	}
}

/// <summary><see cref="StartAtLogin"/> for the settings page of the editor.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsStartAtLogin : IStartAtLogin
{
	public bool IsEnabled
	{
		get => StartAtLogin.IsEnabled;
		set => StartAtLogin.IsEnabled = value;
	}
}
