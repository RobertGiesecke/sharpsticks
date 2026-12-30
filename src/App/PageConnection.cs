using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace SharpSticks.App;

/// <summary>How long a <see cref="PageConnection"/> waits for the browser.</summary>
internal sealed record PageTimes
{
	/// <summary>Between two requests. Browsers keep a connection open for the next one.</summary>
	public TimeSpan Idle { get; init; } = TimeSpan.FromMinutes(2);

	/// <summary>For a whole request without its body, from its first byte.</summary>
	public TimeSpan Head { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>For the next piece of a body, or until the browser takes a piece of an answer.</summary>
	public TimeSpan Piece { get; init; } = TimeSpan.FromSeconds(30);

	/// <summary>Until a page that has a WebSocket has said who it is. After that it may say nothing for hours.</summary>
	public TimeSpan Hello { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>For the browser to take the last answer and to close. With a WebSocket too.</summary>
	public TimeSpan Leave { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>Measures all of these.</summary>
	public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>
/// The part of HTTP/1.1 that a browser needs for the editor: requests one after the other, bodies with a known length, and the
/// change to a WebSocket. HttpListener does all of this too, but its WebSocket makes garbage with every message, and it doesn't
/// give its connection to another one.
/// </summary>
/// <remarks>What isn't plainly right is refused. Who may ask for what is not decided here, see <see cref="EditorServer"/>.</remarks>
internal sealed class PageConnection(PageGuest guest, PageTimes times) : IDisposable
{
	/// <summary>The most that a request may have in front of its body. The cookies of everything else on "localhost" are in it too.</summary>
	internal const int MaxHead = 32 * 1024;

	/// <summary>Browsers send about twenty lines.</summary>
	internal const int MaxHeaders = 100;

	private static readonly SearchValues<char> _NameChars =
		SearchValues.Create("!#$%&'*+-.^_`|~0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

	private readonly NetworkStream _Stream = new(guest.Socket, ownsSocket: true);
	private readonly CancellationTokenSource _Limit = new(Timeout.InfiniteTimeSpan, times.Clock);
	private readonly List<(string Name, string Value)> _Headers = [];

	// What has come and is not used yet is from _Start to _End. Empty until something comes: many can connect and say nothing.
	private byte[] _Buffer = [];
	private int _Start;
	private int _End;
	private long _BodyLeft;
	private bool _HasAsked;
	private bool _IsLast;
	private bool _IsWebSocket;

	public string Method { get; private set; } = string.Empty;

	/// <summary>As it was sent, without what is behind the question mark.</summary>
	public string Path { get; private set; } = string.Empty;

	public long ContentLength { get; private set; }

	/// <summary>A header of the request. One that came more than once has all its values, with commas. Null without it.</summary>
	public string? this[string name]
	{
		get
		{
			string[] values = [.._Headers.Where(header => header.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(static header => header.Value)];
			return values.Length == 0 ? null : string.Join(", ", values);
		}
	}

	/// <summary>Headers for the answer to this request.</summary>
	public Dictionary<string, string> Answer { get; } = [];

	public void Dispose()
	{
		_Stream.Dispose();
		_Limit.Dispose();
	}

	/// <summary>Waits for the next request.</summary>
	/// <returns>False if there is none anymore.</returns>
	/// <exception cref="OperationCanceledException">The browser takes too long.</exception>
	/// <exception cref="SocketException">The browser went away.</exception>
	public async Task<bool> NextAsync()
	{
		if (_IsWebSocket)
		{
			return false;
		}

		if (_IsLast)
		{
			await LeaveAsync().ConfigureAwait(false);
			return false;
		}

		_Buffer.AsSpan(_Start, _End - _Start).CopyTo(_Buffer);
		_End -= _Start;
		_Start = 0;
		// Who has not asked for anything yet has no reason to wait.
		_Limit.CancelAfter(_End == 0 && _HasAsked ? times.Idle : times.Head);
		if (_Buffer.Length == 0)
		{
			// Takes nothing, but ends only when there is something.
			await guest.Socket.ReceiveAsync(Memory<byte>.Empty, _Limit.Token).ConfigureAwait(false);
			_Buffer = new byte[MaxHead];
		}

		var searched = 0;
		int length;
		while ((length = _Buffer.AsSpan(searched, _End - searched).IndexOf("\r\n\r\n"u8)) < 0)
		{
			if (_End == _Buffer.Length)
			{
				return await RefuseUnreadAsync(HttpStatusCode.RequestHeaderFieldsTooLarge).ConfigureAwait(false);
			}

			// Every method starts with a letter. Something else than HTTP, such as TLS, may never send the end of a head.
			if (_End > 0 && !char.IsAsciiLetter((char)_Buffer[0]))
			{
				return await RefuseUnreadAsync(HttpStatusCode.BadRequest).ConfigureAwait(false);
			}

			searched = Math.Max(0, _End - 3);
			var read = await guest.Socket.ReceiveAsync(_Buffer.AsMemory(_End), _Limit.Token).ConfigureAwait(false);
			if (read == 0)
			{
				return false;
			}

			guest.Use();
			if (_End == 0)
			{
				_Limit.CancelAfter(times.Head);
			}

			_End += read;
		}

		length += searched;
		_Limit.CancelAfter(Timeout.InfiniteTimeSpan);
		_HasAsked = true;
		_Start = length + 4;
		return Read(Encoding.Latin1.GetString(_Buffer, 0, length)) is not { } problem
		       || await RefuseUnreadAsync(problem).ConfigureAwait(false);
	}

	/// <summary>Refuses a request that can't be read, so nobody knows where the next one starts.</summary>
	private async Task<bool> RefuseUnreadAsync(HttpStatusCode status)
	{
		Method = string.Empty;
		Answer.Clear();
		_BodyLeft = 0;
		_IsLast = true;
		await AnswerAsync(status).ConfigureAwait(false);
		await LeaveAsync().ConfigureAwait(false);
		return false;
	}

	/// <returns>What is wrong with the request.</returns>
	private HttpStatusCode? Read(string head)
	{
		_Headers.Clear();
		Answer.Clear();
		(Method, Path, ContentLength, _BodyLeft) = (string.Empty, string.Empty, 0, 0);
		var lines = head.Split("\r\n", MaxHeaders + 2);
		if (lines.Length > MaxHeaders + 1)
		{
			return HttpStatusCode.RequestHeaderFieldsTooLarge;
		}

		if (lines.Any(static line => line.Any(IsControl)))
		{
			return HttpStatusCode.BadRequest;
		}

		if (lines[0].Split(' ') is not [{ Length: > 0 } method, ['/', ..] target, var version])
		{
			return HttpStatusCode.BadRequest;
		}

		if (version != "HTTP/1.1")
		{
			return version.StartsWith("HTTP/", StringComparison.Ordinal) ? HttpStatusCode.HttpVersionNotSupported : HttpStatusCode.BadRequest;
		}

		(Method, Path) = (method, target.Split('?')[0]);
		var plain = Uri.UnescapeDataString(Path);
		if (plain.Any(char.IsControl) || HasBrokenEscape(Path))
		{
			return HttpStatusCode.BadRequest;
		}

		if (LeadsOut(plain))
		{
			return HttpStatusCode.Forbidden;
		}

		foreach (var line in lines.AsSpan(1))
		{
			var colon = line.IndexOf(':');
			// Also a space in front of the colon, or a line that goes on with the one before it: two programs could read them in two ways.
			if (colon <= 0 || line.AsSpan(0, colon).ContainsAnyExcept(_NameChars))
			{
				return HttpStatusCode.BadRequest;
			}

			var (name, value) = (line[..colon], line[(colon + 1)..].Trim(' ', '\t'));
			_Headers.Add((name, value));
		}

		if (_Headers.Count(static header => header.Name.Equals("Host", StringComparison.OrdinalIgnoreCase)) != 1)
		{
			return HttpStatusCode.BadRequest;
		}

		if (this["Transfer-Encoding"] is not null)
		{
			return HttpStatusCode.LengthRequired;
		}

		if (this["Content-Length"] is { } text)
		{
			if (!long.TryParse(text, NumberStyles.None, null, out var length))
			{
				return HttpStatusCode.BadRequest;
			}

			(ContentLength, _BodyLeft) = (length, length);
		}
		else if (Method is "POST" or "PUT")
		{
			return HttpStatusCode.LengthRequired;
		}

		_IsLast = Has("Connection", "close");
		return null;
	}

	// Each byte is one letter here. Those from 80 on are parts of others in UTF-8, as in the cookie of another program on this PC.
	private static bool IsControl(char letter) => letter is < ' ' and not '\t' or '\x7f';

	/// <summary>It goes up further than it went down. Browsers never ask for such a path, they work it out before.</summary>
	private static bool LeadsOut(string path)
	{
		var depth = 0;
		foreach (var part in path.Split('/', '\\'))
		{
			depth += part switch { ".." => -1, "" or "." => 0, _ => 1 };
			if (depth < 0)
			{
				return true;
			}
		}

		return false;
	}

	private static bool HasBrokenEscape(string path)
	{
		for (var at = -1; (at = path.IndexOf('%', at + 1)) >= 0;)
		{
			if (at + 2 >= path.Length || !char.IsAsciiHexDigit(path[at + 1]) || !char.IsAsciiHexDigit(path[at + 2]))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>One of the values of the header is this one.</summary>
	private bool Has(string header, string value) =>
		this[header] is { } values && values.Split(',').Any(one => one.Trim().Equals(value, StringComparison.OrdinalIgnoreCase));

	/// <summary>The body of this request. It ends where the body does.</summary>
	public Stream Body => new BodyStream(this);

	private async ValueTask<int> ReadBodyAsync(Memory<byte> into)
	{
		if (_BodyLeft == 0 || into.Length == 0)
		{
			return 0;
		}

		if (_BodyLeft == ContentLength && Has("Expect", "100-continue"))
		{
			await SendAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray()).ConfigureAwait(false);
		}

		into = into[..(int)Math.Min(into.Length, _BodyLeft)];
		int read;
		if (_End > _Start)
		{
			read = Math.Min(into.Length, _End - _Start);
			_Buffer.AsMemory(_Start, read).CopyTo(into);
			_Start += read;
		}
		else
		{
			_Limit.CancelAfter(times.Piece);
			read = await guest.Socket.ReceiveAsync(into, _Limit.Token).ConfigureAwait(false);
			guest.Use();
			_Limit.CancelAfter(Timeout.InfiniteTimeSpan);
		}

		_BodyLeft -= read;
		return read;
	}

	/// <summary>Refuses somebody who may not ask, and ends the connection. One that stays open would take the place of another.</summary>
	public Task RefuseAsync()
	{
		_IsLast = true;
		return AnswerAsync(HttpStatusCode.Forbidden);
	}

	/// <summary>Answers this request. After one whose body wasn't read, the connection ends.</summary>
	/// <param name="status">The number of the answer.</param>
	/// <param name="body">Sent from its start. Only its length is, if the browser asks only for the head.</param>
	public async Task AnswerAsync(HttpStatusCode status, Stream? body = null)
	{
		_IsLast |= _BodyLeft > 0;
		var head = new StringBuilder($"HTTP/1.1 {(int)status} {status}\r\nDate: {DateTime.UtcNow:R}\r\nContent-Length: {body?.Length ?? 0}\r\n");
		foreach (var (name, value) in Answer)
		{
			head.Append(name).Append(": ").Append(value).Append("\r\n");
		}

		head.Append(_IsLast ? "Connection: close\r\n\r\n" : "\r\n");
		var block = ArrayPool<byte>.Shared.Rent(Math.Max(64 * 1024, head.Length));
		try
		{
			var filled = Encoding.ASCII.GetBytes(head.ToString(), block);
			for (var left = Method == "HEAD" ? 0 : body?.Length ?? 0; left > 0;)
			{
				if (filled == block.Length)
				{
					await SendAsync(block).ConfigureAwait(false);
					filled = 0;
				}

				var read = await body!.ReadAsync(block.AsMemory(filled, (int)Math.Min(left, block.Length - filled))).ConfigureAwait(false);
				if (read == 0)
				{
					throw new EndOfStreamException("The file became shorter.");
				}

				filled += read;
				left -= read;
			}

			await SendAsync(block.AsMemory(0, filled)).ConfigureAwait(false);
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(block);
		}
	}

	private async Task SendAsync(ReadOnlyMemory<byte> bytes)
	{
		_Limit.CancelAfter(times.Piece);
		await _Stream.WriteAsync(bytes, _Limit.Token).ConfigureAwait(false);
		guest.Use();
		_Limit.CancelAfter(Timeout.InfiniteTimeSpan);
	}

	/// <summary>
	/// Closing while the browser still sends would throw away the answer that it hasn't read. So it is told that nothing more
	/// comes, and what it sends goes nowhere until it closes too.
	/// </summary>
	private async Task LeaveAsync()
	{
		guest.Socket.Shutdown(SocketShutdown.Send);
		_Limit.CancelAfter(times.Leave);
		while (await guest.Socket.ReceiveAsync(_Buffer.AsMemory(), _Limit.Token).ConfigureAwait(false) > 0)
		{
		}
	}

	/// <summary>The browser asks to go on with a WebSocket, in the one way that all of them do.</summary>
	public bool IsWebSocketRequest =>
		Method == "GET" && ContentLength == 0 && _Start == _End
		&& Has("Connection", "Upgrade") && Has("Upgrade", "websocket") && this["Sec-WebSocket-Version"] == "13"
		&& this["Sec-WebSocket-Key"] is { Length: 24 } key && Convert.TryFromBase64String(key, stackalloc byte[18], out var length) && length == 16;

	/// <summary>Goes on with a WebSocket. Nothing here limits its time anymore.</summary>
	public async Task<WebSocket> AcceptWebSocketAsync()
	{
		// RFC 6455 asks for SHA-1 here. It protects nothing.
#pragma warning disable CA5350
		var accepted = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(this["Sec-WebSocket-Key"] + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
#pragma warning restore CA5350
		_IsWebSocket = true;
		// An open page stays for hours and doesn't need it anymore.
		(_Buffer, _Start, _End) = ([], 0, 0);
		await SendAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accepted}\r\n\r\n")).ConfigureAwait(false);
		return WebSocket.CreateFromStream(_Stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = WebSocket.DefaultKeepAliveInterval });
	}

	private sealed class BodyStream(PageConnection connection) : Stream
	{
		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => connection.ReadBodyAsync(buffer);
		public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => connection.ReadBodyAsync(buffer.AsMemory(offset, count)).AsTask();
		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Flush() { }
	}
}