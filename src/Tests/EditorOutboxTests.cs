using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using SharpSticks.App;

namespace SharpSticks.Tests;

/// <summary>What one page of the editor is sent, and what happens if it is slow or gone.</summary>
public sealed class EditorOutboxTests
{
	private const string Dropped = """{"type":"events.dropped"}""";

	/// <summary>Takes a message when the test lets it. Looks at the bytes only then, as a real socket may.</summary>
	private sealed class SlowSocket : WebSocket
	{
		private readonly SemaphoreSlim _Allowed = new(0);
		private readonly BlockingCollection<string> _Taken = [];
		private volatile Exception? _Failure;

		public SemaphoreSlim Asked { get; } = new(0);
		public ConcurrentQueue<WebSocketMessageType> Types { get; } = [];
		public void Allow(int count = 1) => _Allowed.Release(count);

		public void Fail(Exception failure)
		{
			_Failure = failure;
			_Allowed.Release();
		}

		public string Next() => _Taken.TryTake(out var text, Patience.Limit) ? text : throw new TimeoutException();

		public override async ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
		{
			Asked.Release();
			await _Allowed.WaitAsync(cancellationToken);
			if (_Failure is { } failure)
			{
				throw failure;
			}

			Types.Enqueue(messageType);
			_Taken.Add(Encoding.UTF8.GetString(buffer.Span), cancellationToken);
		}

		public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
			SendAsync(buffer.AsMemory(), messageType, endOfMessage, cancellationToken).AsTask();

		public override WebSocketCloseStatus? CloseStatus => null;
		public override string? CloseStatusDescription => null;
		public override WebSocketState State => WebSocketState.Open;
		public override string? SubProtocol => null;
		public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) => throw new NotSupportedException();
		public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
		public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;

		public override void Abort()
		{
		}

		public override void Dispose()
		{
		}
	}

	private readonly SlowSocket _Socket = new();
	private readonly EditorOutbox _Outbox;
	private readonly Task _Sending;

	public EditorOutboxTests()
	{
		_Outbox = new(_Socket);
		_Sending = _Outbox.SendAllAsync();
	}

	private void Live(string text) => _Outbox.PushLive(Encoding.UTF8.GetBytes(text));

	private async Task EndAsync()
	{
		_Outbox.Complete();
		await _Sending.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
	}

	[Fact]
	public async Task RepliesEventsAndValues_KeepTheirOrder()
	{
		_Outbox.Answer("reply 1");
		Live("values 1");
		_Outbox.Push("event 1");
		Live("values 2, which are longer than the first ones");
		_Outbox.Answer("reply 2");
		Live("3");

		_Socket.Allow(6);
		await EndAsync();

		Assert.Equal(["reply 1", "values 1", "event 1", "values 2, which are longer than the first ones", "reply 2", "3"],
			Enumerable.Range(0, 6).Select(_ => _Socket.Next()));
	}

	/// <summary>The array of a message is used again for another one, but not while the socket still has it.</summary>
	[Fact]
	public async Task ValuesThatWait_StayAsTheyWere()
	{
		var same = new byte[8];
		for (var number = 0; number < 100; number++)
		{
			// The caller's buffer has other values by the time that these are sent.
			Encoding.UTF8.GetBytes($"values {number % 10}", same);
			_Outbox.PushLive(same);
			if (number % 3 == 0)
			{
				_Socket.Allow();
			}
		}

		_Socket.Allow(100);
		await EndAsync();

		Assert.All(Enumerable.Range(0, 100), number => Assert.Equal($"values {number % 10}", _Socket.Next()));
	}

	[Fact]
	public async Task SlowPage_LosesEventsButNoReplies_AndIsToldAfterTheLastOne()
	{
		Live("first");
		// It is on its way and doesn't wait anymore.
		Assert.True(await _Socket.Asked.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken));
		for (var number = 0; number < EditorOutbox.MaxWaitingEvents; number++)
		{
			Live($"values {number}");
		}

		Live("lost");
		_Outbox.Push("lost too");
		_Outbox.Answer("reply");
		_Socket.Allow(int.MaxValue / 2);

		Assert.Equal("first", _Socket.Next());
		Assert.All(Enumerable.Range(0, EditorOutbox.MaxWaitingEvents), number => Assert.Equal($"values {number}", _Socket.Next()));
		Assert.Equal("reply", _Socket.Next());
		Assert.Equal(Dropped, _Socket.Next());

		// It has caught up.
		Live("after that");
		Assert.Equal("after that", _Socket.Next());
		await EndAsync();
	}

	/// <summary>Without it the page couldn't read any of the values that come later, so it isn't lost as they are.</summary>
	[Fact]
	public async Task SlowPage_StillGetsWhatTheNextValuesAreAbout()
	{
		Live("first");
		Assert.True(await _Socket.Asked.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken));
		for (var number = 0; number < EditorOutbox.MaxWaitingEvents; number++)
		{
			Live("values");
		}

		Live("lost");
		Live("\u0001 the layout");
		Live("lost too");
		_Socket.Allow(int.MaxValue / 2);

		Assert.Equal("first", _Socket.Next());
		Assert.All(Enumerable.Range(0, EditorOutbox.MaxWaitingEvents), _ => Assert.Equal("values", _Socket.Next()));
		Assert.Equal("\u0001 the layout", _Socket.Next());
		Assert.Equal(Dropped, _Socket.Next());
		await EndAsync();
	}

	/// <summary>A page tells the two apart by that, without a look at the content.</summary>
	[Fact]
	public async Task Values_AreBinary_AndAllElseIsText()
	{
		_Outbox.Answer("reply");
		Live("values");
		_Outbox.Push("event");
		_Socket.Allow(3);
		await EndAsync();

		Assert.Equal([WebSocketMessageType.Text, WebSocketMessageType.Binary, WebSocketMessageType.Text], _Socket.Types);
	}

	[Fact]
	public async Task SlowPage_HoldsUpNoOther()
	{
		var fast = new SlowSocket();
		fast.Allow(int.MaxValue / 2);
		var other = new EditorOutbox(fast);
		var sending = other.SendAllAsync();

		for (var number = 0; number < 1000; number++)
		{
			var values = Encoding.UTF8.GetBytes($"values {number}");
			_Outbox.PushLive(values);
			other.PushLive(values);
			Assert.Equal($"values {number}", fast.Next());
		}

		other.Complete();
		await sending.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
		_Socket.Allow(int.MaxValue / 2);
		await EndAsync();
	}

	[Fact]
	public async Task PageThatIsGone_EndsTheSending_AndTakesNothingMore()
	{
		Live("first");
		Live("second");
		_Outbox.Answer("reply");
		_Socket.Fail(new WebSocketException());

		await _Sending.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
		Live("too late");
		_Outbox.Answer("too late");

		await EndAsync();
	}
}
