namespace SharpSticks.InputAbstractions;

/// HID identities of the virtual output devices SharpSticks feeds. Their input-side
/// mirrors (vJoy's DirectInput entry on Windows, the uinput evdev node on Linux)
/// enumerate like any other input device; readers that must not interfere with the
/// feeder side — e.g. the standalone overlay server, which would otherwise block the
/// routing engine from acquiring vJoy — use this to recognize and skip them.
public static class VirtualOutputProducts
{
	/// vJoy's fixed HID identity; every vJoy device slot shares it.
	public const ushort VJoyVendorId = 0x1234;

	public const ushort VJoyProductId = 0xBEAD;

	/// SharpSticks' uinput devices are stamped with this vendor and a product of
	/// <see cref="UinputProductBase"/> | deviceId (low byte carries the id).
	public const ushort UinputVendorId = 0xFEED;

	public const ushort UinputProductBase = 0xC000;

	public static Guid VJoyProductGuid { get; } = ProductGuidEncoder.Encode(VJoyVendorId, VJoyProductId);

	/// <summary>
	/// Which output device an input is the mirror of. Not found if that isn't certain: with vJoy, all of them look
	/// the same as an input, so there may only be one.
	/// </summary>
	/// <param name="productGuid">The input's identity.</param>
	/// <param name="outputs">The ids of all output devices of a setup.</param>
	/// <param name="output">The id of the output device.</param>
	internal static bool TryGetOutput(Guid productGuid, ImmutableArray<uint> outputs, out uint output)
	{
		output = 0;
		if (!ProductGuidEncoder.TryDecode(productGuid, out var vendor, out var product))
		{
			return false;
		}

		if ((vendor, product) == (VJoyVendorId, VJoyProductId) && outputs is [var single])
		{
			output = single;
			return true;
		}

		output = (uint)(product & 0xFF);
		return vendor == UinputVendorId && (product & 0xFF00) == UinputProductBase && outputs.Contains(output);
	}

	/// <summary>
	/// Whether an input can be the mirror of one of these output devices. With vJoy it can be as soon as there is one,
	/// because all of them look the same as an input.
	/// </summary>
	/// <param name="productGuid">The input's identity.</param>
	/// <param name="outputs">The ids of all output devices of a setup.</param>
	public static bool CanMirror(Guid productGuid, IEnumerable<uint> outputs) =>
		ProductGuidEncoder.TryDecode(productGuid, out var vendor, out var product)
		&& ((vendor, product) == (VJoyVendorId, VJoyProductId) ? outputs.Any()
			: vendor == UinputVendorId && (product & 0xFF00) == UinputProductBase && outputs.Contains((uint)(product & 0xFF)));

	public static bool IsVirtualOutput(Guid productGuid) =>
		ProductGuidEncoder.TryDecode(productGuid, out var vendor, out var product)
		&& ((vendor, product) == (VJoyVendorId, VJoyProductId)
		    || (vendor == UinputVendorId && (product & 0xFF00) == UinputProductBase));
}
