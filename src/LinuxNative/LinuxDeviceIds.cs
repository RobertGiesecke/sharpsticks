using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SharpSticks.LinuxNative;

/// <summary>What an input device says about itself, as far as it tells one unit from another of its kind.</summary>
public readonly record struct LinuxDeviceFacts
{
	/// <summary>Bus, vendor, product and version (<c>EVIOCGID</c>).</summary>
	public required LinuxInputId Id { get; init; }

	/// <summary>The serial number (<c>EVIOCGUNIQ</c>). Most joysticks have none.</summary>
	public string? Serial { get; init; }

	/// <summary>
	/// Where it is plugged in (<c>EVIOCGPHYS</c>), such as <c>usb-0000:00:14.0-2/input0</c>. The same after a reboot
	/// and after pulling it out and putting it back, another one in another socket.
	/// </summary>
	public string? Port { get; init; }

	/// <summary>The event file, such as <c>/dev/input/event7</c>. Its number can change with every boot and every plug.</summary>
	public required string EventPath { get; init; }
}

/// <summary>
/// The instance ids of Linux input devices. An id is made from what stays the same: the serial number if the device has
/// one, else the port, and the event file only if it has neither.
/// </summary>
public static class LinuxDeviceIds
{
	/// <summary>An id for each of the connected devices, in their order.</summary>
	/// <remarks>
	/// Some makers give every unit the same serial number. Two connected devices that would get the same id both get
	/// the port into theirs. If that is the same too, as for two event files of one device, their order decides.
	/// </remarks>
	public static Guid[] For(ReadOnlySpan<LinuxDeviceFacts> devices)
	{
		var keys = new string[devices.Length];
		for (var index = 0; index < devices.Length; index++)
		{
			ref readonly var device = ref devices[index];
			keys[index] = Kind(device.Id) + (device.Serial is { Length: > 0 } serial ? "serial:" + serial
				: device.Port is { Length: > 0 } port ? "port:" + port
				: "event:" + device.EventPath);
		}

		for (var index = 0; index < devices.Length; index++)
		{
			if (IsTwice(keys, index) && devices[index] is { Serial.Length: > 0, Port: { Length: > 0 } port })
			{
				var shared = keys[index];
				for (var other = index; other < devices.Length; other++)
				{
					if (keys[other] == shared)
					{
						keys[other] += "@" + (devices[other].Port is { Length: > 0 } otherPort ? otherPort : string.Empty);
					}
				}
			}
		}

		for (var index = 0; index < devices.Length; index++)
		{
			if (!IsTwice(keys, index))
			{
				continue;
			}

			var shared = keys[index];
			var same = new List<int>();
			for (var other = index; other < devices.Length; other++)
			{
				if (keys[other] == shared)
				{
					same.Add(other);
				}
			}

			// Not the event number itself, which changes: the first of them stays the first.
			var paths = new string[devices.Length];
			for (var other = 0; other < devices.Length; other++)
			{
				paths[other] = devices[other].EventPath;
			}

			same.Sort((one, two) => EventNumber(paths[one]) != EventNumber(paths[two])
				? EventNumber(paths[one]).CompareTo(EventNumber(paths[two]))
				: string.CompareOrdinal(paths[one], paths[two]));
			for (var place = 0; place < same.Count; place++)
			{
				keys[same[place]] = string.Create(CultureInfo.InvariantCulture, $"{shared}#{place + 1}");
			}
		}

		var ids = new Guid[devices.Length];
		for (var index = 0; index < ids.Length; index++)
		{
			ids[index] = Hash(keys[index]);
		}

		return ids;
	}

	/// <summary>
	/// The id that this library gave a device before it had <see cref="For"/>. It had the event file in it, always, so
	/// it was another one whenever the number of the file changed. Profiles saved back then have it, and a device is
	/// still found by it as well as it was then.
	/// </summary>
	public static Guid Former(in LinuxDeviceFacts device) => Hash(string.Create(CultureInfo.InvariantCulture,
		$"{device.Id.BusType:x4}:{device.Id.Vendor:x4}:{device.Id.Product:x4}:{device.Id.Version:x4}:{device.Serial}:{device.EventPath}"));

	// Without the version: an update of the firmware doesn't make another device of it.
	private static string Kind(LinuxInputId id) =>
		string.Create(CultureInfo.InvariantCulture, $"{id.BusType:x4}:{id.Vendor:x4}:{id.Product:x4}|");

	private static bool IsTwice(string[] keys, int index) => Array.IndexOf(keys, keys[index]) != Array.LastIndexOf(keys, keys[index]);

	private static int EventNumber(string path)
	{
		var start = path.Length;
		while (start > 0 && char.IsAsciiDigit(path[start - 1]))
		{
			start--;
		}

		return int.TryParse(path.AsSpan(start), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : int.MaxValue;
	}

	// Not for secrecy: sixteen bytes that are the same for the same text, as a Guid wants them.
	private static Guid Hash(string text)
	{
		Span<byte> hash = stackalloc byte[16];
		MD5.HashData(Encoding.UTF8.GetBytes(text), hash);
		return new(hash);
	}
}
