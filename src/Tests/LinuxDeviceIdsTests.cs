using System.Security.Cryptography;
using System.Text;
using SharpSticks.LinuxNative;

namespace SharpSticks.Tests;

/// <summary>
/// The instance id of a Linux input device, from what the kernel says about it. The texts are made up after what
/// <c>/sys/class/input/event*/device/{uniq,phys}</c> have for USB sticks; no device is opened.
/// </summary>
public sealed class LinuxDeviceIdsTests
{
	private const string PortTwo = "usb-0000:00:14.0-2/input0";
	private const string PortFive = "usb-0000:00:14.0-5.1/input0";

	private static LinuxDeviceFacts Stick(int eventNumber, string? serial = null, string? port = null, ushort product = 0x40cb, ushort version = 0x0111) => new()
	{
		Id = new() { BusType = 3, Vendor = 0x3344, Product = product, Version = version },
		Serial = serial,
		Port = port,
		EventPath = $"/dev/input/event{eventNumber}",
	};

	private static Guid One(LinuxDeviceFacts device) => Assert.Single(LinuxDeviceIds.For([device]));

	[Fact]
	public void A_serial_number_is_the_id_wherever_the_device_is_plugged_in()
	{
		var id = One(Stick(7, "FF00A1", PortTwo));

		Assert.Equal(id, One(Stick(19, "FF00A1", PortTwo)));
		Assert.Equal(id, One(Stick(7, "FF00A1", PortFive)));
		Assert.Equal(id, One(Stick(7, "FF00A1")));
		Assert.NotEqual(id, One(Stick(7, "FF00A2", PortTwo)));
	}

	[Fact]
	public void Without_a_serial_number_the_port_is_the_id_and_the_event_file_is_no_part_of_it()
	{
		var id = One(Stick(7, port: PortTwo));

		// After a reboot, or pulled out and put back: another event file.
		Assert.Equal(id, One(Stick(23, port: PortTwo)));
		Assert.Equal(id, One(Stick(7, serial: "", port: PortTwo)));
		Assert.NotEqual(id, One(Stick(7, port: PortFive)));
	}

	[Fact]
	public void With_neither_the_event_file_is_all_there_is()
	{
		Assert.Equal(One(Stick(7)), One(Stick(7, serial: "", port: "")));
		Assert.NotEqual(One(Stick(7)), One(Stick(8)));
	}

	[Fact]
	public void Another_product_is_another_id_and_another_firmware_is_not()
	{
		Assert.NotEqual(One(Stick(7, port: PortTwo)), One(Stick(7, port: PortTwo, product: 0x80cb)));
		Assert.Equal(One(Stick(7, port: PortTwo)), One(Stick(7, port: PortTwo, version: 0x0200)));
		// A serial number is one of its product only.
		Assert.NotEqual(One(Stick(7, "FF00A1")), One(Stick(7, "FF00A1", product: 0x80cb)));
	}

	[Fact]
	public void Two_of_a_kind_without_serial_numbers_keep_their_ids_when_their_event_files_swap()
	{
		var before = LinuxDeviceIds.For([Stick(7, port: PortTwo), Stick(8, port: PortFive)]);
		var after = LinuxDeviceIds.For([Stick(7, port: PortFive), Stick(8, port: PortTwo)]);

		Assert.NotEqual(before[0], before[1]);
		Assert.Equal([before[1], before[0]], after);
	}

	[Fact]
	public void Two_with_the_same_serial_number_are_told_apart_by_their_ports()
	{
		var ids = LinuxDeviceIds.For([Stick(7, "0000001", PortTwo), Stick(8, "0000001", PortFive), Stick(9, "FF00A1", PortTwo)]);

		Assert.Equal(3, ids.Distinct().Count());
		// Whichever comes first.
		Assert.Equal([ids[1], ids[0]], LinuxDeviceIds.For([Stick(3, "0000001", PortFive), Stick(4, "0000001", PortTwo)]));
		// The third one has a serial number of its own, and its id is as if it were alone.
		Assert.Equal(One(Stick(9, "FF00A1", PortTwo)), ids[2]);
		// Alone, one of the two is known by the serial number only: it is another id then, and its product still finds it.
		Assert.NotEqual(ids[0], One(Stick(7, "0000001", PortTwo)));
	}

	[Fact]
	public void Two_event_files_of_one_device_are_told_apart_by_their_order()
	{
		var ids = LinuxDeviceIds.For([Stick(7, port: PortTwo), Stick(8, port: PortTwo)]);

		Assert.NotEqual(ids[0], ids[1]);
		// Both numbers are others after a reboot, and the files may be listed the other way round: event10 comes after event9.
		Assert.Equal([ids[1], ids[0]], LinuxDeviceIds.For([Stick(10, port: PortTwo), Stick(9, port: PortTwo)]));
		Assert.Equal(ids, LinuxDeviceIds.For([Stick(21, "", PortTwo), Stick(30, "", PortTwo)]));
	}

	[Fact]
	public void Same_serial_number_and_same_port_still_gives_two_ids()
	{
		var ids = LinuxDeviceIds.For([Stick(7, "0000001", PortTwo), Stick(8, "0000001", PortTwo)]);

		Assert.NotEqual(ids[0], ids[1]);
		Assert.Equal(ids, LinuxDeviceIds.For([Stick(11, "0000001", PortTwo), Stick(12, "0000001", PortTwo)]));
	}

	[Fact]
	public void No_devices_no_ids() => Assert.Empty(LinuxDeviceIds.For([]));

	[Fact]
	public void The_former_id_is_the_one_that_profiles_were_saved_with()
	{
		// As LinuxInputDeviceEnumerator.BuildStableGuid made it: bus, vendor, product, version, serial and event file.
		static Guid Old(string text) => new(MD5.HashData(Encoding.UTF8.GetBytes(text)));

		Assert.Equal(Old("0003:3344:40cb:0111::/dev/input/event7"), LinuxDeviceIds.Former(Stick(7, port: PortTwo)));
		Assert.Equal(Old("0003:3344:40cb:0111:FF00A1:/dev/input/event12"), LinuxDeviceIds.Former(Stick(12, "FF00A1", PortTwo)));
		Assert.NotEqual(LinuxDeviceIds.Former(Stick(7, port: PortTwo)), One(Stick(7, port: PortTwo)));
	}
}
