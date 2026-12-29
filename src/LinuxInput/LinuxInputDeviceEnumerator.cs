using System.Globalization;
using System.IO;

namespace SharpSticks.LinuxInput;

/// Scans <c>/dev/input/event*</c>, opens each device read-only, queries its capability
/// bitmasks via ioctl, and keeps only the ones that look like joysticks or gamepads.
internal static class LinuxInputDeviceEnumerator
{
	private const string InputDir = "/dev/input";

	public static ImmutableArray<LinuxInputDeviceInfo> EnumerateConnectedDeviceInfos()
	{
		if (!Directory.Exists(InputDir))
		{
			return [];
		}

		var builder = ImmutableArray.CreateBuilder<LinuxInputDeviceInfo>();
		var deviceIdCounter = 0;
		foreach (var path in Directory.EnumerateFiles(InputDir, "event*"))
		{
			if (TryProbeDevice(path, deviceIdCounter, out var info))
			{
				builder.Add(info);
				deviceIdCounter++;
			}
		}

		// The ids of the devices depend on each other: two with the same serial number are told apart by their ports.
		var facts = new LinuxDeviceFacts[builder.Count];
		for (var index = 0; index < facts.Length; index++)
		{
			facts[index] = builder[index].Facts;
		}

		var instanceGuids = LinuxDeviceIds.For(facts);
		for (var index = 0; index < facts.Length; index++)
		{
			builder[index] = builder[index] with { InstanceGuid = instanceGuids[index], FormerInstanceGuid = LinuxDeviceIds.Former(facts[index]) };
		}

		// Probe order follows the event node numbering, which changes between boots. A compiled
		// profile addresses its devices by the ids it was built against, so hand those ids to
		// the devices they were declared for (see DeclaredInputDevices).
		var identities = new InputDeviceIdentity[builder.Count];
		for (var index = 0; index < identities.Length; index++)
		{
			identities[index] = new()
			{
				ProductName = builder[index].ProductName,
				ProductGuid = builder[index].ProductGuid,
				InstanceGuid = builder[index].InstanceGuid,
				FormerInstanceGuid = builder[index].FormerInstanceGuid,
			};
		}

		var deviceIds = DeclaredInputDevices.AssignDeviceIds(identities);
		for (var index = 0; index < deviceIds.Length; index++)
		{
			builder[index] = builder[index] with { DeviceId = deviceIds[index] };
		}

		return builder.ToImmutable();
	}

	internal static bool TryProbeDevice(string path, int deviceId, out LinuxInputDeviceInfo info)
	{
		info = default;
		var fd = LinuxLibc.Open(path,
			OpenFlags.ReadOnly | OpenFlags.NonBlock | OpenFlags.CloseOnExec);
		if (fd < 0)
		{
			return false;
		}

		try
		{
			Span<byte> keyBits = stackalloc byte[(LinuxEventCodes.BtnTriggerHappyEnd / 8) + 1];
			if (!TryGetBits(fd, EvType.Key, keyBits))
			{
				return false;
			}

			if (!HasJoystickOrGamepadButton(keyBits))
			{
				return false;
			}

			Span<byte> absBits = stackalloc byte[(LinuxEventCodes.AbsMax / 8) + 1];
			TryGetBits(fd, EvType.Abs, absBits);

			var name = ReadStringIoctl(fd, EvdevIoctls.EviocgName(256));
			var uniq = ReadStringIoctl(fd, EvdevIoctls.EviocgUniq(256));
			var port = ReadStringIoctl(fd, EvdevIoctls.EviocgPhys(256));

			var inputId = default(LinuxInputId);
			LinuxLibc.IoctlInputId(fd, EvdevIoctls.EviocgId, ref inputId);

			var axes = ImmutableArray.CreateBuilder<Axis>(8);
			AddAxisIfPresent(absBits, LinuxEventCodes.AbsX, Axis.X, axes);
			AddAxisIfPresent(absBits, LinuxEventCodes.AbsY, Axis.Y, axes);
			AddAxisIfPresent(absBits, LinuxEventCodes.AbsZ, Axis.Z, axes);
			AddAxisIfPresent(absBits, LinuxEventCodes.AbsRx, Axis.Rx, axes);
			AddAxisIfPresent(absBits, LinuxEventCodes.AbsRy, Axis.Ry, axes);
			AddAxisIfPresent(absBits, LinuxEventCodes.AbsRz, Axis.Rz, axes);
			AddAxisIfPresent(absBits, LinuxEventCodes.AbsThrottle, Axis.Slider1, axes);
			AddAxisIfPresent(absBits, LinuxEventCodes.AbsRudder, Axis.Slider2, axes);

			var buttonCodes = ImmutableArray.CreateBuilder<ushort>(32);
			AddPresentButtons(keyBits, LinuxEventCodes.BtnJoystick, LinuxEventCodes.BtnDigi, buttonCodes);
			AddPresentButtons(keyBits, LinuxEventCodes.BtnTriggerHappy, LinuxEventCodes.BtnTriggerHappyEnd, buttonCodes);

			info = new(
				deviceId,
				path,
				string.IsNullOrEmpty(name) ? Path.GetFileName(path) : name,
				string.IsNullOrEmpty(uniq) ? Path.GetFileName(path) : uniq,
				// Made once all devices are known, see EnumerateConnectedDeviceInfos.
				Guid.Empty,
				ProductGuidEncoder.Encode(inputId.Vendor, inputId.Product),
				axes.ToImmutable(),
				buttonCodes.ToImmutable())
			{
				Hats = CountHats(absBits),
				Facts = new() { Id = inputId, Serial = uniq, Port = port, EventPath = path },
			};
			return true;
		}
		finally
		{
			LinuxLibc.Close(fd);
		}
	}

	private static bool TryGetBits(int fd, EvType evType, Span<byte> bits)
	{
		bits.Clear();
		var result = LinuxLibc.IoctlBuffer(fd,
			EvdevIoctls.EviocgBit(evType.ToNative(), (uint)bits.Length),
			ref MemoryMarshal.GetReference(bits));
		return result >= 0;
	}

	// Codes are appended in numeric order, so button index (position in ButtonCodes) stays stable
	// and matches the runtime state decoder, which builds its code→index map from the same list.
	private static void AddPresentButtons(
		ReadOnlySpan<byte> keyBits,
		ushort startInclusive,
		ushort endExclusive,
		ImmutableArray<ushort>.Builder buttonCodes)
	{
		for (var code = startInclusive; code < endExclusive; code++)
		{
			if (TestBit(keyBits, code))
			{
				buttonCodes.Add(code);
			}
		}
	}

	private static bool HasJoystickOrGamepadButton(ReadOnlySpan<byte> keyBits)
	{
		for (ushort code = LinuxEventCodes.BtnJoystick; code < LinuxEventCodes.BtnDigi; code++)
		{
			if (TestBit(keyBits, code))
			{
				return true;
			}
		}

		return false;
	}

	private static bool TestBit(ReadOnlySpan<byte> bits, int bit)
	{
		var byteIndex = bit >> 3;
		if (byteIndex >= bits.Length)
		{
			return false;
		}

		return (bits[byteIndex] & (1 << (bit & 7))) != 0;
	}

	private static void AddAxisIfPresent(
		ReadOnlySpan<byte> absBits,
		ushort linuxCode,
		Axis axis,
		ImmutableArray<Axis>.Builder target)
	{
		if (TestBit(absBits, linuxCode))
		{
			target.Add(axis);
		}
	}

	/// <summary>A hat is there when both of its axes are. Counted from the first one, up to the first that is missing.</summary>
	internal static int CountHats(ReadOnlySpan<byte> absBits)
	{
		var hats = 0;
		while (hats < HatStates.MaxHats
		       && TestBit(absBits, (ushort)(LinuxEventCodes.AbsHat0X + hats * 2))
		       && TestBit(absBits, (ushort)(LinuxEventCodes.AbsHat0X + hats * 2 + 1)))
		{
			hats++;
		}

		return hats;
	}

	private static string ReadStringIoctl(int fd, uint request)
	{
		Span<byte> buffer = stackalloc byte[256];
		var result = LinuxLibc.IoctlBuffer(fd, request, ref MemoryMarshal.GetReference(buffer));
		if (result <= 0)
		{
			return string.Empty;
		}

		var length = Math.Min(result, buffer.Length);
		var nul = buffer[..length].IndexOf((byte)0);
		if (nul >= 0)
		{
			length = nul;
		}

		return System.Text.Encoding.UTF8.GetString(buffer[..length]);
	}
}
