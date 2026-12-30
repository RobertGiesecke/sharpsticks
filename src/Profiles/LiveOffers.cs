using System.Buffers.Binary;
using System.Text;

namespace SharpSticks.Profiles;

/// <summary>What everything that extensions offer says now, always all of it. The entries of the layout come one after the other, then the texts.</summary>
internal ref struct LiveOffersReader
{
	/// <summary>State, text and number.</summary>
	internal const int EntrySize = 2 + sizeof(double);

	/// <summary>Nothing is shown with more than two. A share is shown in percent.</summary>
	internal const int Decimals = 4;

	private ReadOnlySpan<byte> _Entries;

	/// <summary>Why there is no data. An entry says which of them.</summary>
	public ImmutableArray<(string Text, bool IsFault)> Texts { get; private set; }

	public OfferedState State { get; private set; }
	public double Number { get; private set; }

	/// <summary>The place in <see cref="Texts"/>. -1 for none.</summary>
	public int Text { get; private set; }

	/// <summary>Looks at the whole message first, so that nobody takes over half of one.</summary>
	/// <returns>False if it doesn't fit the layout.</returns>
	public static bool TryRead(LiveLayout layout, ReadOnlySpan<byte> message, out LiveOffersReader reader)
	{
		reader = default;
		var count = 0;
		foreach (var offers in layout.Offers)
		{
			count += offers.Count;
		}

		var end = LiveMessage.HeaderSize + count * EntrySize;
		if (message.Length <= end)
		{
			return false;
		}

		var texts = ImmutableArray.CreateBuilder<(string, bool)>(message[end]);
		var left = message[(end + 1)..];
		for (var index = 0; index < message[end]; index++)
		{
			if (left.Length < 1 + sizeof(ushort) || BinaryPrimitives.ReadUInt16LittleEndian(left[1..]) is var size && left.Length < 1 + sizeof(ushort) + size)
			{
				return false;
			}

			texts.Add((Encoding.UTF8.GetString(left.Slice(1 + sizeof(ushort), size)), left[0] != 0));
			left = left[(1 + sizeof(ushort) + size)..];
		}

		reader._Entries = message[LiveMessage.HeaderSize..end];
		reader.Texts = texts.ToImmutable();
		for (var at = 0; at < reader._Entries.Length; at += EntrySize)
		{
			if (reader._Entries[at] > (byte)OfferedState.Share || reader._Entries[at + 1] > texts.Count)
			{
				return false;
			}
		}

		return left.IsEmpty;
	}

	/// <returns>False after the last one.</returns>
	public bool MoveNext()
	{
		if (_Entries.IsEmpty)
		{
			return false;
		}

		(State, Text, Number) = ((OfferedState)_Entries[0], _Entries[1] - 1, BinaryPrimitives.ReadDoubleLittleEndian(_Entries[2..]));
		_Entries = _Entries[EntrySize..];
		return true;
	}
}
