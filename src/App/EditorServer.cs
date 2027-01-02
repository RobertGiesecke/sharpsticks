using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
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
/// Serves the editor page to a browser on this PC and answers it over a WebSocket. A small server of our own
/// (<see cref="PageConnection"/>) instead of Kestrel keeps the exe small. Without an address, there are a new port and a new key for this run.
/// </summary>
internal sealed partial class EditorServer(string root, IProfileStore store, IProfileControl? control = null, EditorServices? services = null, PictureFiles? pictures = null, EditorAddress? address = null)
	: IEditorPage
{
	private readonly string _Root = Path.GetFullPath(root);
	private readonly EditorAddress _Address = address ?? new();

	// One for all connections: the open editors find each other through it.
	private readonly EditorServices _Services = services ?? new();
	private readonly Lock _Gate = new();
	private PageListener? _Listener;
	private int _Port;

	/// <summary>Next to the exe; another folder helps while working on the page.</summary>
	public static string DefaultRoot =>
		Environment.GetEnvironmentVariable("SHARPSTICKS_EDITOR") is { Length: > 0 } folder
			? folder
			: Path.Combine(AppContext.BaseDirectory, "editor");

	/// <summary>False when the exe was published without the page.</summary>
	public bool IsAvailable => File.Exists(Path.Combine(_Root, "index.html"));

	/// <summary>How long a browser may take.</summary>
	internal PageTimes Times { get; init; } = new();

	/// <summary>See <see cref="PageListener.MaxConnections"/>.</summary>
	internal int MaxConnections { get; init; } = PageListener.MaxConnections;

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
			_ = _Listener.Serve(ServeAsync);
			Packages?.RemoveOld();
		}

		Started?.Invoke();
	}

	/// <param name="page">A page of the editor that belongs to no profile, such as <see cref="SettingsPage"/>.</param>
	public void Open(string? page = null)
	{
		Start();
		using var _ = Process.Start(new ProcessStartInfo(page is null ? Url : $"{Url}&page={page}") { UseShellExecute = true });
	}

	public const string SettingsPage = IEditorPage.Settings;

	public event Action? UrlChanged
	{
		add => _Address.Changed += value;
		remove => _Address.Changed -= value;
	}

	// The pages that are connected, each with what ends its connection.
	private readonly ConcurrentDictionary<Task, Action> _Pages = new();

	/// <summary>Tells all pages that the app ends. Completes when they have it, or don't take it in time.</summary>
	public async Task EndAsync()
	{
		foreach (var end in _Pages.Values)
		{
			end();
		}

		await Task.WhenAll(_Pages.Keys).ConfigureAwait(false);
	}

	public void Dispose()
	{
		lock (_Gate)
		{
			_Listener?.Dispose();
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
		catch (SocketException)
		{
			// Opening it from the icon tries again.
		}
	}

	// Below those that Windows and Linux hand out by themselves, so that no program gets this one by chance.
	private const int FirstPort = 20000;
	private const int LastPort = 32767;

	private (PageListener Listener, int Port) Listen()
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
	private PageListener? TryListen(int port, bool isLast = false)
	{
		try
		{
			return PageListener.Start(port, MaxConnections);
		}
		catch (SocketException) when (!isLast)
		{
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

	/// <summary>Answers one browser until it closes the connection.</summary>
	private async Task ServeAsync(PageGuest guest)
	{
		try
		{
			guest.Socket.NoDelay = true;
			using var connection = new PageConnection(guest, Times);
			while (await connection.NextAsync().ConfigureAwait(false))
			{
				await HandleAsync(connection, guest).ConfigureAwait(false);
			}
		}
		catch (Exception exception) when (exception is SocketException or WebSocketException or IOException or ObjectDisposedException or OperationCanceledException)
		{
			// The browser went away, or takes too long.
		}
	}

	private async Task HandleAsync(PageConnection request, PageGuest guest)
	{
		// A page from elsewhere can make the browser call this port under another name (DNS rebinding).
		if (!string.Equals(request["Host"], Authority, StringComparison.OrdinalIgnoreCase))
		{
			await request.RefuseAsync().ConfigureAwait(false);
			return;
		}

		if (request.Path == "/ws")
		{
			// Browsers always send Origin with a WebSocket, so a missing one is not a browser.
			if (!request.IsWebSocketRequest || request["Origin"] != $"http://{Authority}")
			{
				await request.RefuseAsync().ConfigureAwait(false);
				return;
			}

			using var socket = await request.AcceptWebSocketAsync().ConfigureAwait(false);
			await TalkAsync(socket, () => guest.IsKnown = true).ConfigureAwait(false);
			return;
		}

		if (request.Path.StartsWith(SoundsPath, StringComparison.Ordinal))
		{
			await HandleSoundAsync(request).ConfigureAwait(false);
			return;
		}

		if (request.Path == PicturesPath || request.Path.StartsWith(PicturesPath + "/", StringComparison.Ordinal))
		{
			await HandlePictureAsync(request).ConfigureAwait(false);
			return;
		}

		if (request.Path == PackagesPath)
		{
			await HandlePackageAsync(request).ConfigureAwait(false);
			return;
		}

		if (request.Method is not ("GET" or "HEAD"))
		{
			await request.AnswerAsync(HttpStatusCode.MethodNotAllowed).ConfigureAwait(false);
			return;
		}

		await SendFileAsync(request).ConfigureAwait(false);
	}

	/// <summary>Where the page gets the pictures of devices from, and sends new ones to.</summary>
	private const string PicturesPath = "/pictures";

	/// <summary>
	/// The pictures are the user's own photos, so they need the token as everything else does. It comes in a header,
	/// which only the page itself can set: an address with the token in it would end up in the page's markup.
	/// </summary>
	private async Task HandlePictureAsync(PageConnection request)
	{
		if (pictures is null || !IsFromPage(request))
		{
			await request.RefuseAsync().ConfigureAwait(false);
			return;
		}

		request.Answer["X-Content-Type-Options"] = "nosniff";
		var name = request.Path.Length > PicturesPath.Length ? request.Path[(PicturesPath.Length + 1)..] : string.Empty;
		switch (request.Method)
		{
			case "GET" when pictures.Find(name) is { } path:
				request.Answer["Content-Type"] = PictureFiles.ContentType(name);
				// The name says what is in it, so it never changes.
				request.Answer["Cache-Control"] = "private, max-age=31536000, immutable";
				// So that a cache never answers a request that comes without the token.
				request.Answer["Vary"] = "Authorization";
				await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
				{
					await request.AnswerAsync(HttpStatusCode.OK, stream).ConfigureAwait(false);
				}

				break;
			case "GET":
				await request.AnswerAsync(HttpStatusCode.NotFound).ConfigureAwait(false);
				break;
			case "POST" when name.Length == 0:
				var (stored, refusal) = request.ContentLength is > 0 and <= DevicePictures.MaxBytes
					? pictures.Save(await ReadBodyAsync(request).ConfigureAwait(false))
					: pictures.Save(new byte[request.ContentLength > 0 ? DevicePictures.MaxBytes + 1 : 0]);
				await AnswerAsync(request, stored, refusal).ConfigureAwait(false);
				break;
			default:
				await request.AnswerAsync(HttpStatusCode.MethodNotAllowed).ConfigureAwait(false);
				break;
		}
	}

	/// <summary>The request has the token. Compared in constant time, as in hello. A page from elsewhere can't set the header, and is refused by its origin anyway.</summary>
	private bool IsFromPage(PageConnection request)
	{
		var given = request["Authorization"] is { } header && header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..] : string.Empty;
		return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(_Address.Current))
		       && (request["Origin"] is not { } origin || origin == $"http://{Authority}");
	}

	/// <summary>Where the page sends the package files to that the user has chosen in it.</summary>
	private const string PackagesPath = "/packages";

	/// <summary>
	/// Keeps a package file until the page says what to do with it, see <see cref="ISentPackages"/>. Its code would run with all
	/// that the user may do, so this needs the token as everything else does, and nothing is read from it here.
	/// </summary>
	private async Task HandlePackageAsync(PageConnection request)
	{
		if (Packages is null || !IsFromPage(request))
		{
			await request.RefuseAsync().ConfigureAwait(false);
			return;
		}

		if (request.Method != "POST")
		{
			await request.AnswerAsync(HttpStatusCode.MethodNotAllowed).ConfigureAwait(false);
			return;
		}

		var (name, refusal) = ((string?)null, "The file is empty.");
		if (request.ContentLength > ISentPackages.MaxBytes)
		{
			refusal = "The file is too large to send. Type or paste its path instead.";
		}
		else if (request.ContentLength > 0)
		{
			try
			{
				name = await Packages.SaveAsync(request.Body, request.ContentLength).ConfigureAwait(false);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				refusal = $"SharpSticks can’t keep the file: {exception.Message}";
			}
		}

		request.Answer["X-Content-Type-Options"] = "nosniff";
		await AnswerAsync(request, name, refusal).ConfigureAwait(false);
	}

	/// <param name="file">What the app calls the file that it has taken. Null if it hasn't, and then the message says why.</param>
	private static async Task AnswerAsync(PageConnection request, string? file, string? message)
	{
		request.Answer["Content-Type"] = "application/json";
		request.Answer["Cache-Control"] = "no-store";
		using var body = new MemoryStream();
		using (var json = new Utf8JsonWriter(body))
		{
			json.WriteStartObject();
			json.WriteString(file is null ? "message" : "file", file ?? message);
			json.WriteEndObject();
		}

		body.Position = 0;
		await request.AnswerAsync(file is null ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.OK, body).ConfigureAwait(false);
	}

	/// <summary>The whole body. Its length is known and small, see the caller.</summary>
	private static async Task<byte[]> ReadBodyAsync(PageConnection request)
	{
		var bytes = new byte[request.ContentLength];
		await request.Body.ReadExactlyAsync(bytes).ConfigureAwait(false);
		return bytes;
	}

	private async Task SendFileAsync(PageConnection request)
	{
		var relative = Uri.UnescapeDataString(request.Path).TrimStart('/');
		var file = Path.GetFullPath(Path.Combine(_Root, relative));
		var inside = file.StartsWith(_Root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
		// The browser keeps it for this port. Nobody would come back to a port that is only for this run.
		if (inside && relative == "worker.js" && _Port != _Address.Port)
		{
			await request.AnswerAsync(HttpStatusCode.NotFound).ConfigureAwait(false);
			return;
		}

		if (!inside || !File.Exists(file) && !File.Exists(file + Compressed))
		{
			// The page handles its own addresses, so those without a file name get the page.
			if (inside && Path.HasExtension(file))
			{
				await request.AnswerAsync(HttpStatusCode.NotFound).ConfigureAwait(false);
				return;
			}

			file = Path.Combine(_Root, "index.html");
		}

		var type = ContentType(file);
		request.Answer["Content-Type"] = type;
		request.Answer["Cache-Control"] = "no-cache";
		request.Answer["X-Content-Type-Options"] = "nosniff";
		if (type.StartsWith("text/html", StringComparison.Ordinal))
		{
			request.Answer["Content-Security-Policy"] = ContentPolicy.For(await File.ReadAllTextAsync(file).ConfigureAwait(false), Authority);
		}

		// The publish step has compressed every file that gets smaller by it, and only the page itself is there as it is too.
		var isCompressed = File.Exists(file + Compressed);
		var takesIt = (request["Accept-Encoding"] ?? string.Empty).Contains("br", StringComparison.Ordinal);
		if (isCompressed && takesIt)
		{
			request.Answer["Content-Encoding"] = "br";
		}

		await using var stream = new FileStream(isCompressed ? file + Compressed : file, FileMode.Open, FileAccess.Read, FileShare.Read);
		if (!isCompressed || takesIt)
		{
			await request.AnswerAsync(HttpStatusCode.OK, stream).ConfigureAwait(false);
			return;
		}

		// All of it first, because the answer begins with its length. Every browser of today takes it compressed.
		using var plain = new MemoryStream();
		await using (var unpacked = new BrotliStream(stream, CompressionMode.Decompress))
		{
			await unpacked.CopyToAsync(plain).ConfigureAwait(false);
		}

		plain.Position = 0;
		await request.AnswerAsync(HttpStatusCode.OK, plain).ConfigureAwait(false);
	}

	private const string Compressed = ".br";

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
	/// <param name="socket">The page.</param>
	/// <param name="opened">Called once, when it has said a valid hello.</param>
	internal async Task TalkAsync(WebSocket socket, Action? opened = null)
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
		// How long this waits for the page. Without a limit from its hello until the end. It isn't disposed, as a new key can still reach it then.
		var patience = new CancellationTokenSource(Times.Hello, Times.Clock);
		// A new key ends this connection. What waits still goes out, and nothing after that.
		var hasExpired = new StrongBox<bool>();
		session.Expired += Expire;
		var left = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		_Pages[left.Task] = () =>
		{
			outbox.Answer(EditorSession.EndedMessage);
			Expire();
		};
		var sending = outbox.SendAllAsync();
		var closing = CloseExpiredAsync();
		WebSocketCloseStatus status;
		try
		{
			status = await ReceiveAllAsync(socket, session, outbox, OnOpen, patience.Token).ConfigureAwait(false);
		}
		catch
		{
			Forget();
			throw;
		}
		finally
		{
			outbox.Complete();
		}

		// What is still waiting goes out first, so the page gets the reply that explains the close.
		patience.CancelAfter(Times.Leave);
		try
		{
			await sending.WaitAsync(patience.Token).ConfigureAwait(false);
			await closing.WaitAsync(patience.Token).ConfigureAwait(false);
			if (socket.State == WebSocketState.CloseReceived)
			{
				await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, patience.Token).ConfigureAwait(false);
			}
			else if (socket.State == WebSocketState.Open)
			{
				await socket.CloseAsync(status, null, patience.Token).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException)
		{
			// It doesn't read, or doesn't close its end.
			socket.Abort();
		}
		finally
		{
			Forget();
		}

		return;

		void Expire()
		{
			Volatile.Write(ref hasExpired.Value, true);
			outbox.Complete();
			patience.CancelAfter(Times.Leave);
		}

		void Forget()
		{
			_Pages.TryRemove(left.Task, out _);
			left.TrySetResult();
		}

		void OnOpen()
		{
			opened?.Invoke();
			patience.CancelAfter(Timeout.InfiniteTimeSpan);
			// The key can have changed at the same moment.
			if (Volatile.Read(ref hasExpired.Value))
			{
				patience.CancelAfter(Times.Leave);
			}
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
			catch (Exception exception) when (exception is WebSocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
			{
				// The browser went away.
			}
		}
	}

	/// <param name="socket">The page.</param>
	/// <param name="session">Gets what comes.</param>
	/// <param name="outbox">Gets the answers.</param>
	/// <param name="opened">Called once, when the page has said a valid hello.</param>
	/// <param name="limit">Ends it.</param>
	/// <returns>Why the connection ends.</returns>
	/// <exception cref="OperationCanceledException">It took too long.</exception>
	private static async Task<WebSocketCloseStatus> ReceiveAllAsync(WebSocket socket, EditorSession session, EditorOutbox outbox, Action opened, CancellationToken limit)
	{
		var buffer = new byte[EditorSession.MaxHelloBytes];
		using var message = new MemoryStream();
		while (socket.State == WebSocketState.Open)
		{
			message.SetLength(0);
			ValueWebSocketReceiveResult result;
			do
			{
				result = await socket.ReceiveAsync(buffer.AsMemory(), limit).ConfigureAwait(false);
				if (result.MessageType == WebSocketMessageType.Close)
				{
					return WebSocketCloseStatus.NormalClosure;
				}

				message.Write(buffer, 0, result.Count);
				if (message.Length > (session.IsOpen ? EditorSession.MaxRequestBytes : EditorSession.MaxHelloBytes))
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

			var wasOpen = session.IsOpen;
			var reply = session.Handle(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
			// A page that has the answer to its hello is safe from others.
			if (!wasOpen && session.IsOpen)
			{
				opened();
				buffer = new byte[64 * 1024];
			}

			// Empty if the answer comes later.
			if (reply.Length > 0)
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
