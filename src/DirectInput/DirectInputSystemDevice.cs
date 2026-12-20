namespace SharpSticks.DirectInput;

/// <summary>One entry of a fixed DirectInput data format (the <c>c_dfDIMouse2</c> / <c>c_dfDIKeyboard</c> layouts).</summary>
internal readonly record struct SystemObjectFormat(Guid? Guid, uint Offset, uint Type);

/// <summary>
/// Opens the DirectInput system mouse or keyboard: background, non-exclusive (the game still
/// gets every event), event-notified.
/// </summary>
internal static unsafe class DirectInputSystemDevice
{
	public static nint Open(
		string name,
		in Guid deviceGuid,
		ReadOnlySpan<SystemObjectFormat> objects,
		uint formatFlags,
		uint dataSize,
		out AutoResetEvent dataAvailable)
	{
		var directInput = DirectInputDeviceEnumerator.GetOrCreateContext();
		var createResult = DirectInputNative.CreateDevice(directInput, in deviceGuid, out var device);
		if (!DirectInputNative.Succeeded(createResult) || device == 0)
		{
			throw Failure(name, "CreateDevice", createResult);
		}

		AutoResetEvent? evt = null;
		var success = false;
		try
		{
			var windowHandle = DirectInputNative.GetConsoleWindow();
			if (windowHandle == 0)
			{
				windowHandle = DirectInputNative.GetDesktopWindow();
			}

			var result = DirectInputNative.SetCooperativeLevel(
				device, windowHandle, DirectInputNative.DiSclBackground | DirectInputNative.DiSclNonExclusive);
			if (!DirectInputNative.Succeeded(result))
			{
				throw Failure(name, "SetCooperativeLevel", result);
			}

			result = SetFormat(device, objects, formatFlags, dataSize);
			if (!DirectInputNative.Succeeded(result))
			{
				throw Failure(name, "SetDataFormat", result);
			}

			var eventHandle = DirectInputNative.CreateEventW(0, false, false, 0);
			if (eventHandle == 0)
			{
				throw new InvalidOperationException($"Could not create the event for the DirectInput {name}.");
			}

			result = DirectInputNative.SetEventNotification(device, eventHandle);
			if (!DirectInputNative.Succeeded(result))
			{
				DirectInputNative.CloseHandle(eventHandle);
				throw Failure(name, "SetEventNotification", result);
			}

			evt = new(false);
			evt.SafeWaitHandle = new(eventHandle, ownsHandle: true);

			result = DirectInputNative.Acquire(device);
			if (!DirectInputNative.Succeeded(result))
			{
				throw Failure(name, "Acquire", result);
			}

			success = true;
			dataAvailable = evt;
			return device;
		}
		finally
		{
			if (!success)
			{
				Close(device, evt);
			}
		}
	}

	/// <summary>GetDeviceState, re-acquiring once if the device was lost.</summary>
	public static int ReadState(nint device, int size, void* data)
	{
		var result = DirectInputNative.GetDeviceState(device, size, data);
		if (!DirectInputNative.Succeeded(result)
		    && DirectInputNative.Succeeded(DirectInputNative.Acquire(device)))
		{
			result = DirectInputNative.GetDeviceState(device, size, data);
		}

		return result;
	}

	public static void Close(nint device, AutoResetEvent? dataAvailable)
	{
		DirectInputNative.SetEventNotification(device, 0);
		dataAvailable?.Dispose();
		DirectInputNative.Unacquire(device);
		DirectInputNative.Release(device);
	}

	private static int SetFormat(nint device, ReadOnlySpan<SystemObjectFormat> objects, uint flags, uint dataSize)
	{
		// DirectInput copies the format, so the block (GUIDs included) only has to outlive the call.
		var objectBytes = objects.Length * sizeof(DirectInputObjectDataFormat);
		var block = (byte*)NativeMemory.Alloc((nuint)(objectBytes + objects.Length * sizeof(Guid)));
		try
		{
			var formats = (DirectInputObjectDataFormat*)block;
			var guids = (Guid*)(block + objectBytes);
			for (var index = 0; index < objects.Length; index++)
			{
				var entry = objects[index];
				nint guidPointer = 0;
				if (entry.Guid is { } guid)
				{
					guids[index] = guid;
					guidPointer = (nint)(guids + index);
				}

				formats[index] = new()
				{
					GuidPointer = guidPointer,
					Offset = entry.Offset,
					Type = entry.Type,
					Flags = 0,
				};
			}

			var format = new DirectInputDataFormat
			{
				Size = (uint)sizeof(DirectInputDataFormat),
				ObjectSize = (uint)sizeof(DirectInputObjectDataFormat),
				Flags = flags,
				DataSize = dataSize,
				ObjectCount = (uint)objects.Length,
				ObjectDataFormats = (nint)formats,
			};
			return DirectInputNative.SetDataFormat(device, in format);
		}
		finally
		{
			NativeMemory.Free(block);
		}
	}

	private static InvalidOperationException Failure(string name, string call, int result) =>
		new($"DirectInput {call} failed for the system {name} with HRESULT 0x{result:X8}.");
}