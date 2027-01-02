using System.Buffers.Binary;

namespace SharpSticks.Profiles;

/// <summary>Where the values of a route are in its bytes. Its parts come after them, and then what it holds down if it is a macro.</summary>
internal static class LiveRouteBytes
{
	public const int Flags = 0;

	/// <summary>One bit for each value that is there, in the order of the values.</summary>
	public const int Known = Flags + 1;

	public const int Raw = Known + 1;
	public const int RawMin = Raw + sizeof(int);
	public const int RawMax = RawMin + sizeof(int);
	public const int Normalized = RawMax + sizeof(int);
	public const int Scaled = Normalized + sizeof(double);
	public const int Modified = Scaled + sizeof(double);
	public const int Output = Modified + sizeof(double);
	public const int Blend = Output + sizeof(double);
	public const int Position = Blend + sizeof(double);
	public const int Size = Position + sizeof(double);
}

/// <summary>Where the values of a part are in its bytes.</summary>
internal static class LivePartBytes
{
	/// <summary>Whether it is active, and one bit for each value that is there.</summary>
	public const int Flags = 0;

	public const int Scaled = Flags + 1;
	public const int Modified = Scaled + sizeof(double);
	public const int Output = Modified + sizeof(double);
	public const int Position = Output + sizeof(double);
	public const int Size = Position + sizeof(double);
}

/// <summary>Where a held control has its values. The number of them is in one byte before the first.</summary>
internal static class LiveHeldBytes
{
	public const int CountSize = 1;

	public const int Kind = 0;
	public const int Output = Kind + 1;
	public const int Number = Output + 1;
	public const int Size = Number + sizeof(int);
}

/// <summary>Where a control has its values. How many bytes it has depends on what it is, see <see cref="LiveEntry.Size"/>.</summary>
internal static class LiveControlBytes
{
	/// <summary>0 if it can't be read. A button or a hat has its value in here.</summary>
	public const int State = 0;

	/// <summary>Only of an axis, as wide as the kind of axis needs. The next two only of an axis of a joystick.</summary>
	public const int Value = State + 1;

	public const int Min = Value + sizeof(int);
	public const int Max = Min + sizeof(int);
}

/// <summary>One of the outputs of a route that has two, viewed in place over the message. It shares the input of the route.</summary>
internal readonly ref struct LivePartInfo
{
	private readonly ReadOnlySpan<byte> _Part;

	public LivePartInfo(int index, ReadOnlySpan<byte> part)
	{
		Index = index;
		_Part = part;
	}

	/// <summary>The place in <see cref="LiveRoute.Parts"/>.</summary>
	public int Index { get; }

	public bool Active => (_Part[LivePartBytes.Flags] & 1) != 0;
	public double? Scaled => Value(1 << 1, LivePartBytes.Scaled);
	public double? Modified => Value(1 << 2, LivePartBytes.Modified);
	public double? Output => Value(1 << 3, LivePartBytes.Output);

	/// <inheritdoc cref="RouteSample.Position"/>
	public double? Position => Value(1 << 4, LivePartBytes.Position);

	private double? Value(int flag, int at) =>
		(_Part[LivePartBytes.Flags] & flag) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(_Part[at..]) : null;
}

internal readonly ref struct LivePartEnumerable
{
	private readonly ReadOnlySpan<byte> _Parts;

	public LivePartEnumerable(ReadOnlySpan<byte> parts)
	{
		_Parts = parts;
	}

	public int Count => _Parts.Length / LivePartBytes.Size;

	public LivePartEnumerator GetEnumerator() => new(_Parts);
}

internal ref struct LivePartEnumerator
{
	private readonly ReadOnlySpan<byte> _Parts;
	private int _Index;

	public LivePartEnumerator(ReadOnlySpan<byte> parts)
	{
		_Parts = parts;
		_Index = -1;
	}

	public readonly LivePartInfo Current => new(_Index, _Parts.Slice(_Index * LivePartBytes.Size, LivePartBytes.Size));

	public bool MoveNext() => ++_Index * LivePartBytes.Size < _Parts.Length;
}

/// <summary>What a macro holds down right now.</summary>
internal readonly ref struct LiveHeldEnumerable
{
	private readonly ReadOnlySpan<byte> _Held;

	public LiveHeldEnumerable(ReadOnlySpan<byte> held)
	{
		_Held = held;
	}

	public int Count => _Held.Length / LiveHeldBytes.Size;

	public LiveHeldEnumerator GetEnumerator() => new(_Held);
}

internal ref struct LiveHeldEnumerator
{
	private ReadOnlySpan<byte> _Left;

	public LiveHeldEnumerator(ReadOnlySpan<byte> held)
	{
		_Left = held;
	}

	public LiveHeldControl Current { get; private set; }

	public bool MoveNext()
	{
		if (_Left.IsEmpty)
		{
			return false;
		}

		Current = new((HeldControlKind)_Left[LiveHeldBytes.Kind], _Left[LiveHeldBytes.Output], BinaryPrimitives.ReadInt32LittleEndian(_Left[LiveHeldBytes.Number..]));
		_Left = _Left[LiveHeldBytes.Size..];
		return true;
	}
}
