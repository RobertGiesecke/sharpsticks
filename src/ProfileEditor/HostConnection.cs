using System.Buffers;
using System.Net.WebSockets;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The host refused a request.</summary>
public sealed class HostException(string code, string message) : Exception(message)
{
	public string Code { get; } = code;
}

/// <summary>The WebSocket to the tray app: one reply per request, matched by id.</summary>
public sealed class HostConnection : IAsyncDisposable
{
	private readonly ClientWebSocket _Socket = new();
	private readonly CancellationTokenSource _Stop = new();
	private readonly Dictionary<long, TaskCompletionSource<JsonElement>> _Pending = new();
	private readonly Dictionary<string, List<Action<JsonElement>>> _Listeners = new();
	private long _NextId;

	/// <summary>
	/// Listens to events of one type from the host, such as "telemetry". The message is only valid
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

	private sealed class Listener(List<Action<JsonElement>> list, Action<JsonElement> handler) : IDisposable
	{
		public void Dispose() => list.Remove(handler);
	}

	/// <summary>The connection ended; with the reason if it wasn't asked for.</summary>
	public event Action<string?>? Closed;

	/// <returns>The reply to hello.</returns>
	public async Task<JsonElement> ConnectAsync(Uri endpoint, string token)
	{
		await _Socket.ConnectAsync(endpoint, _Stop.Token);
		_ = ReceiveAsync();
		return await AskAsync("hello", json =>
		{
			json.WriteNumber("protocol", EditorSession.ProtocolVersion);
			json.WriteString("token", token);
		});
	}

	/// <exception cref="HostException">The host answered with an error.</exception>
	public async Task<JsonElement> AskAsync(string type, Action<Utf8JsonWriter>? write = null)
	{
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
		await _Socket.SendAsync(buffer.WrittenMemory, WebSocketMessageType.Text, true, _Stop.Token);
		return await reply.Task;
	}

	private async Task ReceiveAsync()
	{
		string? reason = null;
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
					result = await _Socket.ReceiveAsync(buffer.AsMemory(), _Stop.Token);
					message.Write(buffer, 0, result.Count);
				} while (!result.EndOfMessage);

				if (result.MessageType == WebSocketMessageType.Close)
				{
					reason = "SharpSticks closed the connection.";
					break;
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
						root.GetProperty("code").GetString()!, root.GetProperty("message").GetString()!));
				}
				else
				{
					pending.SetResult(root.Clone());
				}
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception exception) when (exception is WebSocketException or JsonException)
		{
			reason = "The connection to SharpSticks was lost.";
		}

		foreach (var pending in _Pending.Values)
		{
			pending.TrySetException(new HostException("connection.closed", reason ?? "The connection was closed."));
		}

		_Pending.Clear();
		Closed?.Invoke(reason);
	}

	public async ValueTask DisposeAsync()
	{
		await _Stop.CancelAsync();
		_Socket.Dispose();
	}
}
