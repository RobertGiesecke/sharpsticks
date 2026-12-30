using System.Buffers.Binary;

namespace SharpSticks.App;

// What the app and its processes write to each other: frames of a header and a content. The header has a mark, so that a
// text that somebody else writes there breaks nothing. This file is compiled into both ends.

/// <summary>What the content of a frame is.</summary>
internal enum RunnerFrameKind : byte
{
	/// <summary>The JSON of a <see cref="RunnerMessage"/>.</summary>
	Status = 1,

	/// <summary>A message for every page of the editor, as JSON. See <see cref="RunnerMessage.DeviceEvent"/>.</summary>
	Event = 2,

	/// <summary>A message for the pages that show live values. It goes to them as it is.</summary>
	Live = 3,

	/// <summary>To a program with the user's code: the JSON of a <c>HostRequest</c>.</summary>
	Question = 4,

	/// <summary>From such a program: the JSON of a <c>HostMessage</c>.</summary>
	Answer = 5,

	/// <summary>In both directions: a message of a <c>PartMessageKind</c>.</summary>
	Part = 6,
}

/// <summary>The first bytes of a frame: the mark, the kind, the length of the content, and that length once more with other bits.</summary>
internal static class RunnerFrameHeader
{
	public const int Size = 12;

	/// <summary>More than any content has. The longest are the names in a large profile, and what a process hands over.</summary>
	public const int MaxContent = 16 * 1024 * 1024;

	private const uint Check = 0xA5C3_965A;

	/// <summary>The first byte is in no UTF-8 text.</summary>
	public static ReadOnlySpan<byte> Mark => [0xFF, 0x53, 0x53];

	public static void Write(Span<byte> header, RunnerFrameKind kind, int length)
	{
		Mark.CopyTo(header);
		header[3] = (byte)kind;
		BinaryPrimitives.WriteInt32LittleEndian(header[4..], length);
		BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)length ^ Check);
	}

	/// <returns>False if this is something else that looks like the mark.</returns>
	public static bool TryRead(ReadOnlySpan<byte> header, out RunnerFrameKind kind, out int length)
	{
		kind = (RunnerFrameKind)header[3];
		length = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
		return header.StartsWith(Mark) && kind is >= RunnerFrameKind.Status and <= RunnerFrameKind.Part && length is >= 0 and <= MaxContent
		       && BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) == ((uint)length ^ Check);
	}
}

/// <summary>Puts frames together in a buffer that grows to the largest one and stays. For one thread at a time.</summary>
internal sealed class RunnerFrameWriter(Stream stream)
{
	private byte[] _Buffer = new byte[4096];

	/// <summary>Writes the frame in one piece, so that nobody else's text gets into it.</summary>
	public void Write(RunnerFrameKind kind, ReadOnlySpan<byte> content)
	{
		if (content.Length > RunnerFrameHeader.MaxContent)
		{
			throw new ArgumentException($"A frame has at most {RunnerFrameHeader.MaxContent} bytes.", nameof(content));
		}

		var size = RunnerFrameHeader.Size + content.Length;
		if (size > _Buffer.Length)
		{
			_Buffer = new byte[Math.Max(size, 2 * _Buffer.Length)];
		}

		RunnerFrameHeader.Write(_Buffer, kind, content.Length);
		content.CopyTo(_Buffer.AsSpan(RunnerFrameHeader.Size));
		stream.Write(_Buffer.AsSpan(0, size));
		stream.Flush();
	}
}

/// <summary>
/// Finds the frames in what a process writes. Its buffer grows with what has arrived, not with what a header promises, and
/// stays as large as the largest frame was. For one thread.
/// </summary>
/// <remarks>
/// Text between frames is skipped. Something that looks like a frame and isn't one ends where the next header is found in
/// it, so that it costs no other frame.
/// </remarks>
internal sealed class RunnerFrameReader(Stream stream, int bufferSize = 4096)
{
	private byte[] _Buffer = new byte[Math.Max(bufferSize, RunnerFrameHeader.Size)];

	// What has arrived and isn't used up yet.
	private int _Start;
	private int _End;

	/// <summary>Gets what is between the frames, in the pieces in which it is found. Null if nobody wants it.</summary>
	public Action<ReadOnlySpan<byte>>? Skipped { get; init; }

	/// <summary>Only for tests.</summary>
	internal int BufferSize => _Buffer.Length;

	/// <summary>Waits for the next frame.</summary>
	/// <param name="content">Only valid until the next call.</param>
	/// <returns>False at the end of the process.</returns>
	public bool TryRead(out RunnerFrameKind kind, out ReadOnlySpan<byte> content)
	{
		// How much of the content was already searched for another header.
		var searched = 0;
		while (true)
		{
			var arrived = _Buffer.AsSpan(_Start, _End - _Start);
			var at = FindHeader(arrived, 0, out kind, out var length);
			if (at > 0)
			{
				Skipped?.Invoke(arrived[..at]);
				_Start += at;
				arrived = arrived[at..];
				searched = 0;
			}

			if (length >= 0)
			{
				var size = RunnerFrameHeader.Size + length;
				// Also one that only begins in it.
				var there = arrived[..Math.Min(size + RunnerFrameHeader.Size - 1, arrived.Length)];
				var other = FindHeader(there, Math.Max(searched, RunnerFrameHeader.Size), out _, out var otherLength);
				if (otherLength >= 0 && other < size)
				{
					Skipped?.Invoke(arrived[..other]);
					_Start += other;
					searched = 0;
					continue;
				}

				if (arrived.Length >= size)
				{
					content = arrived[RunnerFrameHeader.Size..size];
					// The last bytes can be the beginning of a header that hasn't arrived yet. Waiting for the rest would hold
					// up a good frame, so the next call looks at them again.
					_Start += Math.Min(other, size);
					return true;
				}

				searched = other;
			}

			if (!Receive())
			{
				Skipped?.Invoke(_Buffer.AsSpan(_Start, _End - _Start));
				_Start = _End;
				content = default;
				return false;
			}
		}
	}

	/// <summary>Looks for a header.</summary>
	/// <param name="length">What the header says, or -1 without one.</param>
	/// <returns>Where it is. Without one, where it can still begin once more has arrived.</returns>
	private static int FindHeader(ReadOnlySpan<byte> bytes, int from, out RunnerFrameKind kind, out int length)
	{
		(kind, length) = (default, -1);
		while (from < bytes.Length)
		{
			var next = bytes[from..].IndexOf(RunnerFrameHeader.Mark[0]);
			if (next < 0)
			{
				return bytes.Length;
			}

			from += next;
			if (bytes.Length - from < RunnerFrameHeader.Size)
			{
				return from;
			}

			if (RunnerFrameHeader.TryRead(bytes[from..], out kind, out length))
			{
				return from;
			}

			length = -1;
			from++;
		}

		return bytes.Length;
	}

	/// <returns>False at the end.</returns>
	private bool Receive()
	{
		if (_Start == _End)
		{
			(_Start, _End) = (0, 0);
		}
		else if (_End == _Buffer.Length)
		{
			var arrived = _Buffer.AsSpan(_Start, _End - _Start);
			var target = _Start > 0 ? _Buffer : new byte[2 * _Buffer.Length];
			arrived.CopyTo(target);
			(_Buffer, _Start, _End) = (target, 0, arrived.Length);
		}

		var count = stream.Read(_Buffer, _End, _Buffer.Length - _End);
		_End += count;
		return count > 0;
	}
}
