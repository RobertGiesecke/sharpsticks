namespace SharpSticks.LinuxInput;

/// <summary>The window in front. Tests have one that they set.</summary>
internal interface IFocusedWindow : IDisposable
{
	/// <summary>The process of the window in front. Null if none is, or if the window doesn't say.</summary>
	int? ProcessId();
}

/// <summary>How this login session tells which window is in front.</summary>
internal enum FocusSource
{
	/// <summary>It doesn't: Wayland has no common way, and a terminal without a desktop has no windows.</summary>
	None,
	X11,
}

internal static class LinuxSession
{
	/// <param name="sessionType">XDG_SESSION_TYPE.</param>
	/// <param name="waylandDisplay">WAYLAND_DISPLAY.</param>
	/// <param name="display">DISPLAY.</param>
	public static FocusSource FocusSourceOf(string? sessionType, string? waylandDisplay, string? display)
	{
		// Under Wayland, DISPLAY is there for old programs, and its X server only knows their windows.
		if (string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(waylandDisplay))
		{
			return FocusSource.None;
		}

		return string.IsNullOrEmpty(display) ? FocusSource.None : FocusSource.X11;
	}

	public static FocusSource FocusSource => FocusSourceOf(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
		Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"), Environment.GetEnvironmentVariable("DISPLAY"));

	/// <summary>Null where the session doesn't tell, or where it can't be asked.</summary>
	public static IFocusedWindow? OpenFocusedWindow() => FocusSource == FocusSource.X11 ? X11FocusedWindow.TryOpen() : null;
}

/// <summary>
/// Asks the X server, as window managers publish it: <c>_NET_ACTIVE_WINDOW</c> on the root window, and
/// <c>_NET_WM_PID</c> on that window.
/// </summary>
//TODO: never run. Try on a real X11 session: a native game and one under Proton, both in a window and full screen.
internal sealed unsafe partial class X11FocusedWindow : IFocusedWindow
{
	private const string X11 = "libX11.so.6";
	private const nuint AnyPropertyType = 0;

	private readonly nint _Display;
	private readonly nuint _Root;
	private readonly nuint _ActiveWindow;
	private readonly nuint _ProcessId;

	private X11FocusedWindow(nint display)
	{
		_Display = display;
		_Root = XDefaultRootWindow(display);
		_ActiveWindow = XInternAtom(display, "_NET_ACTIVE_WINDOW", 0);
		_ProcessId = XInternAtom(display, "_NET_WM_PID", 0);
	}

	/// <summary>Null without an X server, without its library, or with a window manager that doesn't publish the window in front.</summary>
	public static X11FocusedWindow? TryOpen()
	{
		try
		{
			// A window that closes between two questions is an error to Xlib, and its own handler ends the process.
			XSetErrorHandler(&OnError);
			var display = XOpenDisplay(0);
			if (display == 0)
			{
				return null;
			}

			var window = new X11FocusedWindow(display);
			if (!window.TryRead(window._Root, window._ActiveWindow, out _))
			{
				window.Dispose();
				return null;
			}

			return window;
		}
		catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
		{
			return null;
		}
	}

	public int? ProcessId() =>
		TryRead(_Root, _ActiveWindow, out var window) && window != 0 && TryRead(window, _ProcessId, out var processId) && processId != 0
			? (int)processId
			: null;

	/// <summary>The first value of a property of 32-bit values, which Xlib gives as C longs.</summary>
	private bool TryRead(nuint window, nuint property, out nuint value)
	{
		value = 0;
		if (XGetWindowProperty(_Display, window, property, 0, 1, 0, AnyPropertyType, out _, out var format, out var count, out _, out var data) != 0
		    || data == 0)
		{
			return false;
		}

		var found = format == 32 && count >= 1;
		if (found)
		{
			value = *(nuint*)data;
		}

		XFree(data);
		return found;
	}

	public void Dispose() => XCloseDisplay(_Display);

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
	private static int OnError(nint display, nint error) => 0;

	[LibraryImport(X11)]
	private static partial nint XOpenDisplay(nint name);

	[LibraryImport(X11)]
	private static partial int XCloseDisplay(nint display);

	[LibraryImport(X11)]
	private static partial nuint XDefaultRootWindow(nint display);

	[LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)]
	private static partial nuint XInternAtom(nint display, string name, int onlyIfExists);

	[LibraryImport(X11)]
	private static partial int XGetWindowProperty(nint display, nuint window, nuint property, nint offset, nint length, int delete,
		nuint requestedType, out nuint actualType, out int actualFormat, out nuint count, out nuint bytesAfter, out nint data);

	[LibraryImport(X11)]
	private static partial int XFree(nint data);

	[LibraryImport(X11)]
	private static partial nint XSetErrorHandler(delegate* unmanaged[Cdecl]<nint, nint, int> handler);
}
