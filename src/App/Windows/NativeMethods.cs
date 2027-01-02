using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SharpSticks.App.Windows;

[SupportedOSPlatform("windows")]
internal static unsafe partial class NativeMethods
{
	public const uint AttachParentProcess = 0xFFFFFFFF;

	public const uint WmDestroy = 0x0002;
	public const uint WmClose = 0x0010;
	public const uint WmEndSession = 0x0016;
	public const uint WmNull = 0x0000;
	public const uint WmContextMenu = 0x007B;
	public const uint WmLButtonUp = 0x0202;
	public const uint WmApp = 0x8000;

	/// <summary>Sent by the icon for a click or Enter, instead of the raw mouse messages.</summary>
	public const uint NinSelect = 0x0400;
	public const uint NinKeySelect = 0x0401;

	public const uint NimAdd = 0;
	public const uint NimModify = 1;
	public const uint NimDelete = 2;
	public const uint NimSetVersion = 4;
	public const uint NotifyIconVersion4 = 4;

	public const uint NifMessage = 0x01;
	public const uint NifIcon = 0x02;
	public const uint NifTip = 0x04;
	public const uint NifInfo = 0x10;
	public const uint NifShowTip = 0x80;

	public const uint NiifInfo = 0x1;
	public const uint NiifWarning = 0x2;
	public const uint NiifNoSound = 0x10;

	public const uint SndAsync = 0x1;
	public const uint SndNoDefault = 0x2;
	public const uint SndAlias = 0x10000;

	/// <summary>With the volume that Windows has for its own sounds.</summary>
	public const uint SndSystem = 0x200000;

	public const uint MfString = 0x000;
	public const uint MfGrayed = 0x001;
	public const uint MfPopup = 0x010;
	public const uint MfChecked = 0x008;
	public const uint MfSeparator = 0x800;

	public const uint TpmRightButton = 0x0002;
	public const uint TpmReturnCmd = 0x0100;
	public const uint TpmNoNotify = 0x0080;

	public const int SmMenuDropAlignment = 40;
	public const uint TpmRightAlign = 0x0008;

	/// <summary>The id that the C# compiler gives to the application icon.</summary>
	public const nint ApplicationIconResource = 32512;

	public const int LimSmall = 0;

	[StructLayout(LayoutKind.Sequential)]
	public struct WindowClass
	{
		public uint Size;
		public uint Style;
		public delegate* unmanaged<nint, uint, nint, nint, nint> WindowProcedure;
		public int ClassExtra;
		public int WindowExtra;
		public nint Instance;
		public nint Icon;
		public nint Cursor;
		public nint Background;
		public char* MenuName;
		public char* ClassName;
		public nint SmallIcon;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct Point
	{
		public int X;
		public int Y;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct Message
	{
		public nint Window;
		public uint Id;
		public nint WParam;
		public nint LParam;
		public uint Time;
		public Point Position;
		public uint Private;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct NotifyIconData
	{
		public const int TipLength = 128;
		public const int InfoLength = 256;
		public const int InfoTitleLength = 64;

		public uint Size;
		public nint Window;
		public uint Id;
		public uint Flags;
		public uint CallbackMessage;
		public nint Icon;
		public fixed char Tip[TipLength];
		public uint State;
		public uint StateMask;
		public fixed char Info[InfoLength];
		public uint Version;
		public fixed char InfoTitle[InfoTitleLength];
		public uint InfoFlags;
		public Guid ItemGuid;
		public nint BalloonIcon;
	}

	[LibraryImport("kernel32")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool AttachConsole(uint processId);

	[LibraryImport("kernel32", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
	public static partial nint GetModuleHandle(string? moduleName);

	[LibraryImport("shell32", EntryPoint = "Shell_NotifyIconW")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool ShellNotifyIcon(uint message, in NotifyIconData data);

	[LibraryImport("winmm", EntryPoint = "PlaySoundW", StringMarshalling = StringMarshalling.Utf16)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool PlaySound(string sound, nint module, uint flags);

	[LibraryImport("comctl32")]
	public static partial int LoadIconMetric(nint instance, nint name, int size, out nint icon);

	[LibraryImport("user32", EntryPoint = "RegisterClassExW", SetLastError = true)]
	public static partial ushort RegisterClass(in WindowClass windowClass);

	[LibraryImport("user32", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
	public static partial nint CreateWindow(uint extendedStyle, string className, string windowName, uint style,
		int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

	[LibraryImport("user32")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool DestroyWindow(nint window);

	[LibraryImport("user32", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
	public static partial nint FindWindow(string className, string? windowName);

	[LibraryImport("user32", EntryPoint = "DefWindowProcW")]
	public static partial nint DefaultWindowProcedure(nint window, uint message, nint wParam, nint lParam);

	[LibraryImport("user32", EntryPoint = "GetMessageW")]
	public static partial int GetMessage(out Message message, nint window, uint min, uint max);

	[LibraryImport("user32", EntryPoint = "DispatchMessageW")]
	public static partial nint DispatchMessage(in Message message);

	[LibraryImport("user32", EntryPoint = "PostMessageW")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool PostMessage(nint window, uint message, nint wParam, nint lParam);

	[LibraryImport("user32")]
	public static partial void PostQuitMessage(int exitCode);

	[LibraryImport("user32", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
	public static partial uint RegisterWindowMessage(string name);

	[LibraryImport("user32")]
	public static partial nint CreatePopupMenu();

	[LibraryImport("user32")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool DestroyMenu(nint menu);

	[LibraryImport("user32", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool AppendMenu(nint menu, uint flags, nuint id, string? text);

	[LibraryImport("user32")]
	public static partial int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);

	[LibraryImport("user32")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool SetForegroundWindow(nint window);

	[LibraryImport("user32")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool AllowSetForegroundWindow(uint processId);

	[LibraryImport("user32")]
	public static partial uint GetWindowThreadProcessId(nint window, out uint processId);

	[LibraryImport("user32")]
	public static partial int GetSystemMetrics(int index);

	public const uint EventSystemForeground = 3;
	public const uint WinEventOutOfContext = 0;

	[LibraryImport("user32")]
	public static partial nint SetWinEventHook(uint min, uint max, nint module,
		delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> callback, uint processId, uint threadId, uint flags);

	[LibraryImport("user32")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static partial bool UnhookWinEvent(nint hook);

	[LibraryImport("user32", EntryPoint = "GetClassNameW")]
	public static partial int GetClassName(nint window, char* name, int length);
}
