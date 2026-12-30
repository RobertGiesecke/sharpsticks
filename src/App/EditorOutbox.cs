using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// What waits to be sent to one page, in the order in which it came: replies and events come from different threads, and a
/// socket takes one send at a time.
/// </summary>
/// <remarks>
/// A page that doesn't keep up loses events, never replies. It is told so once it has caught up, and asks again for what it
/// shows: only changes are sent, so a lost one would otherwise stay wrong on the page.
/// </remarks>
internal sealed class EditorOutbox(WebSocket socket) : IPartAsker
{
	/// <summary>Events that wait for a slow page. Beyond this, new ones are dropped.</summary>
	internal const int MaxWaitingEvents = 256;

	/// <summary>The event that tells the page that events were lost.</summary>
	private const string EventsDropped = """{"type":"events.dropped"}""";

	/// <summary>Either a text, or something binary in a rented array.</summary>
	private readonly record struct Message(string? Text, byte[]? Bytes, int Length);

	// Not with SingleReader: such a channel can't tell its Count.
	private readonly Channel<Message> _Waiting = Channel.CreateUnbounded<Message>();
	private volatile bool _HasDropped;

	/// <summary>Sends the reply to a request.</summary>
	public void Answer(string text) => _Waiting.Writer.TryWrite(new(text, null, 0));

	/// <summary>Sends an event.</summary>
	public void Push(string text)
	{
		if (HasRoom())
		{
			_Waiting.Writer.TryWrite(new(text, null, 0));
		}
	}

	/// <summary>Sends a message with live values. There are many of them, so none makes any garbage.</summary>
	/// <param name="message">Copied during the call. One that says what the next values are about is never dropped.</param>
	public void PushLive(ReadOnlySpan<byte> message)
	{
		if (message[0] != (byte)LiveMessageKind.Layout && !HasRoom())
		{
			return;
		}

		Send(Copy(message), message.Length);
	}

	/// <summary>Sends the answer to a step or a sweep, with the numbers of the page. Makes no garbage either.</summary>
	public void Answered(ReadOnlySpan<byte> answer, uint instance, uint question)
	{
		var copy = Copy(answer);
		PartHeader.Renumber(copy, instance, question);
		Send(copy, answer.Length);
	}

	public void Refused(uint question, Exception reason) => Answer(EditorSession.Refusal(question, reason));

	private static byte[] Copy(ReadOnlySpan<byte> message)
	{
		var copy = ArrayPool<byte>.Shared.Rent(message.Length);
		message.CopyTo(copy);
		return copy;
	}

	private void Send(byte[] rented, int length)
	{
		if (!_Waiting.Writer.TryWrite(new(null, rented, length)))
		{
			ArrayPool<byte>.Shared.Return(rented);
		}
	}

	private bool HasRoom()
	{
		if (_Waiting.Reader.Count < MaxWaitingEvents)
		{
			return true;
		}

		_HasDropped = true;
		return false;
	}

	/// <summary>What waits still goes out, and nothing after that.</summary>
	public void Complete() => _Waiting.Writer.TryComplete();

	/// <summary>Sends until <see cref="Complete"/>, or until the page is gone.</summary>
	public async Task SendAllAsync()
	{
		try
		{
			while (await _Waiting.Reader.WaitToReadAsync().ConfigureAwait(false))
			{
				while (_Waiting.Reader.TryRead(out var message))
				{
					await SendAsync(message).ConfigureAwait(false);
					if (_HasDropped && _Waiting.Reader.Count == 0)
					{
						_HasDropped = false;
						await SendAsync(new(EventsDropped, null, 0)).ConfigureAwait(false);
					}
				}
			}
		}
		catch (Exception exception) when (exception is WebSocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
		{
			// The browser went away. Receiving notices it too and ends the connection.
		}

		Complete();
		while (_Waiting.Reader.TryRead(out var left))
		{
			if (left.Bytes is { } rented)
			{
				ArrayPool<byte>.Shared.Return(rented);
			}
		}
	}

	private async ValueTask SendAsync(Message message)
	{
		if (message.Bytes is not { } rented)
		{
			await socket.SendAsync(Encoding.UTF8.GetBytes(message.Text!).AsMemory(), WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);
			return;
		}

		await socket.SendAsync(rented.AsMemory(0, message.Length), WebSocketMessageType.Binary, true, CancellationToken.None).ConfigureAwait(false);
		// Not after a failure: the socket may still have it then.
		ArrayPool<byte>.Shared.Return(rented);
	}
}
