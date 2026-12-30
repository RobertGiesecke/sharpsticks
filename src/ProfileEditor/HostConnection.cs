using System.Buffers;
using System.Net.WebSockets;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The host refused a request.</summary>
public sealed class HostException(string code, string message, JsonElement? details = null) : Exception(message)
{
	public string Code { get; } = code;

	/// <summary>The whole answer. Some errors say more, such as where something is still used.</summary>
	public JsonElement? Details { get; } = details;
}

/// <summary>The WebSocket to the tray app: one reply per request, matched by id.</summary>
/// <param name="open">Opens the socket in another way than over the network.</param>
/// <param name="clock">For the wait before it connects again.</param>
public sealed class HostConnection(Func<Uri, CancellationToken, Task<WebSocket>>? open = null, TimeProvider? clock = null) : IAsyncDisposable
{
	private WebSocket? _Socket;
	private readonly CancellationTokenSource _Stop = new();
	private readonly Dictionary<long, TaskCompletionSource<JsonElement>> _Pending = new();
	private readonly Dictionary<string, List<Action<JsonElement>>> _Listeners = new();
	private long _NextId;

	/// <summary>
	/// Listens to events of one type from the host, such as "events.dropped". The message is only valid
	/// during the call: copy what you keep. Dispose the result to stop listening.
	/// </summary>
	public IDisposable On(string type, Action<JsonElement> handler)
	{
		if (!_Listeners.TryGetValue(type, out var list))
		{
			_Listeners[type] = list = [];
		}

		list.Add(handler);
		return new Listener(list, handler);
	}

	/// <summary>
	/// Gets the messages with live values, see <see cref="LiveMessage"/>. There are many of them each second, so they aren't
	/// JSON. Each is only valid during the call.
	/// </summary>
	public event TelemetrySink? LiveReceived;

	private sealed class Listener(List<Action<JsonElement>> list, Action<JsonElement> handler) : IDisposable
	{
		public void Dispose() => list.Remove(handler);
	}

	/// <summary>The code of a <see cref="HostException"/> for a request that got no answer because of the connection.</summary>
	public const string ClosedCode = "connection.closed";

	/// <summary>How long it waits before each new attempt to connect.</summary>
	private static readonly TimeSpan _TryAgainAfter = TimeSpan.FromSeconds(2);

	private const string LostText = "The connection to SharpSticks is lost.";

	/// <summary>The app doesn't answer, and this tries again and again to reach it.</summary>
	public bool IsLost { get; private set; }

	/// <summary><see cref="IsLost"/> is another one. After a loss the app knows nothing of this page: not what it shows, not what it listens to.</summary>
	public event Action? LostChanged;

	/// <summary>The app is there again, but it doesn't take this page. It won't be tried again.</summary>
	public event Action<HostException>? Refused;

	/// <summary>What the app wants to see from this page. Another one is used the next time it connects.</summary>
	public string Token { get; set; } = string.Empty;

	/// <returns>The reply to hello.</returns>
	public async Task<JsonElement> ConnectAsync(Uri endpoint, string token)
	{
		Token = token;
		var hello = await OpenAsync(endpoint);
		_Again = () => OpenAsync(endpoint);
		return hello;
	}

	/// <summary>Null until the app has taken this page once.</summary>
	private Func<Task<JsonElement>>? _Again;

	private async Task<JsonElement> OpenAsync(Uri endpoint)
	{
		// One that was closed can't be opened again.
		_Socket?.Dispose();
		var socket = _Socket = await (open ?? DialAsync)(endpoint, _Stop.Token);
		_ = ReceiveAsync(socket);
		return await SendAsync("hello", json =>
		{
			json.WriteNumber("protocol", EditorSession.ProtocolVersion);
			json.WriteString("token", Token);
		});
	}

	private static async Task<WebSocket> DialAsync(Uri endpoint, CancellationToken cancellation)
	{
		var socket = new ClientWebSocket();
		try
		{
			await socket.ConnectAsync(endpoint, cancellation);
			return socket;
		}
		catch
		{
			socket.Dispose();
			throw;
		}
	}

	private async Task ReconnectAsync()
	{
		IsLost = true;
		LostChanged?.Invoke();
		while (!_Stop.IsCancellationRequested)
		{
			try
			{
				await Task.Delay(_TryAgainAfter, clock ?? TimeProvider.System, _Stop.Token);
				await _Again!();
			}
			catch (HostException exception) when (exception.Code != ClosedCode)
			{
				Refused?.Invoke(exception);
				return;
			}
			catch (Exception exception) when (exception is HostException or WebSocketException or OperationCanceledException or ObjectDisposedException)
			{
				continue;
			}

			// It can be gone again already. Nobody else tries again while this is lost.
			if (_Socket?.State == WebSocketState.Open)
			{
				IsLost = false;
				LostChanged?.Invoke();
				return;
			}
		}
	}

	/// <exception cref="HostException">The host answered with an error, or it can't be reached.</exception>
	public Task<JsonElement> AskAsync(string type, Action<Utf8JsonWriter>? write = null) =>
		IsLost ? Task.FromException<JsonElement>(new HostException(ClosedCode, LostText)) : SendAsync(type, write);

	private async Task<JsonElement> SendAsync(string type, Action<Utf8JsonWriter>? write)
	{
		if (_Socket is not { } socket)
		{
			throw new HostException(ClosedCode, LostText);
		}

		var id = ++_NextId;
		var buffer = new ArrayBufferWriter<byte>();
		using (var json = new Utf8JsonWriter(buffer))
		{
			json.WriteStartObject();
			json.WriteString("type", type);
			json.WriteNumber("id", id);
			write?.Invoke(json);
			json.WriteEndObject();
		}

		var reply = new TaskCompletionSource<JsonElement>();
		_Pending[id] = reply;
		try
		{
			await socket.SendAsync(buffer.WrittenMemory, WebSocketMessageType.Text, true, _Stop.Token);
		}
		catch (Exception exception) when (exception is WebSocketException or InvalidOperationException && !_Stop.IsCancellationRequested)
		{
			// It has just closed, which the receiving side finds out by itself.
			_Pending.Remove(id);
			throw new HostException(ClosedCode, LostText);
		}

		return await reply.Task;
	}

	private async Task ReceiveAsync(WebSocket socket)
	{
		try
		{
			var buffer = new byte[64 * 1024];
			using var message = new MemoryStream();
			while (true)
			{
				message.SetLength(0);
				ValueWebSocketReceiveResult result;
				do
				{
					result = await socket.ReceiveAsync(buffer.AsMemory(), _Stop.Token);
					message.Write(buffer, 0, result.Count);
				} while (!result.EndOfMessage);

				if (result.MessageType == WebSocketMessageType.Close)
				{
					break;
				}

				if (result.MessageType == WebSocketMessageType.Binary)
				{
					LiveReceived?.Invoke(message.GetBuffer().AsSpan(0, (int)message.Length));
					continue;
				}

				using var document = JsonDocument.Parse(message.GetBuffer().AsMemory(0, (int)message.Length));
				var root = document.RootElement;
				if (!root.TryGetProperty("id", out var idElement) || !_Pending.Remove(idElement.GetInt64(), out var pending))
				{
					if (root.TryGetProperty("type", out var type) && _Listeners.TryGetValue(type.GetString() ?? string.Empty, out var listeners))
					{
						// A copy, because a handler may stop listening.
						foreach (var listener in listeners.ToArray())
						{
							listener(root);
						}
					}

					continue;
				}

				if (root.GetProperty("type").GetString() == "error")
				{
					pending.SetException(new HostException(
						root.GetProperty("code").GetString()!, root.GetProperty("message").GetString()!, root.Clone()));
				}
				else
				{
					pending.SetResult(root.Clone());
				}
			}
		}
		catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or WebSocketException or JsonException)
		{
		}

		// The state first: who gets no answer may ask again at once.
		var isNew = _Again is not null && !IsLost && !_Stop.IsCancellationRequested;
		IsLost |= isNew;
		var waiting = _Pending.Values.ToArray();
		_Pending.Clear();
		foreach (var pending in waiting)
		{
			pending.TrySetException(new HostException(ClosedCode, LostText));
		}

		if (isNew)
		{
			_ = ReconnectAsync();
		}
	}

	public async ValueTask DisposeAsync()
	{
		await _Stop.CancelAsync();
		_Socket?.Dispose();
	}
}
