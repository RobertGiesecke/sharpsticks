using System.Text;
using SharpSticks.App;

namespace SharpSticks.Tests;

/// <summary>What comes out of the pipe of a process, however it was cut and whatever else is in it.</summary>
public sealed class RunnerFramesTests
{
	/// <summary>Gives its bytes in pieces of one size, as a pipe can.</summary>
	private sealed class Pieces(byte[] bytes, int size) : MemoryStream(bytes)
	{
		public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, size));
	}

	private static byte[] Frame(RunnerFrameKind kind, string text)
	{
		var stream = new MemoryStream();
		new RunnerFrameWriter(stream).Write(kind, Encoding.UTF8.GetBytes(text));
		return stream.ToArray();
	}

	private static byte[] Header(RunnerFrameKind kind, int length)
	{
		var header = new byte[RunnerFrameHeader.Size];
		RunnerFrameHeader.Write(header, kind, length);
		return header;
	}

	private static List<string> Read(byte[] bytes, int size = int.MaxValue) => Read(bytes, size, out _);

	private static List<string> Read(byte[] bytes, int size, out int bufferSize)
	{
		var reader = new RunnerFrameReader(new Pieces(bytes, size), 16);
		var frames = new List<string>();
		while (reader.TryRead(out var kind, out var content))
		{
			frames.Add($"{kind} {Encoding.UTF8.GetString(content)}");
		}

		bufferSize = reader.BufferSize;
		return frames;
	}

	/// <summary>Longer than the buffer, in pieces that cut the header and the characters of several bytes, and empty.</summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(7)]
	[InlineData(13)]
	[InlineData(int.MaxValue)]
	public void Frames_ArriveWhole_HoweverThePipeCutsThem(int size)
	{
		var name = string.Concat(Enumerable.Repeat("Steuerknüppel – 操縦桿 🕹 ", 200));

		var frames = Read([..Frame(RunnerFrameKind.Status, "one"), ..Frame(RunnerFrameKind.Live, name), ..Frame(RunnerFrameKind.Live, string.Empty), ..Frame(RunnerFrameKind.Event, "ü")], size);

		Assert.Equal(["Status one", $"Live {name}", "Live ", "Event ü"], frames);
	}

	[Theory]
	[InlineData(1)]
	[InlineData(5)]
	[InlineData(int.MaxValue)]
	public void TextOfSomebodyElse_CostsNoFrame(int size)
	{
		byte[] text = [..Encoding.UTF8.GetBytes("vJoy says hello\r\n"), 0xFF, 0x53, .."SS"u8, 0xFF, 0x53, 0x53, 0x01, 0xFF];

		var frames = Read([..text, ..Frame(RunnerFrameKind.Status, "one"), ..text, ..text, ..Frame(RunnerFrameKind.Live, "two"), ..text], size);

		Assert.Equal(["Status one", "Live two"], frames);
	}

	[Theory]
	[InlineData(0, 5)]
	[InlineData(4, 5)]
	[InlineData(1, -1)]
	[InlineData(1, RunnerFrameHeader.MaxContent + 1)]
	public void HeaderThatCantBe_IsSkipped(int kind, int length) =>
		Assert.Equal(["Live good"], Read([..Header((RunnerFrameKind)kind, length), ..Frame(RunnerFrameKind.Live, "good")]));

	[Fact]
	public void LengthWithoutItsCheck_IsNoHeader()
	{
		var header = Header(RunnerFrameKind.Live, 5);
		header[4]++;

		Assert.Equal(["Live good"], Read([..header, ..Frame(RunnerFrameKind.Live, "good")]));
	}

	/// <summary>It claims 16 MB. Neither does it take that much, nor does it keep what follows.</summary>
	[Theory]
	[InlineData(1)]
	[InlineData(50)]
	[InlineData(int.MaxValue)]
	public void FrameThatNeverFills_CostsNoOther(int size)
	{
		byte[] bytes = [..Header(RunnerFrameKind.Live, RunnerFrameHeader.MaxContent), ..Encoding.UTF8.GetBytes(new string('x', 300))];

		var frames = Read([..bytes, ..Frame(RunnerFrameKind.Live, "one"), ..Frame(RunnerFrameKind.Live, "two")], size, out var bufferSize);

		Assert.Equal(["Live one", "Live two"], frames);
		Assert.InRange(bufferSize, 300, 4096);
	}

	/// <summary>The end of the claimed content is in the middle of the header of the next frame, which may not be there yet.</summary>
	[Theory]
	[InlineData(1)]
	[InlineData(5)]
	[InlineData(int.MaxValue)]
	public void FrameThatEndsInTheNextHeader_CostsNoOther(int size)
	{
		var good = Frame(RunnerFrameKind.Live, "good");
		for (var length = 1; length < RunnerFrameHeader.Size; length++)
		{
			Assert.Equal("Live good", Read([..Header(RunnerFrameKind.Live, length), ..good], size)[^1]);
		}
	}

	[Fact]
	public void EndInTheMiddleOfAFrame_IsTheEnd()
	{
		var last = Frame(RunnerFrameKind.Live, "last");
		for (var length = 0; length < last.Length; length++)
		{
			Assert.Equal(["Status one"], Read([..Frame(RunnerFrameKind.Status, "one"), ..last.AsSpan(0, length)]));
		}
	}

	/// <summary>Values can have any bytes, also those of the mark.</summary>
	[Fact]
	public void ContentWithTheMark_IsContent()
	{
		var stream = new MemoryStream();
		var writer = new RunnerFrameWriter(stream);
		byte[] content = [1, ..RunnerFrameHeader.Mark, 3, 0, 0, 0, 0, 0, 0, 0, 0, ..RunnerFrameHeader.Mark];
		writer.Write(RunnerFrameKind.Live, content);
		writer.Write(RunnerFrameKind.Live, content);
		stream.Position = 0;

		var reader = new RunnerFrameReader(stream);

		Assert.True(reader.TryRead(out _, out var first));
		Assert.Equal(content, first.ToArray());
		Assert.True(reader.TryRead(out _, out var second));
		Assert.Equal(content, second.ToArray());
		Assert.False(reader.TryRead(out _, out _));
	}

	[Fact]
	public void FrameThatNobodyWouldRead_IsNotWritten() =>
		Assert.Throws<ArgumentException>(static () => new RunnerFrameWriter(Stream.Null).Write(RunnerFrameKind.Live, new byte[RunnerFrameHeader.MaxContent + 1]));
}
