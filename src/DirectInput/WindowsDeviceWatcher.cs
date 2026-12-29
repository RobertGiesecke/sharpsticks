namespace SharpSticks.DirectInput;

/// <summary>
/// Hears from Windows when a HID device arrives or leaves (<c>CM_Register_Notification</c>, which needs neither a
/// window nor a message loop). Windows calls back on a thread of its own.
/// </summary>
internal sealed unsafe partial class WindowsDeviceWatcher : IDeviceWatcher
{
	private const uint ConfigRetSuccess = 0;
	private const uint FilterTypeDeviceInterface = 0;
	private const uint ActionDeviceInterfaceArrival = 0;
	private const uint ActionDeviceInterfaceRemoval = 1;

	// GUID_DEVINTERFACE_HID: every joystick, and also every mouse and keyboard, which costs one more look.
	private static readonly Guid HidInterface = new(0x4D1E55B2, 0xF16F, 0x11CF, 0x88, 0xCB, 0x00, 0x11, 0x11, 0x00, 0x00, 0x30);

	private GCHandle _Self;
	private nint _Notification;

	public event Action? DevicesMayHaveChanged;

	private WindowsDeviceWatcher()
	{
	}

	/// <summary>Null if Windows refuses, which leaves a failed read as the only sign of a lost device.</summary>
	public static WindowsDeviceWatcher? TryStart()
	{
		var watcher = new WindowsDeviceWatcher();
		watcher._Self = GCHandle.Alloc(watcher);
		var filter = new NotifyFilter
		{
			Size = (uint)sizeof(NotifyFilter),
			FilterType = FilterTypeDeviceInterface,
			ClassGuid = HidInterface,
		};
		try
		{
			if (CM_Register_Notification(&filter, GCHandle.ToIntPtr(watcher._Self), &OnNotification, out watcher._Notification) == ConfigRetSuccess)
			{
				return watcher;
			}
		}
		catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
		{
			// Older than Windows 8.
		}

		watcher._Self.Free();
		return null;
	}

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
	private static uint OnNotification(nint notification, nint context, uint action, void* eventData, uint eventDataSize)
	{
		if (action is ActionDeviceInterfaceArrival or ActionDeviceInterfaceRemoval
		    && GCHandle.FromIntPtr(context).Target is WindowsDeviceWatcher watcher)
		{
			try
			{
				watcher.DevicesMayHaveChanged?.Invoke();
			}
			catch (Exception)
			{
				// Nothing of a listener may reach Windows.
			}
		}

		return 0;
	}

	public void Dispose()
	{
		var notification = Interlocked.Exchange(ref _Notification, 0);
		if (notification == 0)
		{
			return;
		}

		// Waits for a callback that is running, so that the handle can go afterwards.
		CM_Unregister_Notification(notification);
		_Self.Free();
	}

	// CM_NOTIFY_FILTER: sixteen bytes of header and a union whose largest member is an instance id of 200 characters.
	[StructLayout(LayoutKind.Explicit, Size = 416)]
	private struct NotifyFilter
	{
		[FieldOffset(0)] public uint Size;
		[FieldOffset(4)] public uint Flags;
		[FieldOffset(8)] public uint FilterType;
		[FieldOffset(12)] public uint Reserved;
		[FieldOffset(16)] public Guid ClassGuid;
	}

	[LibraryImport("cfgmgr32.dll")]
	private static partial uint CM_Register_Notification(
		NotifyFilter* filter, nint context, delegate* unmanaged[Stdcall]<nint, nint, uint, void*, uint, uint> callback, out nint notification);

	[LibraryImport("cfgmgr32.dll")]
	private static partial uint CM_Unregister_Notification(nint notification);
}
