using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>The package files that a page sends: what the app keeps of them, and who may send one.</summary>
public sealed class SentPackageTests : IDisposable
{
	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks sent").FullName;
	private string Sent => Path.Combine(_Folder, "sent");
	private string[] Files => Directory.Exists(Sent) ? Directory.GetFiles(Sent) : [];

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	private static readonly byte[] _Content = [..Enumerable.Range(0, 200_000).Select(static number => (byte)(number * 7))];

	[Fact]
	public async Task AFile_IsKept_UntilItIsTaken()
	{
		var packages = new SentPackages(Sent);
		var name = await packages.SaveAsync(new MemoryStream(_Content), _Content.Length);
		var path = packages.Find(name)!;
		Assert.Equal(_Content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
		Assert.Equal((Sent, ".nupkg"), (Path.GetDirectoryName(path), Path.GetExtension(path)));

		packages.Remove(name);
		Assert.Null(packages.Find(name));
		Assert.Empty(Files);
	}

	/// <summary>The name comes from the page, and would be a part of a path.</summary>
	[Theory]
	[InlineData("")]
	[InlineData("../other")]
	[InlineData(@"C:\Downloads\other")]
	[InlineData("0123456789ABCDEF0123456789ABCDEF")]
	[InlineData("0123456789abcdef0123456789abcdef")]
	public async Task OnlyAName_ThatTheAppHasGiven_FindsAFile(string name)
	{
		var packages = new SentPackages(Sent);
		await packages.SaveAsync(new MemoryStream(_Content), _Content.Length);
		var other = Path.Combine(_Folder, "other.nupkg");
		await File.WriteAllTextAsync(other, "other", TestContext.Current.CancellationToken);

		Assert.Null(packages.Find(name));
		packages.Remove(name);
		Assert.True(File.Exists(other));
		Assert.Single(Files);
	}

	[Fact]
	public async Task WhatNobodyHasTaken_GoesAwayWithALaterOne_AndHalfAFileAtOnce()
	{
		var packages = new SentPackages(Sent);
		var forgotten = await packages.SaveAsync(new MemoryStream(_Content), _Content.Length);
		var asked = await packages.SaveAsync(new MemoryStream(_Content), _Content.Length);
		File.SetLastWriteTimeUtc(packages.Find(forgotten)!, DateTime.UtcNow.AddHours(-2));

		await Assert.ThrowsAsync<EndOfStreamException>(() => packages.SaveAsync(new MemoryStream(_Content), _Content.Length + 1));

		Assert.Equal([packages.Find(asked)!], Files);

		// The app does it too when it starts, because there may be no later one.
		File.SetLastWriteTimeUtc(packages.Find(asked)!, DateTime.UtcNow.AddHours(-2));
		using var server = new EditorServer(_Folder, new ProfileStore(new(_Folder), static () => null)) { Packages = packages };
		server.Start();
		Assert.Empty(Files);
	}

	[Fact]
	public async Task TheApp_TakesAPackage_OnlyWithTheToken()
	{
		var root = Directory.CreateDirectory(Path.Combine(_Folder, "page")).FullName;
		await File.WriteAllTextAsync(Path.Combine(root, "index.html"), "<html></html>", TestContext.Current.CancellationToken);
		var packages = new SentPackages(Sent);
		using var server = new EditorServer(root, new ProfileStore(new(_Folder), static () => null)) { Packages = packages };
		server.Start();
		var address = new Uri(server.Url.Split('#')[0]);
		var token = server.Url.Split("#token=")[1];
		using var client = new HttpClient { BaseAddress = address };

		async Task<(HttpStatusCode Status, string Body)> Send(HttpMethod method, string? with, byte[]? body = null, string? origin = null)
		{
			using var request = new HttpRequestMessage(method, "packages") { Content = body is null ? null : new ByteArrayContent(body) };
			request.Headers.Authorization = with is null ? null : new AuthenticationHeaderValue("Bearer", with);
			if (origin is not null)
			{
				request.Headers.Add("Origin", origin);
			}

			using var reply = await client.SendAsync(request, TestContext.Current.CancellationToken);
			return (reply.StatusCode, await reply.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
		}

		Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, null, _Content)).Status);
		Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, "wrong", _Content)).Status);
		Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, token, _Content, "http://elsewhere.example")).Status);
		Assert.Equal(HttpStatusCode.MethodNotAllowed, (await Send(HttpMethod.Get, token)).Status);
		Assert.Equal((HttpStatusCode.UnprocessableEntity, """{"message":"The file is empty."}"""), await Send(HttpMethod.Post, token, []));
		Assert.Empty(Files);

		var (status, reply) = await Send(HttpMethod.Post, token, _Content, address.GetLeftPart(UriPartial.Authority));
		Assert.Equal(HttpStatusCode.OK, status);
		using var json = JsonDocument.Parse(reply);
		Assert.Equal(_Content, await File.ReadAllBytesAsync(packages.Find(json.RootElement.GetProperty("file").GetString()!)!, TestContext.Current.CancellationToken));
	}

	/// <summary>It is refused by its length, before any of it is read.</summary>
	[Fact]
	public async Task TheApp_TakesNoPackage_ThatIsTooLarge()
	{
		var root = Directory.CreateDirectory(Path.Combine(_Folder, "page")).FullName;
		await File.WriteAllTextAsync(Path.Combine(root, "index.html"), "<html></html>", TestContext.Current.CancellationToken);
		using var server = new EditorServer(root, new ProfileStore(new(_Folder), static () => null)) { Packages = new(Sent) };
		server.Start();
		var address = new Uri(server.Url.Split('#')[0]);

		using var connection = new System.Net.Sockets.TcpClient();
		await connection.ConnectAsync("localhost", address.Port, TestContext.Current.CancellationToken);
		await using var stream = connection.GetStream();
		await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
			$"POST /packages HTTP/1.1\r\nHost: localhost:{address.Port}\r\nAuthorization: Bearer {server.Url.Split("#token=")[1]}\r\nContent-Length: {ISentPackages.MaxBytes + 1}\r\n\r\n"), TestContext.Current.CancellationToken);
		using var reader = new StreamReader(stream);
		Assert.StartsWith("HTTP/1.1 422", await reader.ReadLineAsync(TestContext.Current.CancellationToken));
		Assert.Empty(Files);
	}
}