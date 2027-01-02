using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using SharpSticks.App;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What the app does with anything that comes over a real connection. Nothing of Windows stands in front of it.</summary>
public sealed class PageConnectionTests : IDisposable
{
	private const string Script = "alert(1)";
	private const string Html = "<html></html>";
	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks connection").FullName;
	private readonly EditorAddress _Address = new();

	public PageConnectionTests()
	{
		Directory.CreateDirectory(Page);
		File.WriteAllText(Path.Combine(Page, "index.html"), Html);
		File.WriteAllText(Path.Combine(Page, "window.js"), Script);
		File.WriteAllText(Path.Combine(_Home, "secret.js"), "secret");
	}

	private string Page => Path.Combine(_Home, "page");
	private string Sent => Path.Combine(_Home, "sent");

	public void Dispose() => Directory.Delete(_Home, recursive: true);

	private Door Open(PageTimes? times = null, int connections = PageListener.MaxConnections) => new(new(Page, new ProfileStore(new(_Home), static () => null), services: new() { Key = _Address }, pictures: new(_Home), address: _Address)
	{
		Times = times ?? new(), MaxConnections = connections, Packages = new(Sent),
	});

	private sealed class Door : IDisposable
	{
		private readonly EditorServer _Server;

		public Door(EditorServer server)
		{
			_Server = server;
			server.Start();
			Port = new Uri(server.Url).Port;
		}

		public int Port { get; }

		public void Dispose() => _Server.Dispose();
	}

	/// <summary>A request that gets a WebSocket, or one with other lines in place of those with the same name. A name alone takes its line away.</summary>
	private static string Request(Door door, string first = "GET /ws HTTP/1.1", params string[] others)
	{
		List<string> lines =
		[
			"Host: localhost:{port}", "Origin: http://localhost:{port}", "Connection: Upgrade", "Upgrade: websocket", "Sec-WebSocket-Version: 13",
			"Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==",
		];
		foreach (var name in others.Where(static other => other.IndexOf(':') > 0).Select(static other => other[..(other.IndexOf(':') + 1)]))
		{
			lines.RemoveAll(line => line.StartsWith(name, StringComparison.OrdinalIgnoreCase));
		}

		lines.AddRange(others.Where(static other => !other.EndsWith(':')));
		return $"{first}\r\n{string.Concat(lines.Select(static line => line + "\r\n"))}\r\n".Replace("{port}", $"{door.Port}", StringComparison.Ordinal);
	}

	/// <summary>A published page has most files only compressed.</summary>
	[Theory]
	[InlineData("gzip, br", true)]
	[InlineData("gzip", false)]
	public async Task AFileThatIsOnlyThereCompressed_IsUnpacked_ForABrowserThatDoesNotTakeIt(string takes, bool isCompressed)
	{
		await using (var packed = new System.IO.Compression.BrotliStream(File.Create(Path.Combine(Page, "app.css.br")), System.IO.Compression.CompressionLevel.Optimal))
		{
			await packed.WriteAsync(Encoding.ASCII.GetBytes("body { color: red; }"), TestContext.Current.CancellationToken);
		}

		using var door = Open();
		using var browser = new HttpClient();
		using var request = new HttpRequestMessage(HttpMethod.Get, $"http://localhost:{door.Port}/app.css");
		request.Headers.Add("Accept-Encoding", takes);
		using var answer = await browser.SendAsync(request, TestContext.Current.CancellationToken);

		Assert.Equal((HttpStatusCode.OK, "text/css"), (answer.StatusCode, answer.Content.Headers.ContentType?.MediaType));
		Assert.Equal(isCompressed ? ["br"] : [], answer.Content.Headers.ContentEncoding);
		var bytes = await answer.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
		Assert.Equal(isCompressed ? await File.ReadAllBytesAsync(Path.Combine(Page, "app.css.br"), TestContext.Current.CancellationToken) : Encoding.ASCII.GetBytes("body { color: red; }"), bytes);
	}

	/// <summary>One with a body, from the page.</summary>
	private string Post(Door door, string path, string more) =>
		$"POST {path} HTTP/1.1\r\nHost: localhost:{door.Port}\r\nAuthorization: Bearer {_Address.Current}\r\n{more}\r\n\r\n";

	private static async Task<Socket> ConnectAsync(Door door, IPAddress? address = null)
	{
		address ??= IPAddress.Loopback;
		var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
		await socket.ConnectAsync(address, door.Port, TestContext.Current.CancellationToken);
		return socket;
	}

	private static async Task SendAsync(Socket socket, string text) =>
		await socket.SendAsync(Encoding.Latin1.GetBytes(text), TestContext.Current.CancellationToken);

	/// <summary>The head of one answer. Empty if the app closes without one.</summary>
	private static async Task<string> ReadAsync(Socket socket)
	{
		using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		limit.CancelAfter(Patience.Limit);
		var text = new StringBuilder();
		var one = new byte[1];
		try
		{
			while (!text.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await socket.ReceiveAsync(one, limit.Token) == 1)
			{
				text.Append((char)one[0]);
			}
		}
		catch (SocketException)
		{
			// Closed while something was still on its way.
		}

		return text.ToString();
	}

	private static async Task<string> ReadBodyAsync(Socket socket, string answer)
	{
		var body = new byte[int.Parse(answer.Split("\r\n").Single(static line => line.StartsWith("Content-Length: ", StringComparison.Ordinal)).Split(' ')[1])];
		for (var read = 0; read < body.Length;)
		{
			var more = await socket.ReceiveAsync(body.AsMemory(read), TestContext.Current.CancellationToken);
			Assert.NotEqual(0, more);
			read += more;
		}

		return Encoding.UTF8.GetString(body);
	}

	private static async Task<string> AskAsync(Door door, string request)
	{
		using var socket = await ConnectAsync(door);
		await SendAsync(socket, request);
		return await ReadAsync(socket);
	}

	private static int Status(string answer) => answer.Length == 0 ? 0 : int.Parse(answer.Split(' ')[1]);

	private static async Task UntilAsync(Func<bool> isDone)
	{
		for (var until = DateTime.UtcNow + Patience.Limit; !isDone(); await Task.Delay(10, TestContext.Current.CancellationToken))
		{
			Assert.True(DateTime.UtcNow < until, "It took too long.");
		}
	}

	/// <summary>Moves the clock from one limit to the next until this is over. However slow the PC is, no limit ends before that.</summary>
	private static Task PassUntilAsync(ManualTimers clock, Task over) => UntilAsync(() =>
	{
		if (!over.IsCompleted)
		{
			clock.Pass(clock.UntilNext ?? TimeSpan.Zero);
		}

		return over.IsCompleted;
	});

	[Theory]
	[InlineData("127.0.0.1")]
	[InlineData("::1")]
	public async Task TheEditor_GetsItsSocket_OnBothAddresses(string address)
	{
		Assert.SkipUnless(address != "::1" || Socket.OSSupportsIPv6, "This PC has no IPv6.");
		using var door = Open();
		using var socket = await ConnectAsync(door, IPAddress.Parse(address));
		await SendAsync(socket, Request(door));
		var answer = await ReadAsync(socket);
		Assert.Equal(101, Status(answer));
		// From RFC 6455.
		Assert.Contains("\r\nSec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=\r\n", answer, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("Host: elsewhere.example:{port}")]
	[InlineData("Host: localhost")]
	[InlineData("Host: 127.0.0.1:{port}")]
	[InlineData("Host: localhost.elsewhere.example:{port}")]
	[InlineData("Origin:")]
	[InlineData("Origin: null")]
	[InlineData("Origin: http://localhost")]
	[InlineData("Origin: https://localhost:{port}")]
	[InlineData("Origin: http://127.0.0.1:{port}")]
	[InlineData("Origin: http://elsewhere.example")]
	[InlineData("Origin: http://localhost:{port}", "Origin: http://elsewhere.example")]
	[InlineData("Upgrade: h2c")]
	[InlineData("Connection: keep-alive")]
	[InlineData("Sec-WebSocket-Version: 8")]
	[InlineData("Sec-WebSocket-Key:")]
	[InlineData("Sec-WebSocket-Key: dGhlIHNhbXBsZQ==")]
	[InlineData("Sec-WebSocket-Key: ************************")]
	public async Task NobodyElse_GetsASocket(params string[] lines)
	{
		using var door = Open();
		using var socket = await ConnectAsync(door);
		await SendAsync(socket, Request(door, others: lines));
		Assert.Equal(403, Status(await ReadAsync(socket)));
		// Nor can they keep the connection.
		await ReadToTheEndAsync(socket);
	}

	[Theory]
	[InlineData("DELETE /ws HTTP/1.1", 403)]
	[InlineData("DELETE / HTTP/1.1", 405)]
	[InlineData("GET http://localhost/ws HTTP/1.1", 400)]
	[InlineData("GET /w%00s HTTP/1.1", 400)]
	[InlineData("GET /% HTTP/1.1", 400)]
	[InlineData("GET /ws%7 HTTP/1.1", 400)]
	[InlineData("GET /%zz HTTP/1.1", 400)]
	[InlineData("POST /ws HTTP/1.1", 411)]
	[InlineData("GET /ws", 400)]
	[InlineData("GET  /ws HTTP/1.1", 400)]
	[InlineData("GET /ws HTTP/1.1 ", 400)]
	[InlineData(" /ws HTTP/1.1", 400)]
	[InlineData("", 400)]
	[InlineData("GET /ws HTTP/1.0", 505)]
	[InlineData("PRI * HTTP/2.0", 400)]
	[InlineData("\u0016\u0003\u0001", 400)]
	public async Task ABrokenFirstLine_IsRefused(string first, int status)
	{
		using var door = Open();
		Assert.Equal(status, Status(await AskAsync(door, Request(door, first))));
	}

	[Theory]
	[InlineData(400, "Host:")]
	[InlineData(400, "Host: localhost:{port}", "Host: localhost:{port}")]
	[InlineData(400, "no colon")]
	[InlineData(400, ": no name")]
	[InlineData(400, "Cookie : a")]
	[InlineData(400, " goes on")]
	[InlineData(400, "Cookie: a\nHost: b")]
	[InlineData(400, "Cookie: a\0")]
	[InlineData(400, "Cookie: a\u001f")]
	[InlineData(400, "Cookie: a\u007f")]
	[InlineData(400, "Content-Length: -1")]
	[InlineData(400, "Content-Length: 1x")]
	[InlineData(400, "Content-Length: 99999999999999999999")]
	[InlineData(400, "Content-Length: 5", "Content-Length: 5")]
	[InlineData(400, "Content-Length: 5", "Content-Length: 6")]
	[InlineData(411, "Transfer-Encoding: chunked")]
	[InlineData(411, "Content-Length: 5", "Transfer-Encoding: chunked")]
	[InlineData(403, "Content-Length: 5")]
	public async Task ABrokenHeader_IsRefused_AndEndsTheConnection(int status, params string[] lines)
	{
		using var door = Open();
		var answer = await AskAsync(door, Request(door, others: lines));
		Assert.Equal(status, Status(answer));
		Assert.Contains("\r\nConnection: close\r\n", answer, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ALongHead_IsReadUpToTheLimit_AndRefusedBeyondIt()
	{
		using var door = Open();
		var rest = PageConnection.MaxHead - Request(door, others: "Cookie: a").Length + 1;
		Assert.Equal(101, Status(await AskAsync(door, Request(door, others: "Cookie: " + new string('a', rest)))));
		Assert.Equal(431, Status(await AskAsync(door, Request(door, others: "Cookie: " + new string('a', rest + 1)))));
		// Much more than fits: the answer still arrives.
		Assert.Equal(431, Status(await AskAsync(door, Request(door, others: "Cookie: " + new string('a', 1024 * 1024)))));
	}

	[Fact]
	public async Task ManyHeaders_AreReadUpToTheLimit_AndRefusedBeyondIt()
	{
		using var door = Open();
		// Six lines are there already.
		var most = Enumerable.Repeat("a: b", PageConnection.MaxHeaders - 6).ToArray();
		Assert.Equal(101, Status(await AskAsync(door, Request(door, others: ["c: d", ..most[1..]]))));
		Assert.Equal(431, Status(await AskAsync(door, Request(door, others: ["c: d", ..most]))));
	}

	/// <summary>Cookies belong to all ports of localhost, so one of another program comes here too. In UTF-8 it has bytes from 80 to 9F.</summary>
	[Theory]
	[InlineData("café")]
	[InlineData("a–b")]
	[InlineData("Ärger\t")]
	public async Task ACookieOfAnotherProgram_DoesNoHarm(string value)
	{
		using var door = Open();
		var bytes = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(value));
		Assert.Equal(101, Status(await AskAsync(door, Request(door, others: $"Cookie: theirs={bytes}; b=c"))));
	}

	/// <summary>The start of TLS has no end of a line, so nothing would come to wait for.</summary>
	[Fact]
	public async Task WhatIsNoHttp_IsRefusedAtOnce()
	{
		using var door = Open(new() { Head = TimeSpan.FromHours(1) });
		Assert.Equal(400, Status(await AskAsync(door, "\u0016\u0003\u0001\0\u00c8\u0001" + new string('\0', 200))));
	}

	/// <summary>Only who has asked for something already may wait before the next request.</summary>
	[Fact]
	public async Task WhoAsksForNothing_IsLeft()
	{
		var clock = new ManualTimers();
		using var door = Open(new() { Idle = Timeout.InfiniteTimeSpan, Piece = Timeout.InfiniteTimeSpan, Clock = clock });
		using var silent = await ConnectAsync(door);
		using var asks = await ConnectAsync(door);
		await SendAsync(asks, Request(door, "HEAD /window.js HTTP/1.1"));
		Assert.Equal(200, Status(await ReadAsync(asks)));
		var end = ReadToTheEndAsync(silent);
		await PassUntilAsync(clock, end);
		await end;
		await SendAsync(asks, Request(door, "HEAD /window.js HTTP/1.1"));
		Assert.Equal(200, Status(await ReadAsync(asks)));
	}

	/// <summary>Whatever leads out of the folder is refused, or gets nothing, or the page as every address of it that has no file.</summary>
	[Theory]
	[InlineData("/../secret.js", 403)]
	[InlineData("/%2e%2e/secret.js", 403)]
	[InlineData("/%2E%2E%2Fsecret.js", 403)]
	[InlineData("/..%5csecret.js", 403)]
	[InlineData(@"/..\secret.js", 403)]
	[InlineData("/a/../../secret.js", 403)]
	[InlineData("/a//./../..%2fsecret.js", 403)]
	[InlineData("/a/../secret.js", 404)]
	[InlineData("/window.js/../../secret.js::$DATA", 403)]
	[InlineData("/{home}/secret.js")]
	[InlineData("//{home}/secret.js")]
	[InlineData("/%5C%5C?%5C{home}/secret.js")]
	[InlineData("/%5C%5C.%5C{home}/secret.js")]
	[InlineData("/%252e%252e/secret.js")]
	[InlineData("/window.js:other")]
	[InlineData("/nul.js")]
	public async Task AWayOutOfTheFolder_LeadsNowhere(string path, int? status = null)
	{
		using var door = Open();
		using var socket = await ConnectAsync(door);
		await SendAsync(socket, Request(door, $"GET {path.Replace("{home}", _Home.Replace(" ", "%20"), StringComparison.Ordinal)} HTTP/1.1"));
		var answer = await ReadAsync(socket);
		Assert.True(status is { } refused ? Status(answer) == refused : Status(answer) is 200 or 404, answer);
		Assert.Contains(await ReadBodyAsync(socket, answer), (string[])[string.Empty, Html]);
	}

	[Fact]
	public async Task ARequest_MayComeInPieces_AndSeveralOnOneConnection()
	{
		using var door = Open();
		using var socket = await ConnectAsync(door);
		var script = Request(door, "GET /window.js HTTP/1.1");

		async Task ReadScriptAsync()
		{
			var answer = await ReadAsync(socket);
			Assert.Equal(200, Status(answer));
			Assert.Equal(Script, await ReadBodyAsync(socket, answer));
		}

		// Two at once, and the start of a third.
		await SendAsync(socket, script + script + script[..10]);
		await ReadScriptAsync();
		await ReadScriptAsync();
		await SendAsync(socket, script[10..]);
		await ReadScriptAsync();

		// This has the length of the file, but not the file.
		await SendAsync(socket, Request(door, "HEAD /window.js HTTP/1.1") + script);
		Assert.Contains($"\r\nContent-Length: {Script.Length}\r\n", await ReadAsync(socket), StringComparison.Ordinal);
		await ReadScriptAsync();

		foreach (var letter in Request(door))
		{
			await SendAsync(socket, $"{letter}");
		}

		Assert.Equal(101, Status(await ReadAsync(socket)));
	}

	[Theory]
	[InlineData("")]
	[InlineData("GET /ws HTTP/1.1\r\nHost: loc")]
	public async Task WhoIsTooSlow_IsLeft_AndHoldsUpNobody(string sent)
	{
		var clock = new ManualTimers();
		using var door = Open(new() { Clock = clock });
		using var slow = await ConnectAsync(door);
		await SendAsync(slow, sent);
		var answer = ReadAsync(slow);
		Assert.Equal(101, Status(await AskAsync(door, Request(door))));
		Assert.False(answer.IsCompleted);
		await PassUntilAsync(clock, answer);
		Assert.Empty(await answer);
	}

	/// <summary>A byte now and then doesn't make the time any longer.</summary>
	[Fact]
	public async Task ASlowSender_HasTheTimeOfOneRequest()
	{
		using var door = Open(new() { Head = TimeSpan.FromMilliseconds(300) });
		using var slow = await ConnectAsync(door);
		await SendAsync(slow, "GET / HTTP/1.1\r\nCookie: ");
		var answer = ReadAsync(slow);
		// It never comes to an end by itself, so it doesn't matter how late the app gets to run.
		while (!answer.IsCompleted)
		{
			try
			{
				await SendAsync(slow, "a");
			}
			catch (SocketException)
			{
				break;
			}

			await Task.WhenAny(answer, Task.Delay(20, TestContext.Current.CancellationToken));
		}

		Assert.Empty(await answer);
	}

	/// <summary>The rest of a body never comes. The app doesn't wait for it for ever, and keeps no half of it.</summary>
	[Fact]
	public async Task ABodyThatStops_EndsTheConnection()
	{
		using var door = Open(new() { Piece = TimeSpan.FromMilliseconds(300) });
		using var socket = await ConnectAsync(door);
		await SendAsync(socket, Post(door, "/packages", "Content-Length: 1000") + "half");
		Assert.Empty(await ReadAsync(socket));
		Assert.Empty(Directory.GetFiles(Sent));
	}

	/// <summary>The sender is still at it when the answer comes. It gets the answer, not an aborted connection.</summary>
	[Theory]
	[InlineData("/packages", 422)]
	[InlineData("/pictures", 422)]
	[InlineData("/", 405)]
	public async Task ABodyThatNobodyWants_IsAnswered(string path, int status)
	{
		using var door = Open();
		using var socket = await ConnectAsync(door);
		await SendAsync(socket, Post(door, path, $"Content-Length: {long.MaxValue}"));
		var piece = new byte[1024 * 1024];
		for (var count = 0; count < 20; count++)
		{
			await socket.SendAsync(piece, TestContext.Current.CancellationToken);
		}

		Assert.Equal(status, Status(await ReadAsync(socket)));
	}

	[Fact]
	public async Task WhoAsksWhetherToSend_IsTold()
	{
		using var door = Open();
		using var socket = await ConnectAsync(door);
		await SendAsync(socket, Post(door, "/packages", "Expect: 100-continue\r\nContent-Length: 4"));
		Assert.Equal(100, Status(await ReadAsync(socket)));
		await SendAsync(socket, "body");
		Assert.Equal(200, Status(await ReadAsync(socket)));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task WhoGoesAwayInAFile_LetsGoOfIt(bool isAborted)
	{
		var large = Path.Combine(Page, "large.bin");
		await using (var file = File.Create(large))
		{
			file.SetLength(100_000_000);
		}

		using var door = Open();
		var socket = await ConnectAsync(door);
		await SendAsync(socket, Request(door, "GET /large.bin HTTP/1.1"));
		Assert.Equal(200, Status(await ReadAsync(socket)));
		if (OperatingSystem.IsWindows())
		{
			// It is being sent.
			Assert.Throws<IOException>(() => File.Delete(large));
		}

		if (isAborted)
		{
			socket.LingerState = new(true, 0);
		}

		socket.Dispose();
		await UntilAsync(() =>
		{
			try
			{
				File.Delete(large);
				return true;
			}
			catch (IOException)
			{
				return false;
			}
		});
		Assert.Equal(101, Status(await AskAsync(door, Request(door))));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task HalfABody_LeavesNothingBehind(bool isAborted)
	{
		using var door = Open();
		var socket = await ConnectAsync(door);
		await SendAsync(socket, Post(door, "/packages", "Content-Length: 1000") + "half");
		await UntilAsync(() => Directory.Exists(Sent) && Directory.GetFiles(Sent).Length == 1);
		if (isAborted)
		{
			socket.LingerState = new(true, 0);
		}

		socket.Dispose();
		await UntilAsync(() => Directory.GetFiles(Sent).Length == 0);
		Assert.Equal(101, Status(await AskAsync(door, Request(door))));
	}

	/// <summary>A page that has said hello.</summary>
	private async Task<Socket> OpenPageAsync(Door door)
	{
		var socket = await ConnectAsync(door);
		await SendAsync(socket, Request(door));
		Assert.Equal(101, Status(await ReadAsync(socket)));
		await AskPageAsync(socket, Hello(), 1);
		return socket;
	}

	/// <summary>Reads until the answer with that number has come.</summary>
	private static async Task AskPageAsync(Socket socket, string message, int id)
	{
		await SendFrameAsync(socket, message);
		var text = new StringBuilder();
		var bytes = new byte[4096];
		while (!text.ToString().Contains($"\"id\":{id},", StringComparison.Ordinal))
		{
			var read = await socket.ReceiveAsync(bytes, TestContext.Current.CancellationToken).AsTask().WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
			Assert.NotEqual(0, read);
			text.Append(Encoding.Latin1.GetString(bytes, 0, read));
		}
	}

	/// <summary>Everybody on this PC can connect without the key, and must not be able to keep the user out by that.</summary>
	[Fact]
	public async Task WhenAllAreTaken_TheOneUnusedForLongestGoes_ButNeverAnOpenPage()
	{
		using var door = Open(connections: 3);
		using var page = await OpenPageAsync(door);
		using var first = await ConnectAsync(door);
		await SendAsync(first, Request(door, "HEAD /window.js HTTP/1.1"));
		Assert.Equal(200, Status(await ReadAsync(first)));
		using var second = await ConnectAsync(door);
		await SendAsync(second, Request(door, "HEAD /window.js HTTP/1.1"));
		Assert.Equal(200, Status(await ReadAsync(second)));
		// Now the second is the one that was not used for longer.
		await SendAsync(first, Request(door, "HEAD /window.js HTTP/1.1"));
		Assert.Equal(200, Status(await ReadAsync(first)));

		using var third = await OpenPageAsync(door);
		await ReadToTheEndAsync(second);
		await SendAsync(first, Request(door, "HEAD /window.js HTTP/1.1"));
		Assert.Equal(200, Status(await ReadAsync(first)));

		using var fourth = await OpenPageAsync(door);
		await ReadToTheEndAsync(first);

		// Only open pages are left, and all of them stay.
		using (var more = await ConnectAsync(door))
		{
			await ReadToTheEndAsync(more);
		}

		foreach (var open in (Socket[])[page, third, fourth])
		{
			await AskPageAsync(open, """{ "type": "profiles.get", "id": 2 }""", 2);
		}

		// There is room again when one of them goes.
		page.Dispose();
		await UntilAsync(() =>
		{
			using var again = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ReceiveTimeout = 1000 };
			try
			{
				again.Connect(IPAddress.Loopback, door.Port);
				again.Send(Encoding.Latin1.GetBytes(Request(door)));
				return again.Receive(new byte[1]) == 1;
			}
			catch (SocketException)
			{
				return false;
			}
		});
	}

	/// <summary>A page from elsewhere makes the browser connect under many names. That is refused, and must not push out anybody.</summary>
	[Fact]
	public async Task AsManyAsABrowserCanOpen_PushOutNobody()
	{
		using var door = Open();
		using var user = await ConnectAsync(door);
		await SendAsync(user, Request(door, "HEAD /window.js HTTP/1.1"));
		Assert.Equal(200, Status(await ReadAsync(user)));

		List<Socket> others = [];
		// Edge has 256 for files and 255 for WebSockets.
		for (var count = 0; count < 511; count++)
		{
			others.Add(await ConnectAsync(door));
			await SendAsync(others[^1], Request(door, others: "Host: elsewhere.localhost"));
		}

		Assert.Equal(403, Status(await ReadAsync(others[^1])));
		await SendAsync(user, Request(door, "HEAD /window.js HTTP/1.1"));
		Assert.Equal(200, Status(await ReadAsync(user)));
		others.ForEach(static other => other.Dispose());
	}

	private static void ConnectAndReset(int port)
	{
		using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { LingerState = new(true, 0) };
		socket.Connect(IPAddress.Loopback, port);
	}

	/// <summary>With a pause after each of them, the next one would wait for four seconds.</summary>
	[Fact]
	public async Task WhoGoesAwayAtOnce_HoldsUpNobody()
	{
		using var door = Open();
		for (var count = 0; count < 190; count++)
		{
			ConnectAndReset(door.Port);
		}

		var start = Stopwatch.GetTimestamp();
		Assert.Equal(200, Status(await AskAsync(door, Request(door, "HEAD /window.js HTTP/1.1"))));
		Assert.InRange(Stopwatch.GetElapsedTime(start), TimeSpan.Zero, TimeSpan.FromSeconds(3));
	}

	[Fact]
	public async Task TheEnd_Comes_AlsoWhileOthersGoAwayAtOnce()
	{
		int port;
		using (var free = new TcpListener(IPAddress.Loopback, 0))
		{
			free.Start();
			port = ((IPEndPoint)free.LocalEndpoint).Port;
		}

		using var listener = PageListener.Start(port);
		var taking = listener.Serve(static _ => Task.CompletedTask);
		using var some = new SemaphoreSlim(0);
		var others = Task.Run(() =>
		{
			while (!taking.IsCompleted)
			{
				try
				{
					ConnectAndReset(port);
					some.Release();
				}
				catch (SocketException)
				{
					// Nobody listens anymore.
					return;
				}
			}
		}, TestContext.Current.CancellationToken);
		for (var count = 0; count < 50; count++)
		{
			Assert.True(await some.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken));
		}

		Assert.False(taking.IsCompleted);
		listener.Dispose();
		await taking.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
		await others.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
	}

	/// <summary>The one that has it keeps it, on either address. After the end it is free at once, also with a page that was connected.</summary>
	[Fact]
	public async Task ThePort_IsForOneProgram_AndFreeAfterIt()
	{
		int port;
		using (var door = Open())
		{
			port = door.Port;
			Assert.Throws<SocketException>(() => PageListener.Start(port));
			using var page = await ConnectAsync(door);
			await SendAsync(page, Request(door));
			Assert.Equal(101, Status(await ReadAsync(page)));
			door.Dispose();
			// The page has not closed its end yet.
			using var again = PageListener.Start(port);
		}

		if (!Socket.OSSupportsIPv6)
		{
			return;
		}

		using var other = new TcpListener(IPAddress.IPv6Loopback, port);
		other.Start();
		Assert.Throws<SocketException>(() => PageListener.Start(port));
		// It doesn't keep the half of it.
		using var free = new TcpListener(IPAddress.Loopback, port);
		free.Start();
	}

	private string Hello(string? key = null) =>
		$$"""{ "type": "hello", "id": 1, "protocol": {{EditorSession.ProtocolVersion}}, "token": "{{key ?? _Address.Current}}" }""";

	private static async Task SendFrameAsync(Socket socket, string message)
	{
		var text = Encoding.UTF8.GetBytes(message);
		Assert.InRange(text.Length, 1, 0xFFFF);
		await socket.SendAsync((byte[])[0x81, 0x80 | 126, (byte)(text.Length >> 8), (byte)text.Length, 0, 0, 0, 0, ..text], TestContext.Current.CancellationToken);
	}

	/// <summary>Reads whatever comes until the app closes the connection. This end never does, nor does it answer a close.</summary>
	private static async Task ReadToTheEndAsync(Socket socket)
	{
		using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		limit.CancelAfter(Patience.Limit);
		try
		{
			while (await socket.ReceiveAsync(new byte[4096], limit.Token) > 0)
			{
			}
		}
		catch (SocketException)
		{
			// Closed while something was still on its way.
		}
	}

	/// <summary>Who has not shown the key can't keep a connection, whatever it says and although it never closes its end.</summary>
	[Theory]
	[InlineData(null)]
	[InlineData("no request")]
	[InlineData("""{ "type": "profiles.get", "id": 1 }""")]
	[InlineData("""{ "type": "hello", "id": 1, "protocol": 2, "token": "wrong" }""")]
	[InlineData("""{ "type": "hello", "id": "x" }""")]
	[InlineData("""{ "type": "hello", "id": 1, "protocol": "x", "token": "{key}" }""")]
	[InlineData("""{ "type": "\ud800" }""")]
	[InlineData("""{ "type": "hello", "id": 1, "token": "\ud800" }""")]
	[InlineData("""{ "\ud800": 1, "type": "hello" }""")]
	public async Task WhoSaysNoValidHello_IsLeft(string? said)
	{
		var limit = TimeSpan.FromMilliseconds(300);
		using var door = Open(new() { Hello = limit, Leave = limit });
		using var socket = await ConnectAsync(door);
		await SendAsync(socket, Request(door));
		Assert.Equal(101, Status(await ReadAsync(socket)));
		if (said is not null)
		{
			await SendFrameAsync(socket, said.Replace("{key}", _Address.Current, StringComparison.Ordinal));
		}

		await ReadToTheEndAsync(socket);
	}

	/// <summary>Nothing of a longer one is kept. After the hello, requests may be much longer.</summary>
	[Theory]
	[InlineData(EditorSession.MaxHelloBytes, true)]
	[InlineData(EditorSession.MaxHelloBytes + 1, false)]
	public async Task BeforeHello_NothingLongIsRead(int length, bool isRead)
	{
		using var door = Open(new() { Hello = TimeSpan.FromHours(1), Leave = TimeSpan.FromMilliseconds(300) });
		using var socket = await ConnectAsync(door);
		await SendAsync(socket, Request(door));
		Assert.Equal(101, Status(await ReadAsync(socket)));
		if (isRead)
		{
			await AskPageAsync(socket, Hello().PadRight(length), 1);
			await AskPageAsync(socket, """{ "type": "profiles.get", "id": 2 }""".PadRight(0xFFFF), 2);
			return;
		}

		await SendFrameAsync(socket, Hello().PadRight(length));
		await ReadToTheEndAsync(socket);
	}

	/// <summary>Answers to nonsense, which nobody reads, would fill the memory.</summary>
	[Fact]
	public async Task BeforeHello_TheFirstNonsenseEndsIt()
	{
		using var door = Open(new() { Hello = TimeSpan.FromHours(1), Leave = TimeSpan.FromMilliseconds(300) });
		using var socket = await ConnectAsync(door);
		await SendAsync(socket, Request(door));
		Assert.Equal(101, Status(await ReadAsync(socket)));
		await SendFrameAsync(socket, "no request");
		await ReadToTheEndAsync(socket);
	}

	/// <summary>After its hello, a page may say nothing for hours. Only a new key ends that, also if the page doesn't answer.</summary>
	[Fact]
	public async Task WhoHasSaidHello_MayBeSilent_UntilThereIsANewKey()
	{
		var clock = new ManualTimers();
		using var door = Open(new() { Clock = clock });
		using var page = await OpenPageAsync(door);
		clock.Pass(TimeSpan.FromDays(1));
		await AskPageAsync(page, """{ "type": "profiles.get", "id": 2 }""", 2);

		using var other = await OpenPageAsync(door);
		await AskPageAsync(other, """{ "type": "key.new", "id": 2 }""", 2);
		var end = ReadToTheEndAsync(page);
		await PassUntilAsync(clock, end);
		await end;
		// The one that asked for it has the new key.
		await AskPageAsync(other, """{ "type": "profiles.get", "id": 3 }""", 3);
	}

	/// <summary>A page that stays open while the app is started again goes on with the same address, without being loaded again.</summary>
	[Fact]
	public async Task AnOpenPage_FindsTheAppAgain()
	{
		using var address = new EditorAddress(Path.Combine(_Home, "data", "editor.json"));
		EditorServer Start()
		{
			var server = new EditorServer(Page, new ProfileStore(new(_Home), static () => null), address: address);
			server.Start();
			return server;
		}

		var first = Start();
		var authority = new Uri(first.Url).Authority;
		await using var host = new HostConnection(async (endpoint, cancellation) =>
		{
			var socket = new ClientWebSocket();
			socket.Options.SetRequestHeader("Origin", $"http://{authority}");
			await socket.ConnectAsync(endpoint, cancellation);
			return socket;
		});
		var changed = new SemaphoreSlim(0);
		host.LostChanged += () => changed.Release();
		await host.ConnectAsync(new($"ws://{authority}/ws"), address.Current);

		first.Dispose();
		Assert.True(await changed.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken));
		Assert.True(host.IsLost);
		using var second = Start();
		Assert.Equal(authority, new Uri(second.Url).Authority);
		Assert.True(await changed.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken));
		Assert.False(host.IsLost);
		Assert.True((await host.AskAsync("profiles.get")).TryGetProperty("profiles", out _));
	}

	[Fact]
	public void AnotherPc_FindsNothingThere()
	{
		using var door = Open();
		var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(listener => listener.Port == door.Port).ToList();
		Assert.NotEmpty(listeners);
		Assert.All(listeners, static listener => Assert.True(IPAddress.IsLoopback(listener.Address), $"{listener}"));
	}
}
