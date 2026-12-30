using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using SharpSticks.App;

namespace SharpSticks.Tests;

/// <summary>
/// A page at the other end of a real connection to the app. It makes no garbage while it sends and takes messages, so that what
/// is counted in its process is the app's. The WebSocket of .NET for clients does make some.
/// </summary>
internal sealed class SocketPage : IDisposable
{
	private readonly Socket _Socket;
	private readonly byte[] _Incoming = new byte[1024 * 1024];
	private readonly byte[] _Outgoing = new byte[64 * 1024];
	private readonly Thread _Reading;

	/// <summary>Which of the binary messages <see cref="Received"/> counts.</summary>
	public delegate bool Filter(ReadOnlySpan<byte> message);

	/// <param name="server">It listens already.</param>
	/// <param name="counts">See <see cref="Filter"/>.</param>
	public SocketPage(EditorServer server, Filter counts)
	{
		var address = new Uri(server.Url);
		_Socket = new(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
		_Socket.Connect("localhost", address.Port);
		_Socket.Send(Encoding.ASCII.GetBytes(
			$"GET /ws HTTP/1.1\r\nHost: {address.Authority}\r\nOrigin: http://{address.Authority}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n\r\n"));
		var length = 0;
		while (!_Incoming.AsSpan(0, length).EndsWith("\r\n\r\n"u8))
		{
			Assert.Equal(1, _Socket.Receive(_Incoming.AsSpan(length, 1)));
			length++;
		}

		var head = Encoding.ASCII.GetString(_Incoming, 0, length);
		Assert.StartsWith("HTTP/1.1 101", head, StringComparison.Ordinal);
		// The answer to this key in RFC 6455.
		Assert.Contains("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", head, StringComparison.Ordinal);
		_Reading = new(() => ReadAll(counts)) { IsBackground = true, Name = "test page" };
		_Reading.Start();
	}

	/// <summary>The binary messages that count.</summary>
	public SemaphoreSlim Received { get; } = new(0);

	/// <summary>All messages with text.</summary>
	public SemaphoreSlim Replies { get; } = new(0);

	/// <summary>The last text.</summary>
	public volatile string Text = string.Empty;

	/// <summary>The start of the last binary message that counts.</summary>
	public byte[] Last { get; } = new byte[1024];

	public void Send(string text) => Send(Encoding.UTF8.GetBytes(text), isText: true);

	public void Send(ReadOnlySpan<byte> message, bool isText = false)
	{
		var at = 2;
		_Outgoing[0] = (byte)(isText ? 0x81 : 0x82);
		if (message.Length < 126)
		{
			_Outgoing[1] = (byte)(0x80 | message.Length);
		}
		else
		{
			_Outgoing[1] = 0x80 | 126;
			BinaryPrimitives.WriteUInt16BigEndian(_Outgoing.AsSpan(2), checked((ushort)message.Length));
			at = 4;
		}

		ReadOnlySpan<byte> mask = [0x12, 0x34, 0x56, 0x78];
		mask.CopyTo(_Outgoing.AsSpan(at));
		at += mask.Length;
		for (var index = 0; index < message.Length; index++)
		{
			_Outgoing[at + index] = (byte)(message[index] ^ mask[index % mask.Length]);
		}

		_Socket.Send(_Outgoing.AsSpan(0, at + message.Length));
	}

	private void ReadAll(Filter counts)
	{
		try
		{
			while (true)
			{
				var head = Read(2);
				var kind = head[0] & 0x0F;
				var length = (head[1] & 0x7F) switch
				{
					126 => BinaryPrimitives.ReadUInt16BigEndian(Read(2)),
					127 => checked((int)BinaryPrimitives.ReadUInt64BigEndian(Read(8))),
					var small => small,
				};
				var message = Read(length);
				switch (kind)
				{
					case 1:
						Text = Encoding.UTF8.GetString(message);
						Replies.Release();
						break;
					case 2 when counts(message):
						message[..Math.Min(message.Length, Last.Length)].CopyTo(Last);
						Received.Release();
						break;
					case 8:
						return;
				}
			}
		}
		catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
		{
			// The test is over.
		}
	}

	private ReadOnlySpan<byte> Read(int length)
	{
		for (var read = 0; read < length;)
		{
			var more = _Socket.Receive(_Incoming.AsSpan(read, length - read));
			if (more == 0)
			{
				throw new SocketException((int)SocketError.ConnectionReset);
			}

			read += more;
		}

		return _Incoming.AsSpan(0, length);
	}

	public void Dispose()
	{
		_Socket.Dispose();
		_Reading.Join();
	}
}