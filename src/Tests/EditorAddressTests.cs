using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>The port and the key in the editor's address, which stay the same, and who is let in with them.</summary>
public sealed class EditorAddressTests : IDisposable
{
	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks address").FullName;

	public EditorAddressTests()
	{
		Directory.CreateDirectory(Profiles);
		File.WriteAllText(Path.Combine(Profiles, "Test.sharpsticks.json"), Json(ButtonRoute));
		Directory.CreateDirectory(Path.Combine(Page, "icons"));
		File.WriteAllText(Path.Combine(Page, "index.html"), "<html></html>");
		File.WriteAllText(Path.Combine(Page, "manifest.webmanifest"), """{ "start_url": "/" }""");
		File.WriteAllText(Path.Combine(Page, "icons", "icon-192.png"), "a picture");
	}

	private string Profiles => Path.Combine(_Home, "profiles");
	private string Page => Path.Combine(_Home, "page");
	private string AddressFile => Path.Combine(_Home, "data", "editor.json");

	public void Dispose() => Directory.Delete(_Home, recursive: true);

	private EditorServer Serve(EditorAddress address, IProfileStore? store = null)
	{
		var server = new EditorServer(Page, store ?? new ProfileStore(new(Profiles), static () => null), services: new() { Key = address }, pictures: new(Profiles), address: address);
		server.Start();
		return server;
	}

	private static async Task<(ClientWebSocket Socket, JsonNode Hello)> ConnectAsync(EditorServer server, string key)
	{
		var address = new Uri(server.Url);
		var socket = new ClientWebSocket();
		socket.Options.SetRequestHeader("Origin", address.GetLeftPart(UriPartial.Authority));
		await socket.ConnectAsync(new($"ws://{address.Authority}/ws"), TestContext.Current.CancellationToken);
		return (socket, await AskAsync(socket, new() { ["type"] = "hello", ["id"] = 1, ["protocol"] = EditorSession.ProtocolVersion, ["token"] = key }));
	}

	private static async Task<JsonNode> AskAsync(ClientWebSocket socket, JsonObject request)
	{
		await socket.SendAsync(Encoding.UTF8.GetBytes(request.ToJsonString()), WebSocketMessageType.Text, true, TestContext.Current.CancellationToken);
		while (true)
		{
			var message = JsonNode.Parse(await ReceiveAsync(socket) ?? throw new InvalidOperationException("The connection was closed."))!;
			if (message["id"] is not null)
			{
				return message;
			}
		}
	}

	/// <summary>Null when the app closes the connection.</summary>
	private static async Task<string?> ReceiveAsync(ClientWebSocket socket)
	{
		var text = new MemoryStream();
		var buffer = new byte[16 * 1024];
		while (true)
		{
			var part = await socket.ReceiveAsync(buffer, TestContext.Current.CancellationToken);
			if (part.MessageType == WebSocketMessageType.Close)
			{
				return null;
			}

			text.Write(buffer, 0, part.Count);
			if (part.EndOfMessage)
			{
				return Encoding.UTF8.GetString(text.ToArray());
			}
		}
	}

	[Fact]
	public void TheAddress_IsTheSame_AtEveryStart()
	{
		string Start()
		{
			using var address = new EditorAddress(AddressFile);
			using var server = Serve(address);
			return server.Url;
		}

		var first = Start();
		Assert.Equal(first, Start());
		Assert.InRange(new Uri(first).Port, 20000, 32767);
		Assert.Equal(64, first.Split("#token=")[1].Length);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void APortThatIsInUse_IsReplacedForOneRunOnly(bool isOnAllAddresses)
	{
		using var address = new EditorAddress(AddressFile);
		string kept;
		using (var server = Serve(address))
		{
			kept = server.Url;
		}

		var stored = File.ReadAllText(AddressFile);
		using (var other = new TcpListener(isOnAllAddresses ? IPAddress.Any : IPAddress.Loopback, address.Port))
		{
			other.Start();
			using var server = Serve(address);
			Assert.NotEqual(kept, server.Url);
			Assert.Equal(stored, File.ReadAllText(AddressFile));
		}

		using var again = Serve(address);
		Assert.Equal(kept, again.Url);
	}

	[Fact]
	public void WithANewKeyAtEveryStart_ThePortStays()
	{
		string first;
		int port;
		using (var address = new EditorAddress(AddressFile))
		{
			using (Serve(address))
			{
			}

			(first, port) = (address.Current, address.Port);
			address.RenewAtStart(true);
			Assert.Equal(first, address.Current);
		}

		Assert.DoesNotContain(first, File.ReadAllText(AddressFile), StringComparison.Ordinal);
		string second;
		using (var address = new EditorAddress(AddressFile))
		{
			second = address.Current;
			Assert.True(address.IsNewAtStart);
			Assert.NotEqual(first, second);
			Assert.Equal(port, address.Port);
			Assert.DoesNotContain(second, File.ReadAllText(AddressFile), StringComparison.Ordinal);

			// The one that is valid now is kept.
			address.RenewAtStart(false);
		}

		using var last = new EditorAddress(AddressFile);
		Assert.Equal(second, last.Current);
	}

	[Theory]
	[InlineData("")]
	[InlineData("null")]
	[InlineData("no JSON")]
	[InlineData("""{ "port": "many" }""")]
	[InlineData("""{ "port": 80, "key": "secret" }""")]
	[InlineData("""{ "port": 70000, "key": "" }""")]
	public void ADamagedFile_GetsANewAddress(string text)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(AddressFile)!);
		File.WriteAllText(AddressFile, text);
		string key;
		using (var address = new EditorAddress(AddressFile))
		{
			key = address.Current;
			Assert.Equal(0, address.Port);
			Assert.Equal(64, key.Length);
		}

		using var again = new EditorAddress(AddressFile);
		Assert.Equal(key, again.Current);
	}

	[Fact]
	public void ASecondCopy_WithTheSameFile_ChangesNothingInIt()
	{
		using var first = new EditorAddress(AddressFile);
		using var server = Serve(first);
		var stored = File.ReadAllText(AddressFile);

		using var second = new EditorAddress(AddressFile);
		using var other = Serve(second);
		second.MakeNew();
		second.RenewAtStart(true);
		Assert.False(second.IsKept);
		Assert.NotEqual(server.Url, other.Url);
		Assert.Equal(stored, File.ReadAllText(AddressFile));
	}

	[Fact]
	public void TheAppAndTheCommand_AndATestRun_HaveFilesOfTheirOwn()
	{
		var data = Path.Combine(_Home, "data");
		string[] files =
		[
			EditorAddress.PathOf(EditorAddress.App, null, null, data),
			EditorAddress.PathOf(EditorAddress.Command, null, null, data),
			EditorAddress.PathOf(EditorAddress.App, null, Profiles, data),
			EditorAddress.PathOf(EditorAddress.Command, Path.Combine(_Home, "one.json"), Profiles, data),
			EditorAddress.PathOf(EditorAddress.Command, Path.Combine(_Home, "two.json"), Profiles, data),
		];
		Assert.Equal(files.Length, files.Distinct().Count());
		Assert.Equal(Path.Combine(data, "SharpSticks", "editor.json"), files[0]);
		// The folder with the profiles is what people copy and share.
		Assert.DoesNotContain(files, file => file.StartsWith(Profiles + Path.DirectorySeparatorChar, StringComparison.Ordinal));
	}

	[Fact]
	public void OnlyTheUser_CanReadTheFile()
	{
		using var address = new EditorAddress(AddressFile);
		if (OperatingSystem.IsWindows())
		{
			OnWindows();
		}
		else
		{
			Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(AddressFile));
		}

		[SupportedOSPlatform("windows")]
		void OnWindows()
		{
			using var user = WindowsIdentity.GetCurrent();
			var rules = new FileInfo(AddressFile).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
			Assert.Equal(user.User, Assert.Single(rules).IdentityReference);
		}
	}

	[Fact]
	public async Task ANewKey_LetsOnlyTheWindowGoOnThatMadeIt()
	{
		using var address = new EditorAddress(AddressFile);
		using var server = Serve(address);
		var old = address.Current;
		var (asking, _) = await ConnectAsync(server, old);
		var (other, hello) = await ConnectAsync(server, old);
		Assert.NotEqual("error", hello["type"]!.GetValue<string>());

		var made = (await AskAsync(asking, new() { ["type"] = "key.new", ["id"] = 2 }))["key"]!.GetValue<string>();
		Assert.Equal(address.Current, made);
		Assert.NotEqual(old, made);

		// The other window is told at once, without asking for anything.
		while (await ReceiveAsync(other) is { } message)
		{
			Assert.DoesNotContain(made, message, StringComparison.Ordinal);
		}

		Assert.Equal(WebSocketCloseStatus.PolicyViolation, other.CloseStatus);
		var (late, refused) = await ConnectAsync(server, old);
		Assert.Equal("hello.token", refused["code"]!.GetValue<string>());
		Assert.StartsWith("This link is out of date.", refused["message"]!.GetValue<string>(), StringComparison.Ordinal);

		Assert.Null((await AskAsync(asking, new() { ["type"] = "profiles.get", ["id"] = 3 }))["code"]);
		var (reloaded, welcome) = await ConnectAsync(server, made);
		Assert.NotEqual("error", welcome["type"]!.GetValue<string>());
		foreach (var socket in (ClientWebSocket[])[asking, other, late, reloaded])
		{
			socket.Dispose();
		}

		server.Dispose();
		address.Dispose();
		using var next = new EditorAddress(AddressFile);
		Assert.Equal(made, next.Current);
	}

	[Fact]
	public void TheKey_IsInNoProfile_NoVersion_AndNoOtherAnswer()
	{
		using var address = new EditorAddress(AddressFile);
		var store = new ProfileStore(new(Profiles), static () => null);
		using var session = new EditorSession(store, () => address.Current) { Services = new() { Key = address } };
		List<string> said = [];
		string Ask(JsonObject request)
		{
			var reply = session.Handle(request.ToJsonString());
			said.Add(reply);
			return reply;
		}

		Ask(new() { ["type"] = "hello", ["id"] = 1, ["protocol"] = EditorSession.ProtocolVersion, ["token"] = address.Current });
		var keys = new List<string> { address.Current };
		keys.Add(JsonNode.Parse(session.Handle("""{ "type": "key.new", "id": 2 }"""))!["key"]!.GetValue<string>());
		var profile = JsonNode.Parse(Ask(new() { ["type"] = "profile.get", ["id"] = 3, ["profile"] = "test" }))!;
		Ask(new() { ["type"] = "profile.apply", ["id"] = 4, ["profile"] = "test", ["baseRevision"] = profile["revision"]!.DeepClone(), ["document"] = profile["document"]!.DeepClone() });
		foreach (var type in (string[])["profiles.get", "versions.list", "key.get", "settings.get"])
		{
			Ask(new() { ["type"] = type, ["id"] = 5, ["profile"] = "test" });
		}

		Ask(new() { ["type"] = "key.atStart", ["id"] = 6, ["on"] = false });
		var files = Directory.GetFiles(_Home, "*", SearchOption.AllDirectories).Where(file => file != AddressFile && !file.EndsWith(".lock", StringComparison.Ordinal)).ToList();
		Assert.Contains(files, file => file.Contains("versions", StringComparison.Ordinal));
		foreach (var key in keys)
		{
			Assert.All(said, reply => Assert.DoesNotContain(key, reply, StringComparison.Ordinal));
			Assert.All(files, file => Assert.DoesNotContain(key, File.ReadAllText(file), StringComparison.Ordinal));
		}
	}

	[Fact]
	public void WhereNoKeyIsKept_ItCanNotBeChanged()
	{
		using var session = new EditorSession(new ProfileStore(new(Profiles), static () => null), "secret");
		session.Handle(EditorHello.Text);
		Assert.All(["key.get", "key.new", "key.atStart"], type =>
			Assert.Equal("key.unavailable", JsonNode.Parse(session.Handle(new JsonObject { ["type"] = type, ["id"] = 2, ["on"] = true }.ToJsonString()))!["code"]!.GetValue<string>()));
	}

	[Theory]
	[InlineData("")]
	[InlineData("manifest.webmanifest")]
	[InlineData("icons/icon-192.png")]
	[InlineData("pictures")]
	[InlineData("ws")]
	public async Task AForeignHost_GetsNothing(string path)
	{
		using var server = Serve(new());
		var port = new Uri(server.Url).Port;
		foreach (var host in (string[])[$"elsewhere.example:{port}", "elsewhere.example", $"127.0.0.1:{port}", "localhost", $"localhost.elsewhere.example:{port}"])
		{
			using var client = new HttpClient();
			var request = new HttpRequestMessage(HttpMethod.Get, $"http://localhost:{port}/{path}") { Headers = { Host = host } };
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", server.Url.Split("#token=")[1]);
			var reply = await client.SendAsync(request, TestContext.Current.CancellationToken);
			// Windows refuses some of them before the app sees them.
			Assert.Contains(reply.StatusCode, (HttpStatusCode[])[HttpStatusCode.Forbidden, HttpStatusCode.BadRequest, HttpStatusCode.NotFound]);
		}
	}

	[Theory]
	[InlineData("http://elsewhere.example")]
	[InlineData("http://localhost")]
	[InlineData("https://localhost:{port}")]
	[InlineData("http://127.0.0.1:{port}")]
	[InlineData("null")]
	[InlineData(null)]
	public async Task TheSocket_IsOnlyForThePageItself(string? origin)
	{
		using var server = Serve(new());
		var port = new Uri(server.Url).Port;
		using var socket = new ClientWebSocket();
		socket.Options.CollectHttpResponseDetails = true;
		if (origin is not null)
		{
			socket.Options.SetRequestHeader("Origin", origin.Replace("{port}", $"{port}", StringComparison.Ordinal));
		}

		await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(new($"ws://localhost:{port}/ws"), TestContext.Current.CancellationToken));
		Assert.Equal(HttpStatusCode.Forbidden, socket.HttpStatusCode);
	}

	[Fact]
	public async Task ToAForeignPage_TheFilesSayNothingOfTheUser_AndThePicturesAreRefused()
	{
		using var address = new EditorAddress(AddressFile);
		using var server = Serve(address);
		using var client = new HttpClient { BaseAddress = new(server.Url.Split('#')[0]) };
		async Task<HttpResponseMessage> Get(string path)
		{
			var request = new HttpRequestMessage(HttpMethod.Get, path);
			request.Headers.Add("Origin", "http://elsewhere.example");
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", address.Current);
			return await client.SendAsync(request, TestContext.Current.CancellationToken);
		}

		Assert.Equal(HttpStatusCode.Forbidden, (await Get("pictures/" + new string('a', 64) + ".webp")).StatusCode);

		// The page, the manifest and the icons come without a key. They are the same for everybody, and no other page is allowed to read them.
		foreach (var path in (string[])["", "manifest.webmanifest", "icons/icon-192.png"])
		{
			var reply = await Get(path);
			Assert.Equal(File.ReadAllText(Path.Combine(Page, path.Length == 0 ? "index.html" : path)), await reply.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
			Assert.False(reply.Headers.Contains("Access-Control-Allow-Origin"));
			Assert.DoesNotContain(reply.Headers.Concat(reply.Content.Headers).SelectMany(static header => header.Value), value => value.Contains(address.Current, StringComparison.Ordinal));
		}

		Assert.Equal("application/manifest+json", (await Get("manifest.webmanifest")).Content.Headers.ContentType!.MediaType);
	}
}