using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;

namespace SharpSticks.Profiles;

// The messages with live values, from the process of a profile through the app to the page. After a layout with all names
// come values with fixed sizes, little endian. Bit sets have the lowest bit first.

/// <summary>What a binary message is: its first byte.</summary>
internal enum LiveMessageKind : byte
{
	/// <summary>A <see cref="LiveLayout"/> as JSON.</summary>
	Layout = 1,

	/// <summary>See <see cref="LiveRoutesReader"/>.</summary>
	Routes = 2,

	/// <summary>See <see cref="LiveControlsReader"/>.</summary>
	Controls = 3,

	/// <summary>See <see cref="LiveMessage.TryReadMode"/>.</summary>
	Mode = 4,
}

/// <summary>Something that a macro holds down.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Output">For a button of an output, the place of that in <see cref="LiveLayout.Outputs"/>.</param>
/// <param name="Number">The button of the output, the <see cref="Key.Code"/> of a key, or the number of a mouse button.</param>
internal readonly record struct LiveHeldControl(HeldControlKind Kind, int Output, int Number);

/// <summary>What all messages with live values have in common.</summary>
internal static class LiveMessage
{
	/// <summary>The kind and the number of the layout.</summary>
	public const int HeaderSize = 1 + sizeof(uint);

	/// <summary>Of routes and controls: header, flags and time.</summary>
	internal const int ValuesHeaderSize = HeaderSize + 1 + sizeof(double);

	private const int ModeSize = HeaderSize + 2 * sizeof(ushort) + 1;

	internal static int BitSetSize(int count) => (count + 7) / 8;

	internal static bool HasBit(ReadOnlySpan<byte> bits, int index) => (bits[index >> 3] & 1 << (index & 7)) != 0;

	/// <returns>The next bit from the given one on that is set, or -1.</returns>
	internal static int NextBit(ReadOnlySpan<byte> bits, int from)
	{
		for (var at = from >> 3; at < bits.Length; at++)
		{
			var left = at == from >> 3 ? bits[at] & 0xFF << (from & 7) : bits[at];
			if (left != 0)
			{
				return 8 * at + BitOperations.TrailingZeroCount(left);
			}
		}

		return -1;
	}

	public static bool TryReadHeader(ReadOnlySpan<byte> message, out LiveMessageKind kind, out uint layout)
	{
		if (message.Length < HeaderSize)
		{
			(kind, layout) = (default, 0);
			return false;
		}

		(kind, layout) = ((LiveMessageKind)message[0], BinaryPrimitives.ReadUInt32LittleEndian(message[1..]));
		return kind is >= LiveMessageKind.Layout and <= LiveMessageKind.Mode;
	}

	/// <summary>Another mode is on. Whatever else changes with it comes in a message with routes.</summary>
	/// <returns>False if it doesn't fit the layout.</returns>
	public static bool TryReadMode(LiveLayout layout, ReadOnlySpan<byte> message, out LayerChange change)
	{
		change = default;
		if (message.Length != ModeSize)
		{
			return false;
		}

		change = new(BinaryPrimitives.ReadUInt16LittleEndian(message[HeaderSize..]), BinaryPrimitives.ReadUInt16LittleEndian(message[(HeaderSize + 2)..]), (LayerChangeCause)message[^1]);
		return change.Layer < layout.Modes.Length && change.Previous < layout.Modes.Length && change.Cause is >= LayerChangeCause.Hold and <= LayerChangeCause.Macro;
	}
}

/// <summary>Writes messages with live values, all into the same buffer. That grows to the largest message and stays, so values make no garbage.</summary>
internal sealed class LiveMessageWriter
{
	private byte[] _Buffer = new byte[1024];
	private int _Length;
	private int _Bits;
	private int _HeldCount;

	/// <summary>The message that was written last, with the routes that it follows. Valid until the next one begins.</summary>
	public ReadOnlySpan<byte> Written => _Buffer.AsSpan(0, _Length);

	public void WriteLayout(LiveLayout layout)
	{
		Begin(LiveMessageKind.Layout, layout);
		// Rare, so in a buffer of its own.
		var content = new ArrayBufferWriter<byte>(4096);
		layout.Write(content);
		content.WrittenSpan.CopyTo(Take(content.WrittenCount));
	}

	public void WriteMode(LiveLayout layout, LayerChange change)
	{
		Begin(LiveMessageKind.Mode, layout);
		BinaryPrimitives.WriteUInt16LittleEndian(Take(sizeof(ushort)), (ushort)change.Layer);
		BinaryPrimitives.WriteUInt16LittleEndian(Take(sizeof(ushort)), (ushort)change.Previous);
		Take(1)[0] = (byte)change.Cause;
	}

	/// <summary>Then come <see cref="AddRoute"/> and its parts and held controls, in the order of the layout.</summary>
	/// <param name="layout">What it is about.</param>
	/// <param name="isFull">It has every route.</param>
	/// <param name="milliseconds">When it was.</param>
	/// <param name="mode">The place in <see cref="LiveLayout.Modes"/>.</param>
	public void BeginRoutes(LiveLayout layout, bool isFull, double milliseconds, int mode)
	{
		BeginValues(LiveMessageKind.Routes, layout, isFull, milliseconds);
		BinaryPrimitives.WriteUInt16LittleEndian(Take(sizeof(ushort)), (ushort)mode);
		_Bits = _Length;
		Take(LiveMessage.BitSetSize(layout.Routes.Length)).Clear();
	}

	public void AddRoute(int route, in RouteSample sample)
	{
		Set(_Bits, route);
		var target = Take(LiveRoutesReader.RouteSize);
		target[0] = (byte)((sample.Active ? 1 : 0) | (sample.Available ? 2 : 0));
		target[1] = (byte)((sample.Raw is null ? 0 : 1) | (sample.RawMin is null ? 0 : 1 << 1) | (sample.RawMax is null ? 0 : 1 << 2)
		                   | (sample.Normalized is null ? 0 : 1 << 3) | (sample.Scaled is null ? 0 : 1 << 4) | (sample.Modified is null ? 0 : 1 << 5)
		                   | (sample.Output is null ? 0 : 1 << 6) | (sample.Blend is null ? 0 : 1 << 7));
		BinaryPrimitives.WriteInt32LittleEndian(target[2..], sample.Raw ?? 0);
		BinaryPrimitives.WriteInt32LittleEndian(target[6..], sample.RawMin ?? 0);
		BinaryPrimitives.WriteInt32LittleEndian(target[10..], sample.RawMax ?? 0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[14..], sample.Normalized ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[22..], sample.Scaled ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[30..], sample.Modified ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[38..], sample.Output ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[46..], sample.Blend ?? 0.0);
	}

	/// <summary>For each of <see cref="LiveRoute.Parts"/>. They share the input, so its values are only in the route.</summary>
	public void AddPart(in RouteSample sample)
	{
		var target = Take(LiveRoutesReader.PartSize);
		target[0] = (byte)((sample.Active ? 1 : 0) | (sample.Scaled is null ? 0 : 1 << 1) | (sample.Modified is null ? 0 : 1 << 2) | (sample.Output is null ? 0 : 1 << 3));
		BinaryPrimitives.WriteDoubleLittleEndian(target[1..], sample.Scaled ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[9..], sample.Modified ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[17..], sample.Output ?? 0.0);
	}

	/// <summary>For each macro, also if it holds nothing.</summary>
	public void BeginHeld()
	{
		_HeldCount = _Length;
		Take(1)[0] = 0;
	}

	public void AddHeld(LiveHeldControl held)
	{
		if (_Buffer[_HeldCount] == byte.MaxValue)
		{
			return;
		}

		_Buffer[_HeldCount]++;
		var target = Take(LiveRoutesReader.HeldSize);
		(target[0], target[1]) = ((byte)held.Kind, (byte)held.Output);
		BinaryPrimitives.WriteInt32LittleEndian(target[2..], held.Number);
	}

	/// <summary>Then come <see cref="AddGroup"/> for the devices that can be read and <see cref="AddControl"/> in the order of the layout.</summary>
	/// <param name="layout">What it is about.</param>
	/// <param name="isFull">A control that isn't in it can't be read.</param>
	/// <param name="milliseconds">When it was.</param>
	/// <param name="follows">Whether it comes right after the routes that were just written, so that both are sent at once.</param>
	public void BeginControls(LiveLayout layout, bool isFull, double milliseconds, bool follows = false)
	{
		BeginValues(LiveMessageKind.Controls, layout, isFull, milliseconds, follows ? _Length : 0);
		_Bits = _Length;
		Take(LiveMessage.BitSetSize(layout.GroupCount) + LiveMessage.BitSetSize(layout.Entries.Length)).Clear();
	}

	/// <summary>The device can be read.</summary>
	public void AddGroup(int group) => Set(_Bits, group);

	public void AddControl(LiveLayout layout, int entry, in ControlSample sample)
	{
		Set(_Bits + LiveMessage.BitSetSize(layout.GroupCount), entry);
		var control = layout.Entries[entry];
		var target = Take(control.Size);
		switch (control.Kind)
		{
			case RuntimeControlKind.Axis:
				target[0] = sample.IsAvailable ? (byte)1 : (byte)0;
				BinaryPrimitives.WriteInt32LittleEndian(target[1..], (int)sample.Value);
				BinaryPrimitives.WriteInt32LittleEndian(target[5..], sample.Min);
				BinaryPrimitives.WriteInt32LittleEndian(target[9..], sample.Max);
				break;
			case RuntimeControlKind.MouseAxis:
				target[0] = sample.IsAvailable ? (byte)1 : (byte)0;
				BinaryPrimitives.WriteInt64LittleEndian(target[1..], sample.Value);
				break;
			case RuntimeControlKind.ComputedAxis:
				target[0] = sample.IsAvailable ? (byte)1 : (byte)0;
				BinaryPrimitives.WriteDoubleLittleEndian(target[1..], sample.Position);
				break;
			default:
				// A hat has its direction in there, everything else is up or down.
				target[0] = sample.IsAvailable ? (byte)(1 + sample.Value) : (byte)0;
				break;
		}
	}

	private void Begin(LiveMessageKind kind, LiveLayout layout, int start = 0)
	{
		_Length = start;
		var target = Take(LiveMessage.HeaderSize);
		target[0] = (byte)kind;
		BinaryPrimitives.WriteUInt32LittleEndian(target[1..], layout.Number);
	}

	private void BeginValues(LiveMessageKind kind, LiveLayout layout, bool isFull, double milliseconds, int start = 0)
	{
		Begin(kind, layout, start);
		Take(1)[0] = isFull ? (byte)1 : (byte)0;
		BinaryPrimitives.WriteDoubleLittleEndian(Take(sizeof(double)), milliseconds);
	}

	private void Set(int bits, int index) => _Buffer[bits + (index >> 3)] |= (byte)(1 << (index & 7));

	/// <summary>The next bytes of the message.</summary>
	private Span<byte> Take(int count)
	{
		if (_Length + count > _Buffer.Length)
		{
			Array.Resize(ref _Buffer, Math.Max(_Length + count, 2 * _Buffer.Length));
		}

		_Length += count;
		return _Buffer.AsSpan(_Length - count, count);
	}
}

/// <summary>The values of routes: of all of them, or of those that have changed.</summary>
internal ref struct LiveRoutesReader
{
	internal const int RouteSize = 2 + 3 * sizeof(int) + 5 * sizeof(double);
	internal const int PartSize = 1 + 3 * sizeof(double);
	internal const int HeldSize = 2 + sizeof(int);

	private readonly LiveLayout _Layout;
	private readonly ReadOnlySpan<byte> _Bits;
	private ReadOnlySpan<byte> _Left;
	private ReadOnlySpan<byte> _Route;

	private LiveRoutesReader(LiveLayout layout, ReadOnlySpan<byte> message, int bits)
	{
		_Layout = layout;
		IsFull = (message[LiveMessage.HeaderSize] & 1) != 0;
		Milliseconds = BinaryPrimitives.ReadDoubleLittleEndian(message[(LiveMessage.HeaderSize + 1)..]);
		Mode = BinaryPrimitives.ReadUInt16LittleEndian(message[LiveMessage.ValuesHeaderSize..]);
		_Bits = message.Slice(LiveMessage.ValuesHeaderSize + sizeof(ushort), bits);
		_Left = message[(LiveMessage.ValuesHeaderSize + sizeof(ushort) + bits)..];
		Index = -1;
	}

	/// <summary>Looks at the whole message first, so that nobody takes over half of one.</summary>
	/// <returns>False if it doesn't fit the layout.</returns>
	public static bool TryRead(LiveLayout layout, ReadOnlySpan<byte> message, out LiveRoutesReader reader)
	{
		reader = default;
		var bits = LiveMessage.BitSetSize(layout.Routes.Length);
		if (message.Length < LiveMessage.ValuesHeaderSize + sizeof(ushort) + bits)
		{
			return false;
		}

		reader = new(layout, message, bits);
		var all = reader;
		while (all.TryNext(out var fits))
		{
			if (!fits)
			{
				return false;
			}
		}

		reader.Rest = all._Left;
		return (reader.Rest.IsEmpty || LiveMessage.TryReadHeader(reader.Rest, out var next, out var number) && next == LiveMessageKind.Controls && number == layout.Number)
		       && reader.Mode < layout.Modes.Length;
	}

	/// <summary>The controls of the same moment, as a message of their own. Empty if none has changed.</summary>
	public ReadOnlySpan<byte> Rest { get; private set; }

	/// <summary>It has every route.</summary>
	public bool IsFull { get; }

	public double Milliseconds { get; }

	/// <summary>The place in <see cref="LiveLayout.Modes"/>.</summary>
	public int Mode { get; }

	/// <summary>The route that the rest is about, by its place in <see cref="LiveLayout.Routes"/>.</summary>
	public int Index { get; private set; }

	/// <returns>False after the last one.</returns>
	public bool MoveNext() => TryNext(out _);

	private bool TryNext(out bool fits)
	{
		fits = false;
		Index = LiveMessage.NextBit(_Bits, Index + 1);
		if (Index < 0)
		{
			return false;
		}

		if (Index >= _Layout.Routes.Length)
		{
			return true;
		}

		var route = _Layout.Routes[Index];
		var size = RouteSize + route.Parts.Length * PartSize;
		if (_Left.Length < size + (route.IsMacro ? 1 : 0))
		{
			return true;
		}

		if (route.IsMacro)
		{
			size += 1 + _Left[size] * HeldSize;
			if (_Left.Length < size)
			{
				return true;
			}
		}

		_Route = _Left[..size];
		_Left = _Left[size..];
		for (var index = 0; index < HeldCount; index++)
		{
			if (Held(index) is not { Kind: >= HeldControlKind.OutputButton and <= HeldControlKind.MouseButton } held
			    || held.Kind == HeldControlKind.OutputButton && held.Output >= _Layout.Outputs.Length)
			{
				return true;
			}
		}

		fits = true;
		return true;
	}

	public readonly RouteSample Sample
	{
		get
		{
			var there = _Route[1];
			return new()
			{
				Active = (_Route[0] & 1) != 0,
				Available = (_Route[0] & 2) != 0,
				Raw = (there & 1) != 0 ? BinaryPrimitives.ReadInt32LittleEndian(_Route[2..]) : null,
				RawMin = (there & 1 << 1) != 0 ? BinaryPrimitives.ReadInt32LittleEndian(_Route[6..]) : null,
				RawMax = (there & 1 << 2) != 0 ? BinaryPrimitives.ReadInt32LittleEndian(_Route[10..]) : null,
				Normalized = (there & 1 << 3) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(_Route[14..]) : null,
				Scaled = (there & 1 << 4) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(_Route[22..]) : null,
				Modified = (there & 1 << 5) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(_Route[30..]) : null,
				Output = (there & 1 << 6) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(_Route[38..]) : null,
				Blend = (there & 1 << 7) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(_Route[46..]) : null,
			};
		}
	}

	/// <param name="index">The place in <see cref="LiveRoute.Parts"/>.</param>
	/// <returns>Only whether it is active, and its values from <see cref="RouteSample.Scaled"/> on.</returns>
	public readonly RouteSample Part(int index)
	{
		var part = _Route.Slice(RouteSize + index * PartSize, PartSize);
		return new()
		{
			Active = (part[0] & 1) != 0,
			Scaled = (part[0] & 1 << 1) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(part[1..]) : null,
			Modified = (part[0] & 1 << 2) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(part[9..]) : null,
			Output = (part[0] & 1 << 3) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(part[17..]) : null,
		};
	}

	private readonly int HeldStart => RouteSize + _Layout.Routes[Index].Parts.Length * PartSize;

	/// <summary>How much a macro holds down. 0 for every other route.</summary>
	public readonly int HeldCount => _Layout.Routes[Index].IsMacro ? _Route[HeldStart] : 0;

	public readonly LiveHeldControl Held(int index)
	{
		var held = _Route.Slice(HeldStart + 1 + index * HeldSize, HeldSize);
		return new((HeldControlKind)held[0], held[1], BinaryPrimitives.ReadInt32LittleEndian(held[2..]));
	}
}

/// <summary>The values of controls: of all of them, or of those that have changed.</summary>
internal ref struct LiveControlsReader
{
	// The highest byte of a hat: 1 at rest, and the eight directions after that.
	private const int MaxHat = 9;

	private readonly LiveLayout _Layout;
	private readonly ReadOnlySpan<byte> _Groups;
	private readonly ReadOnlySpan<byte> _Bits;
	private ReadOnlySpan<byte> _Left;
	private ReadOnlySpan<byte> _Entry;

	private LiveControlsReader(LiveLayout layout, ReadOnlySpan<byte> message, int groups, int bits)
	{
		_Layout = layout;
		IsFull = (message[LiveMessage.HeaderSize] & 1) != 0;
		Milliseconds = BinaryPrimitives.ReadDoubleLittleEndian(message[(LiveMessage.HeaderSize + 1)..]);
		_Groups = message.Slice(LiveMessage.ValuesHeaderSize, groups);
		_Bits = message.Slice(LiveMessage.ValuesHeaderSize + groups, bits);
		_Left = message[(LiveMessage.ValuesHeaderSize + groups + bits)..];
		Index = -1;
	}

	/// <inheritdoc cref="LiveRoutesReader.TryRead"/>
	public static bool TryRead(LiveLayout layout, ReadOnlySpan<byte> message, out LiveControlsReader reader)
	{
		reader = default;
		var (groups, bits) = (LiveMessage.BitSetSize(layout.GroupCount), LiveMessage.BitSetSize(layout.Entries.Length));
		if (message.Length < LiveMessage.ValuesHeaderSize + groups + bits)
		{
			return false;
		}

		reader = new(layout, message, groups, bits);
		var all = reader;
		while (all.TryNext(out var fits))
		{
			if (!fits)
			{
				return false;
			}
		}

		return all._Left.IsEmpty;
	}

	/// <summary>A control that isn't in it can't be read.</summary>
	public bool IsFull { get; }

	public double Milliseconds { get; }

	/// <summary>Whether a device can be read. See <see cref="LiveEntry.Group"/>.</summary>
	public readonly bool IsAvailable(int group) => LiveMessage.HasBit(_Groups, group);

	/// <summary>The control that <see cref="Sample"/> is about, by its place in <see cref="LiveLayout.Entries"/>.</summary>
	public int Index { get; private set; }

	/// <inheritdoc cref="LiveRoutesReader.MoveNext"/>
	public bool MoveNext() => TryNext(out _);

	private bool TryNext(out bool fits)
	{
		fits = false;
		Index = LiveMessage.NextBit(_Bits, Index + 1);
		if (Index < 0)
		{
			return false;
		}

		if (Index >= _Layout.Entries.Length)
		{
			return true;
		}

		var entry = _Layout.Entries[Index];
		if (_Left.Length < entry.Size)
		{
			return true;
		}

		_Entry = _Left[..entry.Size];
		_Left = _Left[entry.Size..];
		fits = _Entry[0] <= entry.Kind switch
		{
			RuntimeControlKind.Axis or RuntimeControlKind.MouseAxis or RuntimeControlKind.ComputedAxis => 1,
			RuntimeControlKind.Hat => MaxHat,
			_ => 2,
		};
		return true;
	}

	/// <summary>As the runtime reads it.</summary>
	public readonly ControlSample Sample => _Entry[0] == 0
		? default
		: _Layout.Entries[Index].Kind switch
		{
			RuntimeControlKind.Axis => new(true, BinaryPrimitives.ReadInt32LittleEndian(_Entry[1..]), BinaryPrimitives.ReadInt32LittleEndian(_Entry[5..]),
				BinaryPrimitives.ReadInt32LittleEndian(_Entry[9..])),
			RuntimeControlKind.MouseAxis => new(true, BinaryPrimitives.ReadInt64LittleEndian(_Entry[1..])),
			RuntimeControlKind.ComputedAxis => new(true, 0, Position: BinaryPrimitives.ReadDoubleLittleEndian(_Entry[1..])),
			_ => new(true, _Entry[0] - 1),
		};
}
