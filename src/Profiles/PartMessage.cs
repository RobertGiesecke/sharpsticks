using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace SharpSticks.Profiles;

// Steps and sweeps of something that is open, and their answers: from the page through the app to the program that has
// it, and back. The app only reads the header. All numbers are little endian.

/// <summary>What a binary message about something open is: its first byte. Lower ones have live values.</summary>
public enum PartMessageKind : byte
{
	/// <summary>One frame. See <see cref="IOpenModifier"/>.</summary>
	Step = 16,

	/// <summary>The answer to <see cref="Step"/>: a <see cref="SimulatedStep"/>.</summary>
	Stepped = 17,

	/// <summary>The curve as it is now.</summary>
	Sweep = 18,

	/// <summary>The answer to <see cref="Sweep"/>: the output for each point.</summary>
	Swept = 19,
}

/// <summary>What each of these messages starts with.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Part">What is open.</param>
/// <param name="Instance">Its number. The page and the program have different ones.</param>
/// <param name="Question">The number of the question, which the answer has too. Also different ones.</param>
public readonly record struct PartHeader(PartMessageKind Kind, SimulatedKind Part, uint Instance, uint Question)
{
	public const int Size = 2 + 2 * sizeof(uint);

	public static bool TryRead(ReadOnlySpan<byte> message, out PartHeader header)
	{
		header = default;
		if (message.Length < Size)
		{
			return false;
		}

		header = new((PartMessageKind)message[0], (SimulatedKind)message[1], BinaryPrimitives.ReadUInt32LittleEndian(message[2..]), BinaryPrimitives.ReadUInt32LittleEndian(message[6..]));
		return header.Kind is >= PartMessageKind.Step and <= PartMessageKind.Swept && header.Part is >= SimulatedKind.Modifier and <= SimulatedKind.Action;
	}

	/// <summary>Gives a message other numbers, without a look at the rest.</summary>
	public static void Renumber(Span<byte> message, uint instance, uint question)
	{
		BinaryPrimitives.WriteUInt32LittleEndian(message[2..], instance);
		BinaryPrimitives.WriteUInt32LittleEndian(message[6..], question);
	}

	internal void Write(Span<byte> message)
	{
		(message[0], message[1]) = ((byte)Kind, (byte)Part);
		Renumber(message, Instance, Question);
	}
}

/// <summary>The questions as whoever asks writes them, and the answers as they are read there.</summary>
internal static class PartMessage
{
	internal const int StepSize = PartHeader.Size + 1 + 2 * sizeof(double) + sizeof(ushort);
	internal const int SettingSize = sizeof(ushort) + sizeof(double);
	internal const int SteppedSize = PartHeader.Size + 1 + 3 * sizeof(double) + sizeof(int);
	internal const int SweepSize = PartHeader.Size + 2 * sizeof(double) + sizeof(ushort);
	internal const int SweptSize = PartHeader.Size + sizeof(ushort);

	/// <summary>The place of a setting that isn't there, which whoever answers refuses.</summary>
	internal const int NoPlace = ushort.MaxValue;

	/// <param name="header">With <see cref="PartMessageKind.Step"/>.</param>
	/// <param name="inputs">What moves before it.</param>
	/// <param name="elapsedMs">Since the last one.</param>
	/// <param name="names"><see cref="IOpenModifier.Inputs"/>.</param>
	public static byte[] Step(PartHeader header, SimulatedInputs inputs, double elapsedMs, ImmutableArray<string> names)
	{
		var message = new byte[StepSize + inputs.Settings.Count * SettingSize];
		header.Write(message);
		var body = message.AsSpan(PartHeader.Size);
		body[0] = (byte)((inputs.Value is null ? 0 : 1) | (inputs.Run ? 1 << 1 : 0));
		BinaryPrimitives.WriteDoubleLittleEndian(body[1..], elapsedMs);
		BinaryPrimitives.WriteDoubleLittleEndian(body[9..], inputs.Value ?? 0.0);
		BinaryPrimitives.WriteUInt16LittleEndian(body[17..], (ushort)inputs.Settings.Count);
		body = body[19..];
		foreach (var (name, value) in inputs.Settings)
		{
			var place = names.IndexOf(SimulatedPart.PathOf(name));
			BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)(place < 0 ? NoPlace : place));
			BinaryPrimitives.WriteDoubleLittleEndian(body[sizeof(ushort)..], value);
			body = body[SettingSize..];
		}

		return message;
	}

	/// <param name="header">With <see cref="PartMessageKind.Sweep"/>.</param>
	/// <param name="from">The first input.</param>
	/// <param name="to">The last one.</param>
	/// <param name="points">How many, with both ends.</param>
	public static byte[] Sweep(PartHeader header, double from, double to, int points)
	{
		var message = new byte[SweepSize];
		header.Write(message);
		var body = message.AsSpan(PartHeader.Size);
		BinaryPrimitives.WriteDoubleLittleEndian(body, from);
		BinaryPrimitives.WriteDoubleLittleEndian(body[8..], to);
		BinaryPrimitives.WriteUInt16LittleEndian(body[16..], (ushort)Math.Clamp(points, 0, ushort.MaxValue));
		return message;
	}

	/// <exception cref="InvalidDataException">It is none.</exception>
	public static SimulatedStep ReadStepped(ReadOnlySpan<byte> message)
	{
		if (message.Length < SteppedSize || message[0] != (byte)PartMessageKind.Stepped)
		{
			throw new InvalidDataException();
		}

		var body = message[PartHeader.Size..];
		var length = BinaryPrimitives.ReadInt32LittleEndian(body[25..]);
		if (length != message.Length - SteppedSize)
		{
			throw new InvalidDataException();
		}

		return new(BinaryPrimitives.ReadDoubleLittleEndian(body[1..]), (body[0] & 1) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(body[9..]) : null)
		{
			IsRunning = (body[0] & 1 << 1) != 0,
			WaitMs = (body[0] & 1 << 2) != 0 ? BinaryPrimitives.ReadDoubleLittleEndian(body[17..]) : null,
			Sent = length > 0 ? ReadSent(message[SteppedSize..]) : [],
		};
	}

	private static ImmutableArray<MacroActionDto> ReadSent(ReadOnlySpan<byte> json)
	{
		try
		{
			return MacroActionJson.Parse(JsonElement.Parse(json));
		}
		catch (JsonException)
		{
			// A newer app can send something this page has no words for.
			return [];
		}
	}

	/// <exception cref="InvalidDataException">It is none.</exception>
	public static ImmutableArray<double> ReadSwept(ReadOnlySpan<byte> message)
	{
		if (message.Length < SweptSize || message[0] != (byte)PartMessageKind.Swept
		    || message.Length != SweptSize + BinaryPrimitives.ReadUInt16LittleEndian(message[PartHeader.Size..]) * sizeof(double))
		{
			throw new InvalidDataException();
		}

		var outputs = ImmutableArray.CreateBuilder<double>((message.Length - SweptSize) / sizeof(double));
		for (var at = SweptSize; at < message.Length; at += sizeof(double))
		{
			outputs.Add(BinaryPrimitives.ReadDoubleLittleEndian(message[at..]));
		}

		return outputs.MoveToImmutable();
	}
}

/// <summary>Answers steps and sweeps, wherever the part lives. Each answer goes into the same buffer.</summary>
public sealed class PartAnswerWriter
{
	private byte[] _Buffer = new byte[256];
	private int _Length;

	/// <summary>The last answer. Valid until the next one.</summary>
	public ReadOnlySpan<byte> Written => _Buffer.AsSpan(0, _Length);

	/// <param name="question">A <see cref="PartMessageKind.Step"/> or <see cref="PartMessageKind.Sweep"/>. The answer has the same numbers.</param>
	/// <param name="part">What it is about.</param>
	/// <exception cref="ProfileException">The question asks for something that isn't possible. Nothing has happened then.</exception>
	public void Answer(ReadOnlySpan<byte> question, SimulatedPart part) => Answer(question, part.Inputs, part.Step,
		part is SimulatedModifier modifier ? (from, to, points) => modifier.Sweep(from, to, points) : null);

	internal void Answer(ReadOnlySpan<byte> question, ImmutableArray<string> names, Func<SimulatedInputs, double, SimulatedStep> step, Func<double, double, int, ImmutableArray<double>>? sweep)
	{
		if (!PartHeader.TryRead(question, out var header))
		{
			throw Unreadable();
		}

		switch (header.Kind)
		{
			case PartMessageKind.Step:
				var (inputs, elapsedMs) = ReadStep(header.Part, question, names);
				Write(header with { Kind = PartMessageKind.Stepped }, step(inputs, elapsedMs));
				break;
			case PartMessageKind.Sweep when sweep is not null && question.Length == PartMessage.SweepSize:
				var body = question[PartHeader.Size..];
				var (from, to, points) = (BinaryPrimitives.ReadDoubleLittleEndian(body), BinaryPrimitives.ReadDoubleLittleEndian(body[8..]), BinaryPrimitives.ReadUInt16LittleEndian(body[16..]));
				if (!ModifierSimulator.IsValid(from, to, points))
				{
					throw Invalid(ModifierSimulator.RangeText);
				}

				Write(header with { Kind = PartMessageKind.Swept }, sweep(from, to, points));
				break;
			default:
				throw Unreadable();
		}
	}

	private static (SimulatedInputs Inputs, double ElapsedMs) ReadStep(SimulatedKind part, ReadOnlySpan<byte> question, ImmutableArray<string> names)
	{
		if (question.Length < PartMessage.StepSize)
		{
			throw Unreadable();
		}

		var body = question[PartHeader.Size..];
		var (elapsedMs, value) = (BinaryPrimitives.ReadDoubleLittleEndian(body[1..]), BinaryPrimitives.ReadDoubleLittleEndian(body[9..]));
		if (question.Length != PartMessage.StepSize + BinaryPrimitives.ReadUInt16LittleEndian(body[17..]) * PartMessage.SettingSize)
		{
			throw Unreadable();
		}

		if (elapsedMs is not (>= 0 and <= SimulatedPart.MaxElapsedMs))
		{
			throw Invalid($"A step takes 0 to {SimulatedPart.MaxElapsedMs} ms.");
		}

		if (value is not (>= -1 and <= 1))
		{
			throw Invalid("The value of the input is a number from -1 to 1.");
		}

		var settings = ImmutableSortedDictionary<string, double>.Empty;
		for (body = body[19..]; !body.IsEmpty; body = body[PartMessage.SettingSize..])
		{
			var (place, moved) = (BinaryPrimitives.ReadUInt16LittleEndian(body), BinaryPrimitives.ReadDoubleLittleEndian(body[sizeof(ushort)..]));
			var name = place < names.Length ? names[place] : throw SimulatedText.UnknownInput(part);
			settings = settings.SetItem(name, double.IsFinite(moved) ? moved : throw Invalid($"The input '{name}' needs a number."));
		}

		return (new() { Value = (question[PartHeader.Size] & 1) != 0 ? value : null, Run = (question[PartHeader.Size] & 1 << 1) != 0, Settings = settings }, elapsedMs);
	}

	private void Write(PartHeader header, in SimulatedStep step)
	{
		var sent = step.Sent.IsDefaultOrEmpty ? [] : Encoding.UTF8.GetBytes(MacroActionJson.ToElement(step.Sent).GetRawText());
		header.Write(Start(PartMessage.SteppedSize + sent.Length));
		var body = _Buffer.AsSpan(PartHeader.Size);
		body[0] = (byte)((step.Blend is null ? 0 : 1) | (step.IsRunning ? 1 << 1 : 0) | (step.WaitMs is null ? 0 : 1 << 2));
		BinaryPrimitives.WriteDoubleLittleEndian(body[1..], step.Output);
		BinaryPrimitives.WriteDoubleLittleEndian(body[9..], step.Blend ?? 0.0);
		BinaryPrimitives.WriteDoubleLittleEndian(body[17..], step.WaitMs ?? 0.0);
		BinaryPrimitives.WriteInt32LittleEndian(body[25..], sent.Length);
		sent.CopyTo(body[29..]);
	}

	private void Write(PartHeader header, ImmutableArray<double> outputs)
	{
		header.Write(Start(PartMessage.SweptSize + outputs.Length * sizeof(double)));
		BinaryPrimitives.WriteUInt16LittleEndian(_Buffer.AsSpan(PartHeader.Size), (ushort)outputs.Length);
		for (var index = 0; index < outputs.Length; index++)
		{
			BinaryPrimitives.WriteDoubleLittleEndian(_Buffer.AsSpan(PartMessage.SweptSize + index * sizeof(double)), outputs[index]);
		}
	}

	private Span<byte> Start(int length)
	{
		if (length > _Buffer.Length)
		{
			_Buffer = new byte[Math.Max(length, 2 * _Buffer.Length)];
		}

		_Length = length;
		return _Buffer;
	}

	private static ProfileException Unreadable() => Invalid("The message can't be read.");

	private static ProfileException Invalid(string message) =>
		new(new ProfileProblem { Severity = ProblemSeverity.Error, Code = "request.invalid", Path = string.Empty, Message = message });
}
