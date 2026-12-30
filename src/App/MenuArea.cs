namespace SharpSticks.App;

/// <summary>
/// The way to the menu of the tray icon takes the focus from the game, and that pauses a profile before the menu is there to
/// say what runs. So this remembers what ran when the user went to the taskbar. Only used by the thread of the tray icon.
/// </summary>
/// <param name="runs">Knows what runs.</param>
internal sealed class MenuArea(IProfileRuns runs)
{
	/// <summary>The class of the window of the tray icon, which has to be in front while its menu is open.</summary>
	public const string TrayWindow = "SharpSticks.Tray";

	private bool _IsInFront;

	/// <summary>The profile that ran when the taskbar came to the front. Null if none did, or if another window is in front.</summary>
	public ProfileEntry? Ran { get; private set; }

	/// <summary>Another window is in front now.</summary>
	/// <param name="windowClass">The name of its class. Empty if it is gone already, which says nothing.</param>
	public void OnForeground(string windowClass)
	{
		if (windowClass.Length == 0)
		{
			return;
		}

		var wasInFront = _IsInFront;
		_IsInFront = windowClass is TrayWindow
			// The taskbar, the one of another screen, and the icons that it has no room for: up to Windows 10, and since 11.
			or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland";
		if (!_IsInFront)
		{
			Ran = null;
		}
		else if (!wasInFront)
		{
			Ran = runs.Steering.IsPaused ? null : runs.Running;
		}
	}
}
