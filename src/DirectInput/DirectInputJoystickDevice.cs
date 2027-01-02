using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace SharpSticks.DirectInput;

public sealed unsafe class DirectInputJoystickDevice : JoystickDevice,
	IJoystickDeviceWithFactory<DirectInputJoystickDevice>
{
	private const int AxisRangeMin = -32767;
	private const int AxisRangeMax = 32767;
	private const int DefaultAxisRangeMin = 0;
	private const int DefaultAxisRangeMax = 65535;
	private readonly PooledDictionary<Axis, AxisDecoderKind> _AxisDecoderKinds;
	private readonly FrozenDictionary<Axis, AxisRange> _AxisRanges;
	private readonly nint _DevicePointer;

	/// <summary>How many hats the device has. DirectInput leaves the others at 0, which would read as "up".</summary>
	private readonly int _Hats;
	private readonly UInt128 _Buttons;
	private readonly ReadFailureText _Failure;
	private bool _Disposed;

	/// <summary>Null for everything that isn't an Xbox controller.</summary>
	private readonly XboxTriggers? _Triggers;

	/// <summary>Both triggers of an Xbox controller, as DirectInput has them.</summary>
	private readonly AxisBinding _SharedTriggers;

	public static DirectInputJoystickDeviceFactory Factory => DirectInputJoystickDeviceFactory.Instance;

	static IJoystickDeviceFactory<DirectInputJoystickDevice> IJoystickDeviceWithFactory<DirectInputJoystickDevice>.
		Factory => Factory;

	[SetsRequiredMembers]
	private DirectInputJoystickDevice(
		int deviceId,
		DirectInputDeviceInfo info,
		DirectInputDeviceCaps caps,
		nint devicePointer,
		ImmutableArray<Axis> physicalAxes,
		FrozenDictionary<Axis, AxisRange> axisRanges,
		int hats,
		UInt128 buttons,
		WaitHandle dataAvailable,
		XboxTriggers? triggers)
	{
		_Triggers = triggers;
		_SharedTriggers = new(deviceId, Axis.Z);
		_Hats = hats;
		_Buttons = buttons;
		DeviceId = deviceId;
		_Failure = new($"joystick {deviceId}");
		InstanceGuid = info.InstanceGuid;
		ProductGuid = info.ProductGuid;
		Name = info.ProductName;
		InstanceName = info.InstanceName;
		Capabilities = new(caps.Axes + (triggers is null ? 0u : 2u), caps.Buttons, (uint)hats);
		PhysicalAxes = physicalAxes;
		_DevicePointer = devicePointer;
		_AxisRanges = axisRanges;
		DataAvailable = dataAvailable;
		_AxisDecoderKinds = new(physicalAxes.Length);
	}

	/// <summary>The device numbers its buttons itself and can leave numbers out, so their count doesn't say it.</summary>
	public override bool HasButton(int number) => number is >= 1 and <= 128 && (_Buttons >> (number - 1) & 1) != 0;

	public override void Dispose()
	{
		if (_Disposed)
		{
			return;
		}

		_Disposed = true;
		DirectInputNative.SetEventNotification(_DevicePointer, 0);
		DataAvailable.Dispose();
		_AxisDecoderKinds.Dispose();
		DirectInputNative.Unacquire(_DevicePointer);
		DirectInputNative.Release(_DevicePointer);
	}

	/// <inheritdoc/>
	public override bool StartsSilent => true;

	public override bool TryReadState(out JoystickState state, out string? error)
	{
		var pollResult = DirectInputNative.Poll(_DevicePointer);
		if (!DirectInputNative.Succeeded(pollResult))
		{
			var acquireResult = DirectInputNative.Acquire(_DevicePointer);
			if (!DirectInputNative.Succeeded(acquireResult))
			{
				state = default;
				error = _Failure.Of("acquire", acquireResult);
				return false;
			}

			pollResult = DirectInputNative.Poll(_DevicePointer);
		}

		var stateResult = DirectInputNative.GetDeviceState(_DevicePointer, out var rawState);
		if (!DirectInputNative.Succeeded(stateResult))
		{
			var acquireResult = DirectInputNative.Acquire(_DevicePointer);
			if (DirectInputNative.Succeeded(acquireResult))
			{
				stateResult = DirectInputNative.GetDeviceState(_DevicePointer, out rawState);
			}

			if (!DirectInputNative.Succeeded(stateResult))
			{
				state = default;
				error = _Failure.Of("GetDeviceState", stateResult);
				return false;
			}
		}

		state = JoystickState.FromNative(rawState, _Hats);
		if (_Triggers is not null)
		{
			_Triggers.AddTo(ref state, ReadNormalizedAxisValue(in state, _SharedTriggers));
		}

		error = null;
		return true;
	}


	public override double ReadNormalizedAxisValue(in JoystickState state, AxisBinding binding)
	{
		return ReadAxisDebugSample(state, binding).NormalizedValue;
	}

	public override AxisDebugSample ReadAxisDebugSample(in JoystickState state, AxisBinding binding)
	{
		var rawValue = state.GetAxisValue(binding.Axis);
		if (!_AxisRanges.TryGetValue(binding.Axis, out var range))
		{
			range = GetFallbackRange(rawValue);
		}

		var normalized = Normalize(
			binding.Axis,
			rawValue,
			range,
			binding,
			out var decoderKind
		);
		// Many sticks keep reporting 0..65535 after the range was set to a centered one, and the value is
		// then read that way. The range reported with the raw value has to be the one it was read in, or
		// a centered stick looks fully deflected to whoever shows the raw value.
		if (range is { Min: < 0, Max: > 0 } && decoderKind != AxisDecoderKind.NativeSigned)
		{
			range = new(0, GetUnsignedCenteredMax(range));
		}

		return new(rawValue, range.Min, range.Max, normalized, decoderKind);
	}

	private static AxisRange GetFallbackRange(int rawValue)
	{
		if (rawValue < AxisRangeMin || rawValue > AxisRangeMax)
		{
			return new(DefaultAxisRangeMin, DefaultAxisRangeMax);
		}

		return new(AxisRangeMin, AxisRangeMax);
	}

	internal static DirectInputJoystickDevice? OpenDevice(nint directInput, DirectInputDeviceInfo info)
	{
		var instanceGuid = info.InstanceGuid;
		var createResult = DirectInputNative.CreateDevice(directInput, in instanceGuid, out var devicePointer);
		if (!DirectInputNative.Succeeded(createResult) || devicePointer == 0)
		{
			return null;
		}

		var windowHandle = DirectInputNative.GetConsoleWindow();
		if (windowHandle == IntPtr.Zero)
		{
			windowHandle = DirectInputNative.GetDesktopWindow();
		}

		AutoResetEvent? dataAvailable = null;
		var success = false;
		try
		{
			var cooperativeResult = DirectInputNative.SetCooperativeLevel(
				devicePointer,
				windowHandle,
				DirectInputNative.DiSclBackground | DirectInputNative.DiSclNonExclusive
			);
			if (!DirectInputNative.Succeeded(cooperativeResult))
			{
				return null;
			}

			using var objectInfos = new PooledList<DirectInputDeviceObjectInfo>();
			FillObjectInfos(devicePointer, objectInfos);
			using var axisEntries = new PooledList<AxisFormatEntry>(objectInfos.Count);
			BuildAxisFormatEntries(objectInfos, axisEntries);

			using var inputObjectDataFormats = new PooledList<DirectInputObjectDataFormat>(axisEntries.Count);
			BuildObjectFormats(axisEntries, objectInfos, inputObjectDataFormats);

			using var dataFormatScope = DataFormatScope.Create(inputObjectDataFormats);
			var dataFormat = dataFormatScope.DataFormat;

			var setFormatResult = DirectInputNative.SetDataFormat(devicePointer, in dataFormat);
			if (!DirectInputNative.Succeeded(setFormatResult))
			{
				return null;
			}

			var eventHandle = DirectInputNative.CreateEventW(0, false, false, 0);
			if (eventHandle == 0)
			{
				return null;
			}

			var setEventResult = DirectInputNative.SetEventNotification(devicePointer, eventHandle);
			if (!DirectInputNative.Succeeded(setEventResult))
			{
				DirectInputNative.CloseHandle(eventHandle);
				return null;
			}

			dataAvailable = new(false);
			dataAvailable.SafeWaitHandle = new(eventHandle, ownsHandle: true);

			using var physicalAxes = axisEntries.ConvertAll(entry => entry.Axis);
			using var axisRanges = new PooledDictionary<Axis, AxisRange>(axisEntries.Count);
			ConfigureAxisRanges(devicePointer, axisEntries, axisRanges);

			XboxTriggers? triggers = null;
			if (XboxTriggers.IsXbox(DirectInputNative.GetPath(devicePointer)) && HasPlaceForTriggers(physicalAxes))
			{
				triggers = new(XInputSlots.Shared, info.InstanceGuid, StopwatchTimeSource.Instance);
				foreach (var trigger in (ReadOnlySpan<Axis>)[XboxTriggers.Left, XboxTriggers.Right])
				{
					physicalAxes.Add(trigger);
					axisRanges[trigger] = new(0, XboxTriggers.Full);
				}
			}

			var capsResult = DirectInputNative.GetCapabilities(devicePointer, out var caps);
			if (!DirectInputNative.Succeeded(capsResult))
			{
				return null;
			}

			var acquireResult = DirectInputNative.Acquire(devicePointer);
			if (!DirectInputNative.Succeeded(acquireResult))
			{
				return null;
			}

			success = true;
			return new(
				info.DeviceId,
				info,
				caps,
				devicePointer,
				[
					..physicalAxes
				],
				axisRanges.ToFrozenDictionary(),
				Hats(objectInfos).Count(),
				Buttons(objectInfos),
				dataAvailable,
				triggers
			);
		}
		finally
		{
			if (!success)
			{
				DirectInputNative.SetEventNotification(devicePointer, 0);
				dataAvailable?.Dispose();
				DirectInputNative.Unacquire(devicePointer);
				DirectInputNative.Release(devicePointer);
			}
		}
	}

	internal static bool HasPlaceForTriggers(IReadOnlyCollection<Axis> axes) => !axes.Contains(XboxTriggers.Left) && !axes.Contains(XboxTriggers.Right);

	private static void FillObjectInfos(nint devicePointer, ICollection<DirectInputDeviceObjectInfo> objectInfos)
	{
		var handle = GCHandle.Alloc(objectInfos);

		try
		{
			var enumResult =
				DirectInputNative.EnumObjects(devicePointer, &EnumObjectsCallback, GCHandle.ToIntPtr(handle), 0);
			if (!DirectInputNative.Succeeded(enumResult))
			{
				throw new InvalidOperationException(
					$"DirectInput object enumeration failed with HRESULT 0x{enumResult:X8}."
				);
			}
		}
		finally
		{
			handle.Free();
		}
	}

	private static void BuildAxisFormatEntries(
		IReadOnlyList<DirectInputDeviceObjectInfo> objects,
		ICollection<AxisFormatEntry> axisEntries)
	{
		var sliderIndex = 0;

		foreach (var deviceObjectInfo in objects.Where(IsAxisObject).OrderBy(GetAxisSortKey))
		{
			var axis = Axis.GetDirectInputAxis(deviceObjectInfo.TypeGuid, ref sliderIndex);
			if (axis is null)
			{
				continue;
			}

			axisEntries.Add(
				new(
					axis.Value,
					DirectInputNative.GetAxisOffset(axis.Value),
					deviceObjectInfo.Type
				)
			);
		}
	}

	private static void BuildObjectFormats(
		IReadOnlyList<AxisFormatEntry> axisEntries,
		IReadOnlyList<DirectInputDeviceObjectInfo> objects,
		ICollection<DirectInputObjectDataFormat> objectFormats)
	{
		foreach (var axisEntry in axisEntries)
		{
			objectFormats.Add(
				new()
				{
					GuidPointer = 0,
					Offset = axisEntry.Offset,
					Type = axisEntry.Type,
					Flags = 0,
				}
			);
		}

		// One after the other, whatever numbers the device gives them: hat 1 is the first one it has.
		foreach (var (index, pov) in Hats(objects).Index())
		{
			objectFormats.Add(
				new()
				{
					GuidPointer = 0,
					Offset = DirectInputNative.GetPovOffset(index),
					Type = pov.Type,
					Flags = 0,
				}
			);
		}

		foreach (var button in ButtonObjects(objects))
		{
			var index = DirectInputNative.GetInstance(button.Type);
			objectFormats.Add(
				new()
				{
					GuidPointer = 0,
					Offset = DirectInputNative.GetButtonOffset(index),
					Type = button.Type,
					Flags = 0,
				}
			);
		}
	}

	private static void ConfigureAxisRanges(
		nint devicePointer,
		IReadOnlyList<AxisFormatEntry> axisEntries,
		IDictionary<Axis, AxisRange> axisRanges)
	{
		foreach (var axisEntry in axisEntries)
		{
			DirectInputNative.SetRangeProperty(devicePointer, axisEntry.Offset, AxisRangeMin, AxisRangeMax);

			if (DirectInputNative.Succeeded(
				    DirectInputNative.GetRangeProperty(devicePointer, axisEntry.Offset, out var range)
			    ))
			{
				axisRanges[axisEntry.Axis] = new(range.Min, range.Max);
			}
			else
			{
				axisRanges[axisEntry.Axis] = new(AxisRangeMin, AxisRangeMax);
			}
		}
	}

	private static IEnumerable<DirectInputDeviceObjectInfo> Hats(IEnumerable<DirectInputDeviceObjectInfo> objects) =>
		objects.Where(static objectInfo => objectInfo.TypeGuid == DirectInputNative.GuidPov)
			.OrderBy(static objectInfo => DirectInputNative.GetInstance(objectInfo.Type))
			.Take(HatStates.MaxHats);

	private static IEnumerable<DirectInputDeviceObjectInfo> ButtonObjects(IEnumerable<DirectInputDeviceObjectInfo> objects) =>
		objects.Where(static objectInfo => objectInfo.TypeGuid == DirectInputNative.GuidButton)
			.OrderBy(static objectInfo => DirectInputNative.GetInstance(objectInfo.Type))
			.Take(128);

	/// <summary>The numbers of the buttons that the state has a place for: the lowest bit is button 1.</summary>
	private static UInt128 Buttons(IEnumerable<DirectInputDeviceObjectInfo> objects) =>
		ButtonObjects(objects)
			.Select(static button => DirectInputNative.GetInstance(button.Type))
			.Where(static index => index < 128)
			.Aggregate(UInt128.Zero, static (buttons, index) => buttons | UInt128.One << index);

	private static bool IsAxisObject(DirectInputDeviceObjectInfo objectInfo)
	{
		return objectInfo.TypeGuid == DirectInputNative.GuidXAxis ||
		       objectInfo.TypeGuid == DirectInputNative.GuidYAxis ||
		       objectInfo.TypeGuid == DirectInputNative.GuidZAxis ||
		       objectInfo.TypeGuid == DirectInputNative.GuidRxAxis ||
		       objectInfo.TypeGuid == DirectInputNative.GuidRyAxis ||
		       objectInfo.TypeGuid == DirectInputNative.GuidRzAxis ||
		       objectInfo.TypeGuid == DirectInputNative.GuidSlider;
	}

	private static int GetAxisSortKey(DirectInputDeviceObjectInfo objectInfo)
	{
		return objectInfo.TypeGuid switch
		{
			var guid when guid == DirectInputNative.GuidXAxis => 0,
			var guid when guid == DirectInputNative.GuidYAxis => 1,
			var guid when guid == DirectInputNative.GuidZAxis => 2,
			var guid when guid == DirectInputNative.GuidRxAxis => 3,
			var guid when guid == DirectInputNative.GuidRyAxis => 4,
			var guid when guid == DirectInputNative.GuidRzAxis => 5,
			var guid when guid == DirectInputNative.GuidSlider => 6 + DirectInputNative.GetInstance(objectInfo.Type),
			_ => int.MaxValue,
		};
	}

	private double Normalize(
		Axis axis,
		int rawValue,
		AxisRange range,
		AxisBinding binding,
		out AxisDecoderKind decoderKind)
	{
		var normalized = NormalizeBase(axis, rawValue, range, binding.Mode, out decoderKind);

		return AxisArithmetic.Read(normalized, binding);
	}

	private double NormalizeBase(
		Axis axis,
		int rawValue,
		AxisRange range,
		AxisMode mode,
		out AxisDecoderKind decoderKind)
	{
		if (range.Max <= range.Min)
		{
			decoderKind = AxisDecoderKind.Unknown;
			return 0.0;
		}

		if (mode == AxisMode.Unsigned)
		{
			decoderKind = AxisDecoderKind.Unsigned;
			if (range is { Min: < 0, Max: > 0 })
			{
				// Some non-centering controls still report raw values in 0..65535 even after we set
				// the DirectInput range to a centered signed interval. In unsigned mode we want the
				// full physical travel, so reinterpret that centered range as 0..fullScale.
				return NormalizeUnsigned(rawValue, 0, GetUnsignedCenteredMax(range));
			}

			return NormalizeUnsigned(rawValue, range.Min, range.Max);
		}

		if (range is { Min: < 0, Max: > 0 })
		{
			decoderKind = GetOrDetectSignedDecoder(axis, rawValue, range);
			return decoderKind switch
			{
				AxisDecoderKind.NativeSigned => NormalizeSignedFromNativeRange(rawValue, range),
				AxisDecoderKind.UnsignedCentered => NormalizeSignedFromUnsignedCenteredRange(rawValue, range),
				_ => NormalizeSignedFromUnsignedCenteredRange(rawValue, range),
			};
		}

		decoderKind = AxisDecoderKind.NativeSigned;
		return NormalizeSignedFromNativeRange(rawValue, range);
	}

	private static double NormalizeUnsigned(int rawValue, int min, int max)
	{
		if (max <= min)
		{
			return 0.0;
		}

		var normalized = (rawValue - min) / (double)(max - min);
		return Math.Clamp(normalized, 0.0, 1.0);
	}

	private AxisDecoderKind GetOrDetectSignedDecoder(Axis axis, int rawValue, AxisRange range)
	{
		if (_AxisDecoderKinds.TryGetValue(axis, out var existing) &&
		    existing is AxisDecoderKind.NativeSigned or AxisDecoderKind.UnsignedCentered)
		{
			if (existing == AxisDecoderKind.UnsignedCentered && rawValue < 0)
			{
				_AxisDecoderKinds[axis] = AxisDecoderKind.NativeSigned;
				return AxisDecoderKind.NativeSigned;
			}

			if (existing == AxisDecoderKind.NativeSigned && rawValue > range.Max)
			{
				_AxisDecoderKinds[axis] = AxisDecoderKind.UnsignedCentered;
				return AxisDecoderKind.UnsignedCentered;
			}

			return existing;
		}

		var detected = DetectSignedDecoder(rawValue, range);
		if (detected is AxisDecoderKind.NativeSigned or AxisDecoderKind.UnsignedCentered)
		{
			_AxisDecoderKinds[axis] = detected;
		}

		return detected;
	}

	private static AxisDecoderKind DetectSignedDecoder(int rawValue, AxisRange range)
	{
		if (rawValue < 0)
		{
			return AxisDecoderKind.NativeSigned;
		}

		if (rawValue > range.Max)
		{
			return AxisDecoderKind.UnsignedCentered;
		}

		if (rawValue == 0)
		{
			// rawValue == 0 is ambiguous: it is the center of a native-signed axis AND the minimum
			// of an unsigned-centered axis (e.g. a non-auto-centering slider at its rest position).
			// Return Unknown so NormalizeBase falls through to UnsignedCentered, which correctly
			// maps 0 to -1.0. A native-signed axis will cache NativeSigned on the first non-zero read.
			return AxisDecoderKind.Unknown;
		}

		var unsignedCenteredMidpoint = GetUnsignedCenteredMax(range) / 2.0;
		var nativeDistanceFromCenter = rawValue;
		var unsignedCenteredDistanceFromCenter = Math.Abs(rawValue - unsignedCenteredMidpoint);

		if (unsignedCenteredDistanceFromCenter < nativeDistanceFromCenter)
		{
			return AxisDecoderKind.UnsignedCentered;
		}

		if (nativeDistanceFromCenter < unsignedCenteredDistanceFromCenter)
		{
			return AxisDecoderKind.NativeSigned;
		}

		return AxisDecoderKind.Unknown;
	}

	private static double NormalizeSignedFromNativeRange(int rawValue, AxisRange range)
	{
		return NormalizeUnsigned(rawValue, range.Min, range.Max) * 2.0 - 1.0;
	}

	private static double NormalizeSignedFromUnsignedCenteredRange(int rawValue, AxisRange range)
	{
		return NormalizeUnsigned(rawValue, 0, GetUnsignedCenteredMax(range)) * 2.0 - 1.0;
	}

	private static int GetUnsignedCenteredMax(AxisRange range)
	{
		return checked(Math.Max(Math.Abs(range.Min), Math.Abs(range.Max)) * 2 + 1);
	}


	[UnmanagedCallersOnly(
		CallConvs =
		[
			typeof(CallConvStdcall)
		]
	)]
	private static int EnumObjectsCallback(DirectInputDeviceObjectInstanceNative* instance, nint referenceData)
	{
		var objects = (PooledList<DirectInputDeviceObjectInfo>)GCHandle.FromIntPtr(referenceData).Target!;
		objects.Add(DirectInputDeviceObjectInfo.FromNative(instance));
		return DirectInputNative.DiEnumContinue;
	}

	private sealed class DataFormatScope : IDisposable
	{
		private readonly nint _ObjectBuffer;

		private DataFormatScope(nint objectBuffer, DirectInputDataFormat dataFormat)
		{
			_ObjectBuffer = objectBuffer;
			DataFormat = dataFormat;
		}

		public DirectInputDataFormat DataFormat { get; }

		public void Dispose()
		{
			Marshal.FreeHGlobal(_ObjectBuffer);
		}

		public static DataFormatScope Create(IReadOnlyList<DirectInputObjectDataFormat> objectFormats)
		{
			var objectSize = Marshal.SizeOf<DirectInputObjectDataFormat>();
			var buffer = Marshal.AllocHGlobal(objectFormats.Count * objectSize);

			for (var index = 0; index < objectFormats.Count; index++)
			{
				var target = buffer + index * objectSize;
				Marshal.StructureToPtr(objectFormats[index], target, false);
			}

			var dataFormat = new DirectInputDataFormat
			{
				Size = (uint)Marshal.SizeOf<DirectInputDataFormat>(),
				ObjectSize = (uint)objectSize,
				Flags = DirectInputNative.DiDfAbsAxis,
				DataSize = DirectInputNative.GetStateSize(),
				ObjectCount = (uint)objectFormats.Count,
				ObjectDataFormats = buffer,
			};

			return new(buffer, dataFormat);
		}
	}

	public static DirectInputJoystickDevice ResolveDevice(string selector)
	{
		using var devices = Factory.EnumerateConnectedInputDevices();
		DirectInputJoystickDevice? selected = null;
		try
		{
			if (int.TryParse(selector, out var deviceId))
			{
				selected = devices.FirstOrDefault(device => device.DeviceId == deviceId);
				if (selected is not null)
				{
					return selected;
				}
			}

			var exactMatches = devices
				.Where(device => string.Equals(device.Name, selector, StringComparison.OrdinalIgnoreCase))
				.ToArray();

			if (exactMatches.Length == 1)
			{
				selected = exactMatches[0];
				return selected;
			}

			if (exactMatches.Length > 1)
			{
				throw new InvalidOperationException(
					$"Multiple joystick devices match '{selector}'. Use the numeric id from the list command."
				);
			}

			var partialMatches = devices
				.Where(device => device.Name.Contains(selector, StringComparison.OrdinalIgnoreCase))
				.ToArray();

			if (partialMatches.Length == 1)
			{
				selected = partialMatches[0];
				return selected;
			}

			if (partialMatches.Length > 1)
			{
				throw new InvalidOperationException(
					$"Multiple joystick devices partially match '{selector}'. Use the full name or numeric id from the list command."
				);
			}

			throw new InvalidOperationException($"No DirectInput device matched '{selector}'.");
		}
		catch
		{
			DisposeAll(devices);
			throw;
		}
		finally
		{
			DisposeAll(devices, except: selected);
		}
	}

	internal static void DisposeAll(
		PooledList<DirectInputJoystickDevice> devices,
		DirectInputJoystickDevice? except = null)
	{
		foreach (var device in devices)
		{
			if (!ReferenceEquals(device, except))
			{
				device.Dispose();
			}
		}
	}
}