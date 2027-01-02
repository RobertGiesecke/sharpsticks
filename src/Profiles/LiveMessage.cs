using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;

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

	/// <summary>See <see cref="LiveProblemsReader"/>.</summary>
	Problems = 5,

	/// <summary>See <see cref="LiveOffersReader"/>.</summary>
	Offers = 6,
}

/// <summary>Something that a macro holds down.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Output">For a button of an output, the place of that in <see cref="LiveLayout.Outputs"/>.</param>
/// <param name="Number">
/// The button of the output, the <see cref="Key.Code"/> of a key, the number of a mouse button, or the place of an output of an
/// extension in <see cref="LiveLayout.Targets"/>.
/// </param>
internal readonly record struct LiveHeldControl(HeldControlKind Kind, int Output, int Number)
{
	private const int Directions = 8;

	/// <summary>The hat and its direction in one number.</summary>
	public static LiveHeldControl OfHat(int output, int hat, HatDirection direction) => new(HeldControlKind.OutputHat, output, hat * Directions + (int)direction);

	/// <summary>Of an <see cref="HeldControlKind.OutputHat"/>.</summary>
	public (int Hat, HatDirection Direction) Hat => (Number / Directions, (HatDirection)(Number % Directions));
}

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
		return kind is >= LiveMessageKind.Layout and <= LiveMessageKind.Offers;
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

	/// <summary>Then comes <see cref="AddProblem"/> for everything that says something.</summary>
	public void BeginProblems(LiveLayout layout)
	{
		Begin(LiveMessageKind.Problems, layout);
		Take(sizeof(ushort)).Clear();
	}

	/// <param name="kind">What it is.</param>
	/// <param name="key">Which one of that kind.</param>
	/// <param name="text">For the user. A very long one is cut.</param>
	/// <param name="isFault">See <see cref="IReportsProblem.IsFault"/>.</param>
	public void AddProblem(SetupPartKind kind, string key, string text, bool isFault = true)
	{
		var count = BinaryPrimitives.ReadUInt16LittleEndian(_Buffer.AsSpan(LiveMessage.HeaderSize));
		if (count == ushort.MaxValue)
		{
			return;
		}

		Take(1)[0] = (byte)((byte)kind | (isFault ? 0 : LiveProblemsReader.NoFault));
		AddText(key, ushort.MaxValue / 3);
		AddText(text, LiveProblemsReader.MaxTextLength);
		// Last, because the buffer can be another one now.
		BinaryPrimitives.WriteUInt16LittleEndian(_Buffer.AsSpan(LiveMessage.HeaderSize), (ushort)(count + 1));
	}

	/// <summary>Then comes <see cref="AddOffer"/> for each entry of <see cref="LiveLayout.Offers"/>, and <see cref="EndOffers"/>.</summary>
	public void BeginOffers(LiveLayout layout) => Begin(LiveMessageKind.Offers, layout);

	/// <param name="state">What it says.</param>
	/// <param name="number">Only for <see cref="OfferedState.Number"/> and <see cref="OfferedState.Share"/>.</param>
	/// <param name="text">Which of the texts says why it has no data, from 1 on. 0 for none.</param>
	public void AddOffer(OfferedState state, double number, int text)
	{
		var target = Take(LiveOffersReader.EntrySize);
		(target[0], target[1]) = ((byte)state, (byte)text);
		// Fewer digits, so that noise that nobody can see is no new message.
		BinaryPrimitives.WriteDoubleLittleEndian(target[2..], Math.Round(number, LiveOffersReader.Decimals) + 0.0);
	}

	/// <param name="texts">No more than a byte can count.</param>
	public void EndOffers(IReadOnlyList<(string Text, bool IsFault)> texts)
	{
		Take(1)[0] = (byte)texts.Count;
		for (var index = 0; index < texts.Count; index++)
		{
			Take(1)[0] = texts[index].IsFault ? (byte)1 : (byte)0;
			AddText(texts[index].Text, LiveProblemsReader.MaxTextLength);
		}
	}

	private void AddText(string text, int maxLength)
	{
		var shown = text.AsSpan(0, Math.Min(text.Length, maxLength));
		var size = Encoding.UTF8.GetByteCount(shown);
		BinaryPrimitives.WriteUInt16LittleEndian(Take(sizeof(ushort)), (ushort)size);
		Encoding.UTF8.GetBytes(shown, Take(size));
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
		var target = Take(LiveRouteBytes.Size);
		target[LiveRouteBytes.Flags] = (byte)((sample.Active ? 1 : 0) | (sample.Available ? 2 : 0) | (sample.Position is null ? 0 : 4));
		target[LiveRouteBytes.Known] = (byte)((sample.Raw is null ? 0 : 1) | (sample.RawMin is null ? 0 : 1 << 1) | (sample.RawMax is null ? 0 : 1 << 2)
		                   | (sample.Normalized is null ? 0 : 1 << 3) | (sample.Scaled is null ? 0 : 1 << 4) | (sample.Modified is null ? 0 : 1 << 5)
		                   | (sample.Output is null ? 0 : 1 << 6) | (sample.Blend is null ? 0 : 1 << 7));
		BinaryPrimitives.WriteInt32LittleEndian(target[LiveRouteBytes.Raw..], sample.Raw ?? 0);
		BinaryPrimitives.WriteInt32LittleEndian(target[LiveRouteBytes.RawMin..], sample.RawMin ?? 0);
		BinaryPrimitives.WriteInt32LittleEndian(target[LiveRouteBytes.RawMax..], sample.RawMax ?? 0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[LiveRouteBytes.Normalized..], sample.Normalized ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[LiveRouteBytes.Scaled..], sample.Scaled ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[LiveRouteBytes.Modified..], sample.Modified ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[LiveRouteBytes.Output..], sample.Output ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[LiveRouteBytes.Blend..], sample.Blend ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[LiveRouteBytes.Position..], sample.Position ?? 0.0);
	}

	/// <summary>For each of <see cref="LiveRoute.Parts"/>. They share the input, so its values are only in the route.</summary>
	public void AddPart(in RouteSample sample)
	{
		var target = Take(LivePartBytes.Size);
		target[LivePartBytes.Flags] = (byte)((sample.Active ? 1 : 0) | (sample.Scaled is null ? 0 : 1 << 1) | (sample.Modified is null ? 0 : 1 << 2) | (sample.Output is null ? 0 : 1 << 3) | (sample.Position is null ? 0 : 1 << 4));
		BinaryPrimitives.WriteDoubleLittleEndian(target[LivePartBytes.Scaled..], sample.Scaled ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[LivePartBytes.Modified..], sample.Modified ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[LivePartBytes.Output..], sample.Output ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(target[LivePartBytes.Position..], sample.Position ?? 0.0);
	}

	/// <summary>For each macro, also if it holds nothing.</summary>
	public void BeginHeld()
	{
		_HeldCount = _Length;
		Take(LiveHeldBytes.CountSize)[0] = 0;
	}

	public void AddHeld(LiveHeldControl held)
	{
		if (_Buffer[_HeldCount] == byte.MaxValue)
		{
			return;
		}

		_Buffer[_HeldCount]++;
		var target = Take(LiveHeldBytes.Size);
		(target[LiveHeldBytes.Kind], target[LiveHeldBytes.Output]) = ((byte)held.Kind, (byte)held.Output);
		BinaryPrimitives.WriteInt32LittleEndian(target[LiveHeldBytes.Number..], held.Number);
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
				target[LiveControlBytes.State] = sample.IsAvailable ? (byte)1 : (byte)0;
				BinaryPrimitives.WriteInt32LittleEndian(target[LiveControlBytes.Value..], (int)sample.Value);
				BinaryPrimitives.WriteInt32LittleEndian(target[LiveControlBytes.Min..], sample.Min);
				BinaryPrimitives.WriteInt32LittleEndian(target[LiveControlBytes.Max..], sample.Max);
				break;
			case RuntimeControlKind.MouseAxis:
				target[LiveControlBytes.State] = sample.IsAvailable ? (byte)1 : (byte)0;
				BinaryPrimitives.WriteInt64LittleEndian(target[LiveControlBytes.Value..], sample.Value);
				break;
			case RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedValue:
				target[LiveControlBytes.State] = sample.IsAvailable ? (byte)1 : (byte)0;
				BinaryPrimitives.WriteDoubleLittleEndian(target[LiveControlBytes.Value..], sample.Position);
				break;
			default:
				// A hat has its direction in there, everything else is up or down.
				target[LiveControlBytes.State] = sample.IsAvailable ? (byte)(1 + sample.Value) : (byte)0;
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
	private readonly LiveLayout _Layout;
	private readonly ReadOnlySpan<byte> _Bits;
	private ReadOnlySpan<byte> _Left;
	private ReadOnlySpan<byte> _Route;
	private ReadOnlySpan<byte> _Parts;
	private ReadOnlySpan<byte> _Held;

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
		var parts = route.Parts.Length * LivePartBytes.Size;
		if (_Left.Length < LiveRouteBytes.Size + parts + (route.IsMacro ? LiveHeldBytes.CountSize : 0))
		{
			return true;
		}

		_Route = _Left[..LiveRouteBytes.Size];
		_Parts = _Left.Slice(LiveRouteBytes.Size, parts);
		_Left = _Left[(LiveRouteBytes.Size + parts)..];
		_Held = default;
		fits = !route.IsMacro || TryTakeHeld();
		return true;
	}

	private bool TryTakeHeld()
	{
		var size = _Left[0] * LiveHeldBytes.Size;
		_Left = _Left[LiveHeldBytes.CountSize..];
		if (_Left.Length < size)
		{
			return false;
		}

		_Held = _Left[..size];
		_Left = _Left[size..];
		foreach (var held in Held)
		{
			if (held.Kind is < HeldControlKind.OutputButton or > HeldControlKind.OutputHat
			    || held.Kind is HeldControlKind.OutputButton or HeldControlKind.OutputHat && held.Output >= _Layout.Outputs.Length
			    || held.Kind == HeldControlKind.ExtensionOutput && (held.Number < 0 || held.Number >= _Layout.Targets.Length))
			{
				return false;
			}
		}

		return true;
	}

	public readonly RouteSample Sample
	{
		get
		{
			var there = _Route[LiveRouteBytes.Known];
			return new()
			{
				Active = (_Route[LiveRouteBytes.Flags] & 1) != 0,
				Available = (_Route[LiveRouteBytes.Flags] & 2) != 0,
				Raw = (there & 1) != 0 ? BinaryPrimitives.ReadInt32LittleEndian(_Route[LiveRouteBytes.Raw..]) : null,
				RawMin = (there & 1 << 1) != 0 ? BinaryPrimitives.ReadInt32LittleEndian(_Route[LiveRouteBytes.RawMin..]) : null,
				RawMax = (there & 1 << 2) != 0 ? BinaryPrimitives.ReadInt32LittleEndian(_Route[LiveRouteBytes.RawMax..]) : null,
				Normalized = (there & 1 << 3) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(_Route[LiveRouteBytes.Normalized..]) : null,
				Scaled = (there & 1 << 4) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(_Route[LiveRouteBytes.Scaled..]) : null,
				Modified = (there & 1 << 5) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(_Route[LiveRouteBytes.Modified..]) : null,
				Output = (there & 1 << 6) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(_Route[LiveRouteBytes.Output..]) : null,
				Blend = (there & 1 << 7) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(_Route[LiveRouteBytes.Blend..]) : null,
				Position = (_Route[LiveRouteBytes.Flags] & 4) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(_Route[LiveRouteBytes.Position..]) : null,
			};
		}
	}

	/// <summary>Its outputs, if it has two, and its steps, see <see cref="LiveSteps"/>.</summary>
	public readonly LivePartEnumerable Parts => new(_Parts);

	/// <summary>What a macro holds down. Nothing for every other route.</summary>
	public readonly LiveHeldEnumerable Held => new(_Held);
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
		fits = _Entry[LiveControlBytes.State] <= entry.Kind switch
		{
			RuntimeControlKind.Axis or RuntimeControlKind.MouseAxis or RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedValue => 1,
			RuntimeControlKind.Hat => MaxHat,
			_ => 2,
		};
		return true;
	}

	/// <summary>As the runtime reads it.</summary>
	public readonly ControlSample Sample => _Entry[LiveControlBytes.State] == 0
		? default
		: _Layout.Entries[Index].Kind switch
		{
			RuntimeControlKind.Axis => new(true, BinaryPrimitives.ReadInt32LittleEndian(_Entry[LiveControlBytes.Value..]),
				BinaryPrimitives.ReadInt32LittleEndian(_Entry[LiveControlBytes.Min..]), BinaryPrimitives.ReadInt32LittleEndian(_Entry[LiveControlBytes.Max..])),
			RuntimeControlKind.MouseAxis => new(true, BinaryPrimitives.ReadInt64LittleEndian(_Entry[LiveControlBytes.Value..])),
			RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedValue => new(true, 0, Position: BinaryPrimitives.ReadDoubleLittleEndian(_Entry[LiveControlBytes.Value..])),
			_ => new(true, _Entry[LiveControlBytes.State] - 1),
		};
}
