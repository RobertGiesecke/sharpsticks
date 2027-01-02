using System.Buffers.Binary;
using System.IO.Compression;

namespace SharpSticks.App;

/// <summary>A picture as pixels.</summary>
/// <param name="Size">Its width and height.</param>
/// <param name="Rgba">Four bytes for each pixel, line by line from the top.</param>
internal readonly record struct IconImage(int Size, byte[] Rgba);

/// <summary>Reads the pictures in our own icon file. A tray on Linux wants pixels, and Windows is the only one that reads them from the file itself.</summary>
internal static class IconImages
{
	private const int HeaderLength = 6;
	private const int EntryLength = 16;
	private const int BytesPerPixel = 4;

	/// <summary>The icon of this program, the smallest first.</summary>
	/// <param name="largest">Leaves out what is larger than that.</param>
	public static ImmutableArray<IconImage> OfThisProgram(int largest)
	{
		using var stream = typeof(IconImages).Assembly.GetManifestResourceStream("sharpsticks.ico");
		if (stream is null)
		{
			return [];
		}

		var file = new byte[stream.Length];
		stream.ReadExactly(file);
		return Read(file, largest);
	}

	/// <param name="icon">An icon file whose pictures are PNGs with 32 bits for each pixel, as ours are.</param>
	/// <param name="largest">As above.</param>
	public static ImmutableArray<IconImage> Read(ReadOnlySpan<byte> icon, int largest)
	{
		var images = ImmutableArray.CreateBuilder<IconImage>();
		var count = BinaryPrimitives.ReadUInt16LittleEndian(icon[4..]);
		for (var index = 0; index < count; index++)
		{
			var entry = icon.Slice(HeaderLength + index * EntryLength, EntryLength);
			// 0 stands for 256.
			if (entry[0] is > 0 and var size && size <= largest)
			{
				var length = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
				var offset = BinaryPrimitives.ReadInt32LittleEndian(entry[12..]);
				images.Add(new(size, Pixels(icon.Slice(offset, length), size)));
			}
		}

		return images.ToImmutable();
	}

	private static byte[] Pixels(ReadOnlySpan<byte> png, int size)
	{
		using var packed = new MemoryStream();
		// The signature is 8 bytes. Each part has its length, its name, the data, and a checksum.
		for (var rest = png[8..]; rest.Length >= 12;)
		{
			var length = BinaryPrimitives.ReadInt32BigEndian(rest);
			var name = rest.Slice(4, 4);
			var data = rest.Slice(8, length);
			if (name.SequenceEqual("IHDR"u8) && data[8..13] is not [8, 6, 0, 0, 0])
			{
				throw new InvalidDataException("Only PNGs with 8 bits for each of red, green, blue and alpha, and not interlaced.");
			}

			if (name.SequenceEqual("IDAT"u8))
			{
				packed.Write(data);
			}

			rest = rest[(length + 12)..];
		}

		packed.Position = 0;
		using var unpacked = new ZLibStream(packed, CompressionMode.Decompress);
		var width = size * BytesPerPixel;
		var pixels = new byte[width * size];
		for (var y = 0; y < size; y++)
		{
			var filter = unpacked.ReadByte();
			var line = pixels.AsSpan(y * width, width);
			unpacked.ReadExactly(line);
			for (var x = 0; x < width; x++)
			{
				var left = x < BytesPerPixel ? 0 : line[x - BytesPerPixel];
				var above = y == 0 ? 0 : pixels[(y - 1) * width + x];
				var corner = x < BytesPerPixel || y == 0 ? 0 : pixels[(y - 1) * width + x - BytesPerPixel];
				line[x] += (byte)(filter switch
				{
					1 => left,
					2 => above,
					3 => (left + above) / 2,
					4 => Nearest(left, above, corner),
					_ => 0,
				});
			}
		}

		return pixels;
	}

	/// <summary>The one of the three that is closest to <c>left + above - corner</c> ("Paeth" in the PNG specification).</summary>
	private static int Nearest(int left, int above, int corner)
	{
		var (toLeft, toAbove, toCorner) = (Math.Abs(above - corner), Math.Abs(left - corner), Math.Abs(left + above - 2 * corner));
		return toLeft <= toAbove && toLeft <= toCorner ? left : toAbove <= toCorner ? above : corner;
	}
}
