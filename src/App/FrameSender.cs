using System.Buffers;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Writes frames to a program on a thread of its own, in the order in which they came. A program that hangs doesn't read
/// either, and nobody who sends something may wait for that. What waits is in rented arrays.
/// </summary>
internal sealed class FrameSender : IDisposable
{
	private readonly record struct Frame(byte[] Bytes, int Length);

	private readonly Stream _Target;
	private readonly Queue<Frame> _Waiting = new();
	private bool _IsOver;

	/// <param name="target">The program's stdin.</param>
	/// <param name="name">Of the thread.</param>
	public FrameSender(Stream target, string name)
	{
		_Target = target;
		new Thread(Run) { IsBackground = true, Name = name }.Start();
	}

	/// <param name="kind">What the content is.</param>
	/// <param name="content">Copied during the call.</param>
	public void Send(RunnerFrameKind kind, ReadOnlySpan<byte> content) => Send(Copy(kind, content));

	/// <summary>Sends a step or a sweep with the numbers that the program knows.</summary>
	/// <param name="question">Copied during the call.</param>
	/// <param name="instance">For <see cref="PartHeader.Instance"/>.</param>
	/// <param name="number">For <see cref="PartHeader.Question"/>.</param>
	public void SendPart(ReadOnlySpan<byte> question, uint instance, uint number)
	{
		var frame = Copy(RunnerFrameKind.Part, question);
		PartHeader.Renumber(frame.Bytes.AsSpan(RunnerFrameHeader.Size), instance, number);
		Send(frame);
	}

	private static Frame Copy(RunnerFrameKind kind, ReadOnlySpan<byte> content)
	{
		var bytes = ArrayPool<byte>.Shared.Rent(RunnerFrameHeader.Size + content.Length);
		RunnerFrameHeader.Write(bytes, kind, content.Length);
		content.CopyTo(bytes.AsSpan(RunnerFrameHeader.Size));
		return new(bytes, RunnerFrameHeader.Size + content.Length);
	}

	private void Send(Frame frame)
	{
		lock (_Waiting)
		{
			if (!_IsOver)
			{
				_Waiting.Enqueue(frame);
				Monitor.Pulse(_Waiting);
				return;
			}
		}

		ArrayPool<byte>.Shared.Return(frame.Bytes);
	}

	private void Run()
	{
		try
		{
			while (TryTake(out var frame))
			{
				_Target.Write(frame.Bytes, 0, frame.Length);
				_Target.Flush();
				ArrayPool<byte>.Shared.Return(frame.Bytes);
			}
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
		{
			// The program has ended. Whoever reads from it finds out too.
		}

		lock (_Waiting)
		{
			_IsOver = true;
			while (_Waiting.TryDequeue(out var left))
			{
				ArrayPool<byte>.Shared.Return(left.Bytes);
			}
		}
	}

	private bool TryTake(out Frame frame)
	{
		lock (_Waiting)
		{
			while (!_IsOver && _Waiting.Count == 0)
			{
				Monitor.Wait(_Waiting);
			}

			frame = default;
			return !_IsOver && _Waiting.TryDequeue(out frame);
		}
	}

	/// <summary>Ends the thread, unless a program that doesn't read holds it. That one has to be ended first.</summary>
	public void Dispose()
	{
		lock (_Waiting)
		{
			_IsOver = true;
			Monitor.Pulse(_Waiting);
		}
	}
}
