using System.Buffers.Binary;
using System.Text;

namespace SharpSticks.Profiles;

/// <summary>What kind of part of a profile can say why it doesn't work, see <see cref="IReportsProblem"/>.</summary>
public enum SetupPartKind : byte
{
	/// <summary>An entry of <see cref="ProfileDocument.Computed"/>, by its id.</summary>
	Source = 1,

	/// <summary>An output of an extension, by its <see cref="CustomOutputUses.KeyOf"/>.</summary>
	Output = 2,

	/// <summary>An entry of <see cref="ProfileDocument.ValueOutputs"/>, by its id.</summary>
	ValueOutput = 3,

	/// <summary>The output that is tested, by its id in the editor. It may not be applied yet, see <see cref="OutputTest"/>.</summary>
	Test = 4,

	/// <summary>A connection of the PC, by its <see cref="ConnectionKeys.Of(StoredConnection)"/>. It is there as long as something uses it, and has no text while it works.</summary>
	Connection = 5,

	/// <summary>A step that plays, says or starts something, by its <see cref="MacroCallKeys.Of(MacroActionDto,string?)"/>.</summary>
	Step = 6,

	/// <summary>What runs beside the profile, by the name of its type.</summary>
	Companion = 7,
}

/// <summary>Stands for the output that is tested among the parts of a <see cref="PartProblem"/>.</summary>
internal sealed record TestedPart(string Output);

/// <summary>
/// Everything that keeps a part of the profile from working at the moment. It always has all of it, and only comes when
/// something has changed.
/// </summary>
internal ref struct LiveProblemsReader
{
	/// <summary>Longer texts are cut.</summary>
	public const int MaxTextLength = 500;

	/// <summary>Added to the kind if the user has nothing to change.</summary>
	internal const byte NoFault = 0x80;

	private ReadOnlySpan<byte> _Left;
	private ReadOnlySpan<byte> _Key;
	private ReadOnlySpan<byte> _Text;

	/// <summary>Looks at the whole message first, so that nobody takes over half of one.</summary>
	/// <returns>False if it isn't one.</returns>
	public static bool TryRead(ReadOnlySpan<byte> message, out LiveProblemsReader reader)
	{
		reader = default;
		if (message.Length < LiveMessage.HeaderSize + sizeof(ushort))
		{
			return false;
		}

		reader._Left = message[(LiveMessage.HeaderSize + sizeof(ushort))..];
		var all = reader;
		for (var left = BinaryPrimitives.ReadUInt16LittleEndian(message[LiveMessage.HeaderSize..]); left > 0; left--)
		{
			if (!all.MoveNext() || all.Kind is < SetupPartKind.Source or > SetupPartKind.Companion)
			{
				return false;
			}
		}

		return all._Left.IsEmpty;
	}

	public SetupPartKind Kind { get; private set; }

	/// <inheritdoc cref="IReportsProblem.IsFault"/>
	public bool IsFault { get; private set; }

	/// <summary>Which one of its kind. A string is only made when it is read.</summary>
	public readonly string Key => Encoding.UTF8.GetString(_Key);

	public readonly string Text => Encoding.UTF8.GetString(_Text);

	/// <returns>False after the last one.</returns>
	public bool MoveNext()
	{
		if (_Left.IsEmpty)
		{
			return false;
		}

		Kind = (SetupPartKind)(_Left[0] & ~NoFault);
		IsFault = (_Left[0] & NoFault) == 0;
		_Left = _Left[1..];
		return TryTake(out _Key) && TryTake(out _Text);
	}

	private bool TryTake(out ReadOnlySpan<byte> text)
	{
		text = default;
		if (_Left.Length < sizeof(ushort) || BinaryPrimitives.ReadUInt16LittleEndian(_Left) is var size && _Left.Length < sizeof(ushort) + size)
		{
			return false;
		}

		text = _Left.Slice(sizeof(ushort), size);
		_Left = _Left[(sizeof(ushort) + size)..];
		return true;
	}
}
