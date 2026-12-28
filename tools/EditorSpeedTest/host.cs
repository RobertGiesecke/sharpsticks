// Serves a published editor and sends made-up telemetry, for the speed test only.
// dotnet run host.cs -- <wwwroot> [port]
using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;

var root = Path.GetFullPath(args[0]);
var port = args.Length > 1 ? int.Parse(args[1]) : 8124;
long bytesSent = 0;
long requests = 0;

using var listener = new HttpListener();
listener.Prefixes.Add($"http://localhost:{port}/");
listener.Start();
Console.WriteLine($"Serving {root} on http://localhost:{port}/");

while (true)
{
	var context = await listener.GetContextAsync();
	_ = Task.Run(() => HandleAsync(context));
}

async Task HandleAsync(HttpListenerContext context)
{
	try
	{
		var path = context.Request.Url!.AbsolutePath;
		if (path == "/ws" && context.Request.IsWebSocketRequest)
		{
			await TelemetryAsync((await context.AcceptWebSocketAsync(null)).WebSocket);
			return;
		}

		if (path == "/__stats")
		{
			var text = $"{{\"bytes\":{Interlocked.Exchange(ref bytesSent, 0)},\"requests\":{Interlocked.Exchange(ref requests, 0)}}}";
			await SendAsync(context, System.Text.Encoding.UTF8.GetBytes(text), "application/json", null, count: false);
			return;
		}

		var file = Path.GetFullPath(Path.Combine(root, path.TrimStart('/')));
		if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
		{
			file = Path.Combine(root, "index.html");
		}

		string? encoding = null;
		var type = ContentType(file);
		if ((context.Request.Headers["Accept-Encoding"] ?? string.Empty).Contains("br") && File.Exists(file + ".br"))
		{
			file += ".br";
			encoding = "br";
		}

		await SendAsync(context, await File.ReadAllBytesAsync(file), type, encoding, count: true);
	}
	catch (Exception exception)
	{
		Console.Error.WriteLine(exception.Message);
		context.Response.Abort();
	}
}

async Task SendAsync(HttpListenerContext context, byte[] body, string type, string? encoding, bool count)
{
	context.Response.ContentType = type;
	context.Response.Headers["Cache-Control"] = "no-store";
	if (encoding is not null)
	{
		context.Response.Headers["Content-Encoding"] = encoding;
	}

	context.Response.ContentLength64 = body.Length;
	await context.Response.OutputStream.WriteAsync(body);
	context.Response.Close();
	if (count)
	{
		Interlocked.Add(ref bytesSent, body.Length);
		Interlocked.Increment(ref requests);
	}
}

static string ContentType(string file) => Path.GetExtension(file) switch
{
	".html" => "text/html; charset=utf-8",
	".js" or ".mjs" => "text/javascript",
	".css" => "text/css",
	".json" => "application/json",
	".wasm" => "application/wasm",
	".png" => "image/png",
	".ico" => "image/x-icon",
	_ => "application/octet-stream",
};

// The message of the library design, section 7, at 60 Hz for the subscribed routes.
static async Task TelemetryAsync(WebSocket socket)
{
	var buffer = new byte[64 * 1024];
	var first = await socket.ReceiveAsync(buffer, CancellationToken.None);
	using var subscribe = JsonDocument.Parse(buffer.AsMemory(0, first.Count));
	var routes = subscribe.RootElement.GetProperty("routes").EnumerateArray().Select(static route => route.GetString()!).ToArray();
	var hz = subscribe.RootElement.TryGetProperty("maxHz", out var maxHz) ? maxHz.GetInt32() : 60;
	Console.WriteLine($"Telemetry for {routes.Length} routes at {hz} Hz");

	var output = new ArrayBufferWriter<byte>(64 * 1024);
	var clock = Stopwatch.StartNew();
	var period = TimeSpan.FromSeconds(1.0 / hz);
	var next = clock.Elapsed;
	try
	{
		while (socket.State == WebSocketState.Open)
		{
			// Sleeping alone is too coarse on Windows for an even 60 Hz.
			while (clock.Elapsed < next)
			{
				if (next - clock.Elapsed > TimeSpan.FromMilliseconds(3))
				{
					Thread.Sleep(1);
				}
				else
				{
					Thread.SpinWait(50);
				}
			}

			next += period;
			var t = clock.Elapsed.TotalSeconds;
			output.Clear();
			using (var json = new Utf8JsonWriter(output))
			{
				json.WriteStartObject();
				json.WriteString("type", "telemetry");
				json.WriteNumber("revision", 1);
				json.WriteNumber("t", Math.Round(t * 1000.0, 1));
				json.WriteString("layer", "main");
				json.WriteStartArray("routes");
				for (var index = 0; index < routes.Length; index++)
				{
					var value = Math.Round(Math.Sin(t * (0.5 + index % 7 * 0.2) + index), 4);
					json.WriteStartObject();
					json.WriteString("route", routes[index]);
					json.WriteBoolean("active", true);
					json.WriteBoolean("available", true);
					json.WriteNumber("raw", (int)((value + 1.0) * 32767.5));
					json.WriteNumber("rawMin", 0);
					json.WriteNumber("rawMax", 65535);
					json.WriteNumber("normalized", value);
					json.WriteNumber("scaled", value);
					json.WriteNumber("modified", value);
					json.WriteNumber("output", value);
					json.WriteNull("blend");
					json.WriteEndObject();
				}

				json.WriteEndArray();
				json.WriteEndObject();
			}

			await socket.SendAsync(output.WrittenMemory, WebSocketMessageType.Text, true, CancellationToken.None);
		}
	}
	catch (WebSocketException)
	{
	}

	Console.WriteLine("Telemetry ended");
}
