using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SharpSticks.App;

/// <summary>
/// Serves the editor page to a browser on this PC and answers it over a WebSocket. HttpListener
/// instead of Kestrel keeps the exe small. Without an address, there are a new port and a new key for this run.
/// </summary>
internal sealed class EditorServer(string root, IProfileStore store, IProfileControl? control = null, EditorServices? services = null, PictureFiles? pictures = null, EditorAddress? address = null)
	: IDisposable
{
	private readonly string _Root = Path.GetFullPath(root);
	private readonly EditorAddress _Address = address ?? new();

	// One for all connections: the open editors find each other through it.
	private readonly EditorServices _Services = services ?? new();
	private readonly Lock _Gate = new();
	private HttpListener? _Listener;
	private int _Port;

	/// <summary>Next to the exe; another folder helps while working on the page.</summary>
	public static string DefaultRoot =>
		Environment.GetEnvironmentVariable("SHARPSTICKS_EDITOR") is { Length: > 0 } folder
			? folder
			: Path.Combine(AppContext.BaseDirectory, "editor");

	/// <summary>False when the exe was published without the page.</summary>
	public bool IsAvailable => File.Exists(Path.Combine(_Root, "index.html"));

	private string Authority => $"localhost:{_Port}";

	/// <summary>The token is behind the #, which browsers send to no server and put in no Referer.</summary>
	public string Url => $"http://{Authority}/#token={_Address.Current}";

	/// <summary>Where the package files go that the page sends. Without it, it can't send any.</summary>
	public SentPackages? Packages { get; init; }

	/// <summary>Called each time it has begun to listen.</summary>
	public Action? Started { get; init; }

	/// <summary>Starts listening if it doesn't yet.</summary>
	public void Start()
	{
		lock (_Gate)
		{
			if (_Listener is not null)
			{
				return;
			}

			(_Listener, _Port) = Listen();
			Packages?.RemoveOld();
			_ = AcceptAsync(_Listener);
		}

		Started?.Invoke();
	}

	/// <param name="page">A page of the editor that belongs to no profile, such as <see cref="SettingsPage"/>.</param>
	public void Open(string? page = null)
	{
		Start();
		using var _ = Process.Start(new ProcessStartInfo(page is null ? Url : $"{Url}&page={page}") { UseShellExecute = true });
	}

	public const string SettingsPage = "settings";

	public void Dispose()
	{
		lock (_Gate)
		{
			_Listener?.Close();
			_Listener = null;
		}
	}

	/// <summary>
	/// Starts listening if the editor was opened here before, so that a bookmark or the installed editor finds it although
	/// nobody has used the icon yet.
	/// </summary>
	public void StartIfKnown()
	{
		if (!IsAvailable || _Address.Port == 0)
		{
			return;
		}

		try
		{
			Start();
		}
		catch (HttpListenerException)
		{
			// Opening it from the icon tries again.
		}
	}

	// Below those that Windows and Linux hand out by themselves, so that no program gets this one by chance.
	private const int FirstPort = 20000;
	private const int LastPort = 32767;

	private (HttpListener Listener, int Port) Listen()
	{
		if (_Address.Port is > 0 and var kept)
		{
			// While another program has it, a free one does for this run.
			if (!IsInUse(kept) && TryListen(kept) is { } listener)
			{
				return (listener, kept);
			}
		}
		else if (_Address.IsKept)
		{
			for (var attempt = 0; attempt < 20; attempt++)
			{
				var port = Random.Shared.Next(FirstPort, LastPort + 1);
				if (!IsInUse(port) && TryListen(port) is { } listener)
				{
					_Address.KeepPort(port);
					return (listener, port);
				}
			}
		}

		for (var attempt = 0;; attempt++)
		{
			var port = FreePort();
			// Another program can take the port in between.
			if (TryListen(port, isLast: attempt == 5) is { } listener)
			{
				return (listener, port);
			}
		}
	}

	/// <returns>Null if the port can't be used.</returns>
	private static HttpListener? TryListen(int port, bool isLast = false)
	{
		var listener = new HttpListener();
		// "localhost" needs neither administrator rights nor a URL reservation on Windows.
		listener.Prefixes.Add($"http://localhost:{port}/");
		try
		{
			listener.Start();
			return listener;
		}
		catch (HttpListenerException) when (!isLast)
		{
			listener.Close();
			return null;
		}
	}

	/// <summary>Windows lets two programs listen on one port if they do it in different ways, and only one of them is asked then.</summary>
	private static bool IsInUse(int port)
	{
		try
		{
			return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(listener => listener.Port == port);
		}
		catch (NetworkInformationException)
		{
			return false;
		}
	}

	private static int FreePort()
	{
		using var probe = new TcpListener(IPAddress.Loopback, 0);
		probe.Start();
		return ((IPEndPoint)probe.LocalEndpoint).Port;
	}

	private async Task AcceptAsync(HttpListener listener)
	{
		while (listener.IsListening)
		{
			HttpListenerContext context;
			try
			{
				context = await listener.GetContextAsync().ConfigureAwait(false);
			}
			catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
			{
				return;
			}

			_ = Task.Run(() => HandleAsync(context));
		}
	}

	private async Task HandleAsync(HttpListenerContext context)
	{
		try
		{
			var request = context.Request;

			// A page from elsewhere can make the browser call this port under another name (DNS rebinding).
			if (!string.Equals(request.Headers["Host"], Authority, StringComparison.OrdinalIgnoreCase))
			{
				Refuse(context, HttpStatusCode.Forbidden);
				return;
			}

			if (request.Url!.AbsolutePath == "/ws")
			{
				// Browsers always send Origin with a WebSocket, so a missing one is not a browser.
				if (!request.IsWebSocketRequest || request.Headers["Origin"] != $"http://{Authority}")
				{
					Refuse(context, HttpStatusCode.Forbidden);
					return;
				}

				var socket = (await context.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket;
				using (socket)
				{
					await TalkAsync(socket).ConfigureAwait(false);
				}

				return;
			}

			if (request.Url.AbsolutePath == PicturesPath || request.Url.AbsolutePath.StartsWith(PicturesPath + "/", StringComparison.Ordinal))
			{
				await HandlePictureAsync(context).ConfigureAwait(false);
				return;
			}

			if (request.Url.AbsolutePath == PackagesPath)
			{
				await HandlePackageAsync(context).ConfigureAwait(false);
				return;
			}

			if (request.HttpMethod is not ("GET" or "HEAD"))
			{
				Refuse(context, HttpStatusCode.MethodNotAllowed);
				return;
			}

			await SendFileAsync(context).ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is HttpListenerException or WebSocketException or IOException or ObjectDisposedException)
		{
			// The browser went away.
			context.Response.Abort();
		}
	}

	/// <summary>Where the page gets the pictures of devices from, and sends new ones to.</summary>
	private const string PicturesPath = "/pictures";

	/// <summary>
	/// The pictures are the user's own photos, so they need the token as everything else does. It comes in a header,
	/// which only the page itself can set: an address with the token in it would end up in the page's markup.
	/// </summary>
	private async Task HandlePictureAsync(HttpListenerContext context)
	{
		var request = context.Request;
		if (pictures is null || !IsFromPage(request))
		{
			Refuse(context, HttpStatusCode.Forbidden);
			return;
		}

		var response = context.Response;
		response.Headers["X-Content-Type-Options"] = "nosniff";
		var name = request.Url!.AbsolutePath.Length > PicturesPath.Length ? request.Url.AbsolutePath[(PicturesPath.Length + 1)..] : string.Empty;
		switch (request.HttpMethod)
		{
			case "GET" when pictures.Find(name) is { } path:
				response.ContentType = PictureFiles.ContentType(name);
				// The name says what is in it, so it never changes.
				response.Headers["Cache-Control"] = "private, max-age=31536000, immutable";
				// So that a cache never answers a request that comes without the token.
				response.Headers["Vary"] = "Authorization";
				await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
				{
					response.ContentLength64 = stream.Length;
					await stream.CopyToAsync(response.OutputStream).ConfigureAwait(false);
				}

				response.Close();
				break;
			case "GET":
				Refuse(context, HttpStatusCode.NotFound);
				break;
			case "POST" when name.Length == 0:
				var (stored, refusal) = request.ContentLength64 is > 0 and <= DevicePictures.MaxBytes
					? pictures.Save(await ReadBodyAsync(request).ConfigureAwait(false))
					: pictures.Save(new byte[request.ContentLength64 > 0 ? DevicePictures.MaxBytes + 1 : 0]);
				await AnswerAsync(response, stored, refusal).ConfigureAwait(false);
				break;
			default:
				Refuse(context, HttpStatusCode.MethodNotAllowed);
				break;
		}
	}

	/// <summary>The request has the token. Compared in constant time, as in hello. A page from elsewhere can't set the header, and is refused by its origin anyway.</summary>
	private bool IsFromPage(HttpListenerRequest request)
	{
		var given = request.Headers["Authorization"] is { } header && header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..] : string.Empty;
		return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(_Address.Current))
		       && (request.Headers["Origin"] is not { } origin || origin == $"http://{Authority}");
	}

	/// <summary>Where the page sends the package files to that the user has chosen in it.</summary>
	private const string PackagesPath = "/packages";

	/// <summary>
	/// Keeps a package file until the page says what to do with it, see <see cref="ISentPackages"/>. Its code would run with all
	/// that the user may do, so this needs the token as everything else does, and nothing is read from it here.
	/// </summary>
	private async Task HandlePackageAsync(HttpListenerContext context)
	{
		var request = context.Request;
		if (Packages is null || !IsFromPage(request))
		{
			Refuse(context, HttpStatusCode.Forbidden);
			return;
		}

		if (request.HttpMethod != "POST")
		{
			Refuse(context, HttpStatusCode.MethodNotAllowed);
			return;
		}

		var (name, refusal) = ((string?)null, "The file is empty.");
		if (request.ContentLength64 > ISentPackages.MaxBytes)
		{
			refusal = "The file is too large to send. Type or paste its path instead.";
		}
		else if (request.ContentLength64 > 0)
		{
			try
			{
				name = await Packages.SaveAsync(request.InputStream, request.ContentLength64).ConfigureAwait(false);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				refusal = $"SharpSticks can’t keep the file: {exception.Message}";
			}
		}

		context.Response.Headers["X-Content-Type-Options"] = "nosniff";
		await AnswerAsync(context.Response, name, refusal).ConfigureAwait(false);
	}

	/// <param name="file">What the app calls the file that it has taken. Null if it hasn't, and then the message says why.</param>
	private static async Task AnswerAsync(HttpListenerResponse response, string? file, string? message)
	{
		response.StatusCode = (int)(file is null ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.OK);
		response.ContentType = "application/json";
		response.Headers["Cache-Control"] = "no-store";
		using var body = new MemoryStream();
		using (var json = new Utf8JsonWriter(body))
		{
			json.WriteStartObject();
			json.WriteString(file is null ? "message" : "file", file ?? message);
			json.WriteEndObject();
		}

		response.ContentLength64 = body.Length;
		await response.OutputStream.WriteAsync(body.GetBuffer().AsMemory(0, (int)body.Length)).ConfigureAwait(false);
		response.Close();
	}

	/// <summary>The whole body. Its length is known and small, see the caller.</summary>
	private static async Task<byte[]> ReadBodyAsync(HttpListenerRequest request)
	{
		var bytes = new byte[request.ContentLength64];
		await request.InputStream.ReadExactlyAsync(bytes).ConfigureAwait(false);
		return bytes;
	}

	private static void Refuse(HttpListenerContext context, HttpStatusCode status)
	{
		context.Response.StatusCode = (int)status;
		context.Response.Close();
	}

	private async Task SendFileAsync(HttpListenerContext context)
	{
		var relative = Uri.UnescapeDataString(context.Request.Url!.AbsolutePath).TrimStart('/');
		var file = Path.GetFullPath(Path.Combine(_Root, relative));
		var inside = file.StartsWith(_Root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
		// The browser keeps it for this port. Nobody would come back to a port that is only for this run.
		if (inside && relative == "worker.js" && _Port != _Address.Port)
		{
			Refuse(context, HttpStatusCode.NotFound);
			return;
		}

		if (!inside || !File.Exists(file))
		{
			// The page handles its own addresses, so those without a file name get the page.
			if (inside && Path.HasExtension(file))
			{
				Refuse(context, HttpStatusCode.NotFound);
				return;
			}

			file = Path.Combine(_Root, "index.html");
		}

		var response = context.Response;
		response.ContentType = ContentType(file);
		response.Headers["Cache-Control"] = "no-cache";
		response.Headers["X-Content-Type-Options"] = "nosniff";
		if (response.ContentType.StartsWith("text/html", StringComparison.Ordinal))
		{
			response.Headers["Content-Security-Policy"] = ContentPolicy.For(await File.ReadAllTextAsync(file).ConfigureAwait(false), Authority);
		}

		// The publish step has compressed every file already.
		if ((context.Request.Headers["Accept-Encoding"] ?? string.Empty).Contains("br", StringComparison.Ordinal)
		    && File.Exists(file + ".br"))
		{
			file += ".br";
			response.Headers["Content-Encoding"] = "br";
		}

		await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
		response.ContentLength64 = stream.Length;
		if (context.Request.HttpMethod == "GET")
		{
			await stream.CopyToAsync(response.OutputStream).ConfigureAwait(false);
		}

		response.Close();
	}

	// application/wasm lets the browser compile while it downloads.
	private static string ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
	{
		".html" => "text/html; charset=utf-8",
		".js" or ".mjs" => "text/javascript; charset=utf-8",
		".css" => "text/css; charset=utf-8",
		".json" or ".map" => "application/json",
		".webmanifest" => "application/manifest+json",
		".wasm" => "application/wasm",
		".svg" => "image/svg+xml",
		".png" => "image/png",
		".ico" => "image/x-icon",
		".woff2" => "font/woff2",
		".txt" => "text/plain; charset=utf-8",
		_ => "application/octet-stream",
	};

	/// <summary>Talks to one page until it is gone.</summary>
	internal async Task TalkAsync(WebSocket socket)
	{
		var outbox = new EditorOutbox(socket);
		using var session = new EditorSession(store, () => _Address.Current, control)
		{
			Services = _Services,
			Answer = outbox.Answer,
			Push = outbox.Push,
			PushLive = outbox.PushLive,
			Parts = outbox,
		};
		// A new key ends this connection. What waits still goes out, and nothing after that.
		var hasExpired = new StrongBox<bool>();
		session.Expired += () =>
		{
			Volatile.Write(ref hasExpired.Value, true);
			outbox.Complete();
		};
		var sending = outbox.SendAllAsync();
		var closing = CloseExpiredAsync();
		WebSocketCloseStatus status;
		try
		{
			status = await ReceiveAllAsync(socket, session, outbox).ConfigureAwait(false);
		}
		finally
		{
			outbox.Complete();
		}

		// What is still waiting goes out first, so the page gets the reply that explains the close.
		await sending.ConfigureAwait(false);
		await closing.ConfigureAwait(false);
		if (socket.State == WebSocketState.CloseReceived)
		{
			await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).ConfigureAwait(false);
		}
		else if (socket.State == WebSocketState.Open)
		{
			await socket.CloseAsync(status, null, CancellationToken.None).ConfigureAwait(false);
		}

		// The page may ask nothing for a long time, so it is told at once. Its answer to that ends the receiving.
		async Task CloseExpiredAsync()
		{
			await sending.ConfigureAwait(false);
			if (!Volatile.Read(ref hasExpired.Value) || socket.State != WebSocketState.Open)
			{
				return;
			}

			try
			{
				await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, null, CancellationToken.None).ConfigureAwait(false);
			}
			catch (Exception exception) when (exception is WebSocketException or ObjectDisposedException or InvalidOperationException)
			{
				// The browser went away.
			}
		}
	}

	/// <returns>Why the connection ends.</returns>
	private static async Task<WebSocketCloseStatus> ReceiveAllAsync(WebSocket socket, EditorSession session, EditorOutbox outbox)
	{
		var buffer = new byte[64 * 1024];
		using var message = new MemoryStream();
		while (socket.State == WebSocketState.Open)
		{
			message.SetLength(0);
			WebSocketReceiveResult result;
			do
			{
				result = await socket.ReceiveAsync(buffer, CancellationToken.None).ConfigureAwait(false);
				if (result.MessageType == WebSocketMessageType.Close)
				{
					return WebSocketCloseStatus.NormalClosure;
				}

				message.Write(buffer, 0, result.Count);
				if (message.Length > EditorSession.MaxRequestBytes)
				{
					return WebSocketCloseStatus.MessageTooBig;
				}
			} while (!result.EndOfMessage);

			if (result.MessageType != WebSocketMessageType.Text)
			{
				if (!session.HandlePart(message.GetBuffer().AsSpan(0, (int)message.Length)))
				{
					return WebSocketCloseStatus.InvalidMessageType;
				}

				continue;
			}

			// Empty if the answer comes later.
			if (session.Handle(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length)) is { Length: > 0 } reply)
			{
				outbox.Answer(reply);
			}

			if (session.IsRefused)
			{
				return WebSocketCloseStatus.PolicyViolation;
			}
		}

		return WebSocketCloseStatus.NormalClosure;
	}
}
