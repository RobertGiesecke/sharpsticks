using System.Net.WebSockets;
using System.Text;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>While somebody moves a control of a curve of own code, the app only passes the steps on. See <see cref="LiveGarbageTests"/>.</summary>
public sealed class PartGarbageTests : CustomBuildTestBase
{
	[Fact]
	public Task Steps_LeaveNothingToCollect() => LiveGarbageTests.CountAsync($"{typeof(PartGarbageTests).FullName}.{nameof(Run)}", 1);

	/// <summary>The same with a real connection, which has its own way to send and to receive.</summary>
	[Fact]
	public Task Steps_LeaveNothingToCollect_OverARealConnection() => LiveGarbageTests.CountAsync($"{typeof(PartGarbageTests).FullName}.{nameof(RunOverSocket)}", 1);

	/// <inheritdoc cref="Run"/>
	[Fact(Explicit = true)]
	public async Task RunOverSocket()
	{
		CreateGlobal();
		var question = new PartHeader(PartMessageKind.Step, SimulatedKind.Modifier, 1, 21);
		var writer = new PartAnswerWriter();
		writer.Answer(PartMessage.Step(question, new(), 4, []), [], static (_, _) => new(0.25, null), null);
		_StartProxy = () => new FakeProxy { Stepped = writer.Written.ToArray() };
		var store = new ProfileStore(new(ProfileFolder), static () => null);
		store.Create("Test", ProfileTestData.Json(ProfileTestData.AxisRoute()));
		var address = new EditorAddress();
		using var server = new EditorServer(ProfileFolder, store, services: new() { Custom = _Custom, Builds = _Builds }, address: address);
		server.Start();
		using var page = new SocketPage(server, static _ => true);
		page.Send($$"""{ "type": "hello", "id": 1, "protocol": {{EditorSession.ProtocolVersion}}, "token": "{{address.Current}}" }""");
		page.Send("""{ "type": "modifier.open", "id": 20, "profile": "test", "modifier": { "kind": "custom", "type": "test.moody", "values": { } } }""");
		await Until(() => page.Text.Contains("\"inputs\""));
		var step = PartMessage.Step(question, new() { Value = 0.5 }, 4, []);

		await LiveGarbageTests.MeasureAsync(count =>
		{
			for (var number = 0; number < count; number++)
			{
				page.Send(step);
				Assert.True(page.Received.Wait(_Patience), page.Text);
			}
		});

		Assert.Equal(writer.Written.ToArray(), page.Last[..PartMessage.SteppedSize]);
	}

	/// <summary>From the message of a page through the session and the pipe to the program, and back to the socket of the page.</summary>
	[Fact(Explicit = true)]
	public async Task Run()
	{
		CreateGlobal();
		var question = new PartHeader(PartMessageKind.Step, SimulatedKind.Modifier, 1, 21);
		var writer = new PartAnswerWriter();
		writer.Answer(PartMessage.Step(question, new(), 4, []), [], static (_, _) => new(0.25, null), null);
		_StartProxy = () => new FakeProxy { Stepped = writer.Written.ToArray() };
		var socket = new Page();
		var outbox = new EditorOutbox(socket);
		var store = new ProfileStore(new(ProfileFolder), static () => null);
		store.Create("Test", ProfileTestData.Json(ProfileTestData.AxisRoute()));
		using var session = new EditorSession(store, "secret", null) { Services = new() { Custom = _Custom, Builds = _Builds }, Answer = outbox.Answer, Push = outbox.Push, Parts = outbox };
		var sending = outbox.SendAllAsync();
		session.Handle(EditorHello.Text);
		session.Handle("""{ "type": "modifier.open", "id": 20, "profile": "test", "modifier": { "kind": "custom", "type": "test.moody", "values": { } } }""");
		await Until(() => socket.Text.Contains("\"inputs\""));
		var step = PartMessage.Step(question, new() { Value = 0.5 }, 4, []);

		await LiveGarbageTests.MeasureAsync(count =>
		{
			for (var number = 0; number < count; number++)
			{
				Assert.True(session.HandlePart(step));
				Assert.True(socket.Received.Wait(_Patience), socket.Text);
			}
		});

		Assert.Equal(writer.Written.ToArray(), socket.Last);
		outbox.Complete();
		await sending;
	}

	private sealed class Page : WebSocket
	{
		/// <summary>The last one.</summary>
		public volatile string Text = string.Empty;

		public byte[] Last { get; } = new byte[PartMessage.SteppedSize];
		public SemaphoreSlim Received { get; } = new(0);

		public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
		{
			if (messageType == WebSocketMessageType.Text)
			{
				Text = Encoding.UTF8.GetString(buffer.Span);
			}
			else
			{
				buffer.Span.CopyTo(Last);
				Received.Release();
			}

			return ValueTask.CompletedTask;
		}

		public override WebSocketCloseStatus? CloseStatus => null;
		public override string? CloseStatusDescription => null;
		public override WebSocketState State => WebSocketState.Open;
		public override string? SubProtocol => null;
		public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) => throw new NotSupportedException();
		public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) => throw new NotSupportedException();
		public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => throw new NotSupportedException();
		public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => throw new NotSupportedException();
		public override void Abort() { }
		public override void Dispose() { }
	}
}
