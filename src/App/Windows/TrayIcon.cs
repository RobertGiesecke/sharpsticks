using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static SharpSticks.App.Windows.NativeMethods;

namespace SharpSticks.App.Windows;

/// <summary>The icon next to the clock, with a menu to switch profiles.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class TrayIcon : IDisposable
{
	private const string WindowClassName = "SharpSticks.Tray";
	private const uint IconId = 1;

	private const uint IconMessage = WmApp + 1;
	private const uint RefreshMessage = WmApp + 2;
	private const uint AlreadyRunningMessage = WmApp + 3;

	/// <summary>With <see cref="AlreadyRunningMessage"/>: the second start was one without the editor.</summary>
	private const nint WithoutEditor = 1;

	private const int StopCommand = 1;
	private const int OpenFolderCommand = 2;
	private const int StartAtLoginCommand = 3;
	private const int QuitCommand = 4;
	private const int OpenEditorCommand = 5;
	private const int AutomaticCommand = 6;
	private const int SettingsCommand = 7;
	private const int FirstProfileCommand = 100;

	/// <summary>Windows gives a program about five seconds at logoff.</summary>
	private static readonly TimeSpan _EndSessionTimeout = TimeSpan.FromSeconds(4);

	// The window procedure is a plain function, and there is one icon per process.
	private static TrayIcon? _Instance;

	private readonly ProfileCatalog _Catalog;
	private readonly ProfileSupervisor _Supervisor;
	private readonly TrayEditor _Editor;
	private readonly ConcurrentQueue<(string Title, string Text, uint Icon)> _Notifications = new();
	private readonly uint _TaskbarCreatedMessage;
	private readonly nint _Window;
	private readonly nint _Icon;
	private bool _MenuIsOpen;

	private readonly ProfileAutomation? _Automation;

	/// <param name="automation">Starts profiles with their programs. Without it, they only start from this menu.</param>
	public TrayIcon(ProfileCatalog catalog, ProfileSupervisor supervisor, TrayEditor editor, ProfileAutomation? automation = null)
	{
		_Automation = automation;
		_Instance = this;
		_Catalog = catalog;
		_Supervisor = supervisor;
		_Editor = editor;
		_TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

		var module = GetModuleHandle(null);
		if (LoadIconMetric(module, ApplicationIconResource, LimSmall, out _Icon) != 0)
		{
			// Windows' own application icon has the same number.
			_ = LoadIconMetric(0, ApplicationIconResource, LimSmall, out _Icon);
		}

		fixed (char* className = WindowClassName)
		{
			if (RegisterClass(new WindowClass
			    {
				    Size = (uint)sizeof(WindowClass),
				    WindowProcedure = &WindowProcedure,
				    Instance = module,
				    ClassName = className,
			    }) == 0)
			{
				throw new Win32Exception();
			}
		}

		// Never shown. Not a message-only window, because those don't hear about a new taskbar or logoff.
		_Window = CreateWindow(0, WindowClassName, "SharpSticks", 0, 0, 0, 0, 0, 0, 0, module, 0);
		if (_Window == 0)
		{
			throw new Win32Exception();
		}

		AddIcon();
		_Supervisor.Changed += PostRefresh;
		_Supervisor.Failed += OnFailed;
		if (_Automation is not null)
		{
			_Automation.Changed += PostRefresh;
		}
	}

	/// <summary>
	/// Whether <see cref="Notify"/> plays the sound for notifications. While a game fills the screen, Windows can keep
	/// notifications back, and their own sound with them.
	/// </summary>
	public required Func<bool> PlaysSound { get; init; }

	public required IStartAtLogin Login { get; init; }

	/// <summary>Something the user has to know while no window of the app may be open. Called on any thread.</summary>
	public void Notify(string message)
	{
		if (PlaysSound())
		{
			PlaySound("Notification.Default", 0, SndAlias | SndAsync | SndNoDefault | SndSystem);
		}

		_Notifications.Enqueue(("SharpSticks", message, NiifWarning | NiifNoSound));
		PostRefresh();
	}

	/// <summary>What the profile does, if that is not what its mark in the menu says already.</summary>
	private string StateText(ProfileEntry profile)
	{
		if (profile.Obstacle is { } obstacle)
		{
			return $"{profile.Name} ({obstacle})";
		}

		var status = profile.Id is { } id ? _Automation?.StatusOf(id) : null;
		return status?.State switch
		{
			ProfileRunState.Paused when status.Program is { } program => $"{profile.Name} (paused, {program} is not in focus)",
			ProfileRunState.Waiting when status.Program is { } program => $"{profile.Name} (waiting for {program})",
			ProfileRunState.Queued => $"{profile.Name} (not running, another profile goes first)",
			ProfileRunState.Blocked => $"{profile.Name} (can't run)",
			_ => profile.Name,
		};
	}

	/// <summary>Opens the editor of the app that runs already. If it has none, or this start wants none, a notification says that it runs.</summary>
	/// <returns>False if it doesn't react.</returns>
	public static bool ShowRunningInstance(bool wantsEditor)
	{
		// Two starts at once: the other one may not have its window yet.
		for (var attempt = 0; attempt < 20; attempt++)
		{
			if (FindWindow(WindowClassName, null) is not 0 and var window)
			{
				// Windows only lets the program that the user has just started put a window in front, unless it passes that on.
				_ = GetWindowThreadProcessId(window, out var process);
				AllowSetForegroundWindow(process);
				return PostMessage(window, AlreadyRunningMessage, wantsEditor ? 0 : WithoutEditor, 0);
			}

			Thread.Sleep(250);
		}

		return false;
	}

	/// <summary>Returns when the user quits.</summary>
	public void Run()
	{
		while (GetMessage(out var message, 0, 0, 0) > 0)
		{
			DispatchMessage(message);
		}
	}

	public void Dispose()
	{
		_Supervisor.Changed -= PostRefresh;
		_Supervisor.Failed -= OnFailed;
		if (_Automation is not null)
		{
			_Automation.Changed -= PostRefresh;
		}

		_Instance = null;
	}

	private void PostRefresh() => PostMessage(_Window, RefreshMessage, 0, 0);

	private void OnFailed(ProfileEntry entry, string message)
	{
		_Notifications.Enqueue((entry.Name, message, NiifWarning));
		PostRefresh();
	}

	[UnmanagedCallersOnly]
	private static nint WindowProcedure(nint window, uint message, nint wParam, nint lParam)
	{
		try
		{
			if (_Instance?.Handle(window, message, wParam, lParam) == true)
			{
				return 0;
			}
		}
		// An exception can't pass through Windows' code. It would end the process without a trace.
		catch (Exception exception)
		{
			_Instance?.ShowNotification("SharpSticks", exception.Message);
			return 0;
		}

		return DefaultWindowProcedure(window, message, wParam, lParam);
	}

	private bool Handle(nint window, uint message, nint wParam, nint lParam)
	{
		switch (message)
		{
			case IconMessage:
				// The low word is what happened, the coordinates are in the other parameter.
				if ((uint)(lParam & 0xFFFF) is WmContextMenu or NinSelect or NinKeySelect)
				{
					ShowMenu((short)(wParam & 0xFFFF), (short)((wParam >> 16) & 0xFFFF));
				}

				return true;
			case RefreshMessage:
				Refresh();
				return true;
			case AlreadyRunningMessage:
				if (_Editor.OnSecondStart(wantsEditor: wParam != WithoutEditor) is { } answer)
				{
					ShowNotification("SharpSticks", answer, NiifInfo);
				}

				return true;
			case WmEndSession when wParam != 0:
				// Windows ends the process when this returns.
				_Supervisor.StopAsync().Wait(_EndSessionTimeout);
				return true;
			case WmClose:
				DestroyWindow(window);
				return true;
			case WmDestroy:
				ShellNotifyIcon(NimDelete, NewData());
				PostQuitMessage(0);
				return true;
			case var other when other == _TaskbarCreatedMessage:
				// Explorer was restarted and has forgotten all icons.
				AddIcon();
				return true;
			default:
				return false;
		}
	}

	private void ShowMenu(int x, int y)
	{
		if (_MenuIsOpen)
		{
			return;
		}

		var profiles = _Catalog.Read();
		var current = _Supervisor.Current;
		var startAtLogin = Login.IsEnabled;
		var menu = CreatePopupMenu();
		int command;
		try
		{
			_MenuIsOpen = true;
			if (profiles.IsEmpty)
			{
				AppendMenu(menu, MfGrayed, 0, "No profiles yet");
			}

			for (var index = 0; index < profiles.Length; index++)
			{
				var profile = profiles[index];
				var isCurrent = string.Equals(profile.Path, current?.Path, StringComparison.OrdinalIgnoreCase);
				// The editor can give one of the two a new id. One that can't be read can still be chosen: the message then says why.
				AppendMenu(menu, (isCurrent ? MfChecked : MfString) | (profile.HasTwin ? MfGrayed : MfString), (nuint)(FirstProfileCommand + index),
					MenuText(StateText(profile)));
			}

			AppendMenu(menu, MfSeparator, 0, null);
			if (_Automation is not null)
			{
				// Checked while programs decide. After a profile was picked by hand, this gives it back to them.
				AppendMenu(menu, _Automation.IsAutomatic ? MfChecked : MfString, AutomaticCommand, "&Automatic");
			}

			AppendMenu(menu, current is null ? MfGrayed : MfString, StopCommand, "&Stop profile");
			AppendMenu(menu, MfSeparator, 0, null);
			AppendMenu(menu, _Editor.CanOpen ? MfString : MfGrayed, OpenEditorCommand, _Editor.MenuText);
			AppendMenu(menu, _Editor.CanOpen ? MfString : MfGrayed, SettingsCommand, "Se&ttings");
			AppendMenu(menu, MfString, OpenFolderCommand, "&Open profile folder");
			AppendMenu(menu, startAtLogin ? MfChecked : MfString, StartAtLoginCommand, "Start at &login");
			AppendMenu(menu, MfSeparator, 0, null);
			AppendMenu(menu, MfString, QuitCommand, "&Quit");

			// Without these two, the menu stays open when the user clicks somewhere else.
			SetForegroundWindow(_Window);
			var alignment = GetSystemMetrics(SmMenuDropAlignment) != 0 ? TpmRightAlign : 0;
			command = TrackPopupMenuEx(menu, TpmRightButton | TpmReturnCmd | TpmNoNotify | alignment, x, y, _Window, 0);
			PostMessage(_Window, WmNull, 0, 0);
		}
		finally
		{
			_MenuIsOpen = false;
			DestroyMenu(menu);
		}

		switch (command)
		{
			case StopCommand:
				_ = _Automation?.StopByHandAsync() ?? _Supervisor.StopAsync();
				break;
			case AutomaticCommand:
				_Automation?.Automatic();
				break;
			case OpenEditorCommand:
				_Editor.Open();
				break;
			case SettingsCommand:
				_Editor.Open(EditorServer.SettingsPage);
				break;
			case OpenFolderCommand:
				_Catalog.EnsureFolder();
				ProfileFolder.Open(_Catalog.Folder);
				break;
			case StartAtLoginCommand:
				Login.IsEnabled = !startAtLogin;
				break;
			case QuitCommand:
				_ = QuitAsync();
				break;
			case >= FirstProfileCommand:
				var picked = profiles[command - FirstProfileCommand];
				// One that can't be read has no id. Starting it says why.
				_ = _Automation is not null && picked.Id is { } pickedId ? _Automation.RunByHandAsync(pickedId) : _Supervisor.SwitchToAsync(picked);
				break;
		}
	}

	private async Task QuitAsync()
	{
		await _Supervisor.StopAsync().ConfigureAwait(false);
		// Only the thread that created a window can destroy it.
		PostMessage(_Window, WmClose, 0, 0);
	}

	/// <summary>An ampersand marks the letter to press, so one in a name has to be doubled.</summary>
	private static string MenuText(string text) => text.Replace("&", "&&").ReplaceLineEndings(" ").Replace('\t', ' ');

	private NotifyIconData NewData() => new()
	{
		Size = (uint)sizeof(NotifyIconData),
		Window = _Window,
		Id = IconId,
	};

	private void AddIcon()
	{
		var data = NewData();
		data.Flags = NifMessage | NifIcon | NifTip | NifShowTip;
		data.CallbackMessage = IconMessage;
		data.Icon = _Icon;
		SetTip(ref data);
		ShellNotifyIcon(NimAdd, data);

		data.Version = NotifyIconVersion4;
		ShellNotifyIcon(NimSetVersion, data);
	}

	private void Refresh()
	{
		var data = NewData();
		data.Flags = NifTip | NifShowTip;
		SetTip(ref data);
		ShellNotifyIcon(NimModify, data);

		while (_Notifications.TryDequeue(out var notification))
		{
			ShowNotification(notification.Title, notification.Text, notification.Icon);
		}
	}

	private void SetTip(ref NotifyIconData data)
	{
		fixed (char* tip = data.Tip)
		{
			Copy(_Supervisor.Current is { } current ? $"SharpSticks: {current.Name}" : "SharpSticks: no profile running",
				new(tip, NotifyIconData.TipLength));
		}
	}

	private void ShowNotification(string title, string text, uint icon = NiifWarning)
	{
		var data = NewData();
		data.Flags = NifInfo;
		data.InfoFlags = icon;
		Copy(title, new(data.InfoTitle, NotifyIconData.InfoTitleLength));
		Copy(text, new(data.Info, NotifyIconData.InfoLength));
		ShellNotifyIcon(NimModify, data);
	}

	/// <summary>Cuts text that is too long. The rest of the buffer is already zero.</summary>
	private static void Copy(string text, Span<char> target) =>
		text.AsSpan(0, Math.Min(text.Length, target.Length - 1)).CopyTo(target);
}
