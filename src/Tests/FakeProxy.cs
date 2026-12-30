using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>A program with the user's code that has every modifier. A step fails at the given places, or always gives the same.</summary>
internal sealed class FakeProxy : IRunnerProcess
{
	private readonly BlockingPipe _Questions = new();
	private readonly BlockingPipe _Answers = new();
	private readonly RunnerFrameWriter _Writer;

	public ImmutableArray<HostFrame> Frames { get; init; } = [];

	/// <summary>The answer to each step. Null if a step fails.</summary>
	public byte[]? Stepped { get; init; }

	public FakeProxy()
	{
		_Writer = new(_Answers);
		Input = new StreamWriter(_Questions);
		Output = new StreamReader(_Answers);
		new Thread(() =>
		{
			var questions = new RunnerFrameReader(_Questions);
			while (questions.TryRead(out var kind, out var question))
			{
				if (kind == RunnerFrameKind.Part)
				{
					Step(question);
				}
				else
				{
					Answer(JsonSerializer.Deserialize(question, HostWireContext.Default.HostRequest)!);
				}
			}

			_Answers.End();
		}) { IsBackground = true }.Start();
	}

	public TextWriter Input { get; }
	public TextReader Output { get; }
	public TextReader Errors { get; } = new StringReader(string.Empty);
	public Task WaitForExitAsync() => Task.CompletedTask;

	/// <summary>Writes something that is no answer.</summary>
	public void Say(ReadOnlySpan<byte> text) => _Answers.Write(text);

	public void Kill() => _Questions.End();

	public void Dispose()
	{
	}

	private void Step(ReadOnlySpan<byte> question)
	{
		Assert.True(PartHeader.TryRead(question, out var header));
		if (Stepped is { } answer)
		{
			PartHeader.Renumber(answer, header.Instance, header.Question);
			_Writer.Write(RunnerFrameKind.Part, answer);
			return;
		}

		var failure = new HostFailure { Type = "System.Exception", Message = "Oh", Frames = Frames };
		Send(new() { Event = HostMessage.Died, Instance = header.Instance, Failure = failure });
		Send(new() { Id = header.Question, Failure = failure });
	}

	private void Answer(HostRequest request)
	{
		switch (request.Type)
		{
			case HostRequest.Kinds:
				using (var stream = new MemoryStream())
				{
					using (var writer = new Utf8JsonWriter(stream))
					{
						CustomTypes.All.WriteSchemas(writer);
					}

					Send(new() { Id = request.Id, Kinds = JsonElement.Parse(stream.ToArray()) });
				}

				break;
			case not HostRequest.Cancel:
				Send(new() { Id = request.Id });
				break;
		}
	}

	private void Send(HostMessage message) => _Writer.Write(RunnerFrameKind.Answer, JsonSerializer.SerializeToUtf8Bytes(message, HostWireContext.Default.HostMessage));

	/// <summary>One end writes and the other one waits for it, without any garbage.</summary>
	private sealed class BlockingPipe : Stream
	{
		private readonly object _Gate = new();
		private byte[] _Bytes = new byte[4096];
		private int _Length;
		private bool _IsOver;

		public void End()
		{
			lock (_Gate)
			{
				_IsOver = true;
				Monitor.PulseAll(_Gate);
			}
		}

		public override void Write(ReadOnlySpan<byte> buffer)
		{
			lock (_Gate)
			{
				if (_Length + buffer.Length > _Bytes.Length)
				{
					Array.Resize(ref _Bytes, 2 * (_Length + buffer.Length));
				}

				buffer.CopyTo(_Bytes.AsSpan(_Length));
				_Length += buffer.Length;
				Monitor.PulseAll(_Gate);
			}
		}

		public override int Read(Span<byte> buffer)
		{
			lock (_Gate)
			{
				while (_Length == 0 && !_IsOver)
				{
					Monitor.Wait(_Gate);
				}

				var count = Math.Min(_Length, buffer.Length);
				_Bytes.AsSpan(0, count).CopyTo(buffer);
				_Bytes.AsSpan(count, _Length - count).CopyTo(_Bytes);
				_Length -= count;
				return count;
			}
		}

		public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
		public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
		public override void Flush() { }
		public override bool CanRead => true;
		public override bool CanWrite => true;
		public override bool CanSeek => false;
		public override long Length => throw new NotSupportedException();
		public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
	}
}
