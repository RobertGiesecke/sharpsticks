using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SharpSticks.App.Windows;

/// <summary>The programs for links that Windows keeps for this user alone. Needs no administrator.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsStartLink : IStartLink
{
	private const string LinkKey = $@"Software\Classes\{StartLink.Scheme}";
	private const string CommandKey = $@"{LinkKey}\shell\open\command";

	public string? Command
	{
		get
		{
			using var key = Registry.CurrentUser.OpenSubKey(CommandKey);
			return key?.GetValue(null) as string;
		}
		set
		{
			if (value is null)
			{
				Registry.CurrentUser.DeleteSubKeyTree(LinkKey, throwOnMissingSubKey: false);
				return;
			}

			using (var link = Registry.CurrentUser.CreateSubKey(LinkKey))
			{
				// The browser asks with this name before it starts the program.
				link.SetValue(null, "URL:SharpSticks");
				link.SetValue("URL Protocol", string.Empty);
			}

			using var command = Registry.CurrentUser.CreateSubKey(CommandKey);
			command.SetValue(null, value);
		}
	}
}