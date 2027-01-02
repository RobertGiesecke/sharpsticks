using System.Net.WebSockets;
using System.Text;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What the app does when it is ended from the editor.</summary>
public sealed class EditorQuitTests : IDisposable
{
	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks quit").FullName;

	public void Dispose() => Directory.Delete(_Home, recursive: true);

	[Fact]
	public async Task TheProfilesStopFirst_ThenThePagesKnow_ThenItEnds_AndOnlyOnce()
	{
		List<string> log = [];
		var stopped = new TaskCompletionSource();
		var quit = new EditorQuit(async () =>
		{
			log.Add("stop");
			await stopped.Task;
		})
		{
			LeavePages = () =>
			{
				log.Add("pages");
				return Task.CompletedTask;
			},
		};
		quit.Begin();
		quit.Begin();
		Assert.False(quit.Ended.IsCompleted);
		stopped.SetResult();
		await quit.Ended.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
		Assert.Equal(["stop", "pages"], log);
	}

	[Fact]
	public async Task WhateverGoesWrong_ItEnds()
	{
		var quit = new EditorQuit(static () => throw new InvalidOperationException()) { LeavePages = static () => throw new InvalidOperationException() };
		quit.Begin();
		await quit.Ended.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
	}

	[Fact]
	public async Task APageThatIsConnected_GetsTheAnswer_AndThenTheEnd()
	{
		File.WriteAllText(Path.Combine(_Home, "Test.sharpsticks.json"), Json(ButtonRoute));
		File.WriteAllText(Path.Combine(_Home, "index.html"), "<html></html>");
		var quit = new EditorQuit(static () => Task.CompletedTask);
		using var address = new EditorAddress(Path.Combine(_Home, "data", "editor.json"));
		using var server = new EditorServer(_Home, new ProfileStore(new(_Home), static () => null), services: new() { Quit = quit.Begin }, address: address);
		quit.LeavePages = server.EndAsync;
		server.Start();

		var authority = new Uri(server.Url).Authority;
		using var page = new ClientWebSocket();
		page.Options.SetRequestHeader("Origin", $"http://{authority}");
		await page.ConnectAsync(new($"ws://{authority}/ws"), TestContext.Current.CancellationToken);
		await SendAsync($$"""{ "type": "hello", "id": 1, "token": "{{address.Current}}", "protocol": {{EditorSession.ProtocolVersion}} }""");
		await SendAsync("""{ "type": "app.quit", "id": 2 }""");

		List<string> got = [];
		while (await ReceiveAsync() is { } text)
		{
			got.Add(text);
		}

		Assert.Equal(EditorSession.EndedMessage, got[^1]);
		await page.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, TestContext.Current.CancellationToken);
		await quit.Ended.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);

		Task SendAsync(string text) => page.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, TestContext.Current.CancellationToken);

		async Task<string?> ReceiveAsync()
		{
			var buffer = new byte[64 * 1024];
			var length = 0;
			while (true)
			{
				var part = await page.ReceiveAsync(buffer.AsMemory(length), TestContext.Current.CancellationToken);
				length += part.Count;
				if (part.MessageType == WebSocketMessageType.Close)
				{
					return null;
				}

				if (part.EndOfMessage)
				{
					return Encoding.UTF8.GetString(buffer, 0, length);
				}
			}
		}
	}
}
