using System.Net.WebSockets;
using SharpSticks.ProfileEditor;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>
/// How the page finds the app again. A browser may let the next WebSocket wait after one that failed, so none is opened
/// while the app is gone.
/// </summary>
public sealed class HostConnectionTests : IAsyncDisposable
{
	private static readonly Uri _Endpoint = new("ws://localhost:1/ws");
	private static readonly TimeSpan _Pause = TimeSpan.FromSeconds(2);

	private readonly EditorHost _App = new(EditorProfiles.Flight);
	private readonly ManualTimers _Clock = new();
	private readonly HostConnection _Page;
	private volatile bool _Answers = true;
	private volatile bool _TakesSockets = true;
	private volatile int _Asked;
	private volatile int _Opened;

	public HostConnectionTests() => _Page = new((_, _) =>
	{
		_Opened++;
		return _TakesSockets ? Task.FromResult(_App.Connect()) : throw new WebSocketException(WebSocketError.Faulted);
	}, _Clock, () =>
	{
		_Asked++;
		return Task.FromResult(_Answers);
	});

	public async ValueTask DisposeAsync()
	{
		await _Page.DisposeAsync();
		_App.Dispose();
	}

	private static async Task UntilAsync(Func<bool> isDone)
	{
		for (var until = DateTime.UtcNow + Patience.Limit; !isDone(); await Task.Delay(1, TestContext.Current.CancellationToken))
		{
			Assert.True(DateTime.UtcNow < until, "It took too long.");
		}
	}

	/// <summary>Lets the pause pass, and returns when the page has asked whether the app is there.</summary>
	private async Task AskNextAsync()
	{
		await UntilAsync(() => _Clock.Waiting == 1);
		var asked = _Asked;
		_Clock.Pass(_Pause - TimeSpan.FromMilliseconds(1));
		Assert.Equal((1, asked), (_Clock.Waiting, _Asked));
		_Clock.Pass(TimeSpan.FromMilliseconds(1));
		await UntilAsync(() => _Asked == asked + 1);
	}

	private void Leave()
	{
		_Answers = _TakesSockets = false;
		_App.Lose();
	}

	private Task ConnectAsync() => _Page.ConnectAsync(_Endpoint, EditorHost.Token);

	[Fact]
	public async Task WhileTheAppIsGone_NoSocketIsTried_AndOneWhenItAnswers()
	{
		await ConnectAsync();
		// Nobody has to ask for an app that is there.
		Assert.Equal((1, 0), (_Opened, _Asked));

		Leave();
		for (var count = 0; count < 40; count++)
		{
			await AskNextAsync();
		}

		// The pause after the last answer has begun, so nothing comes of that anymore.
		await UntilAsync(() => _Clock.Waiting == 1);
		Assert.True(_Page.IsLost);
		Assert.Equal(1, _Opened);

		_Answers = _TakesSockets = true;
		await AskNextAsync();
		await UntilAsync(() => !_Page.IsLost);
		Assert.Equal((2, 0), (_Opened, _Clock.Waiting));
		Assert.True((await _Page.AskAsync("profiles.get")).TryGetProperty("profiles", out _));
	}

	[Fact]
	public async Task ASocketThatFailsAllTheSame_IsTriedAgain()
	{
		await ConnectAsync();
		Leave();
		_Answers = true;
		await AskNextAsync();
		await AskNextAsync();
		await UntilAsync(() => _Clock.Waiting == 1);
		Assert.Equal((true, 3), (_Page.IsLost, _Opened));

		_TakesSockets = true;
		await AskNextAsync();
		await UntilAsync(() => !_Page.IsLost);
		Assert.Equal(4, _Opened);
	}

	[Fact]
	public async Task APageThatWasJustOpened_GoesTheSameWay()
	{
		_Answers = _TakesSockets = false;
		var connecting = ConnectAsync();
		await AskNextAsync();
		await AskNextAsync();
		await UntilAsync(() => _Clock.Waiting == 1);
		Assert.Equal((false, 1), (connecting.IsCompleted, _Opened));

		_Answers = _TakesSockets = true;
		await AskNextAsync();
		await connecting.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
		Assert.Equal((false, 2), (_Page.IsLost, _Opened));

		// It is watched from then on, as one that connected at once.
		Leave();
		await AskNextAsync();
		await UntilAsync(() => _Clock.Waiting == 1);
		Assert.Equal((true, 2), (_Page.IsLost, _Opened));
	}

	[Fact]
	public async Task AKeyThatIsNotTaken_IsNotTriedAgain()
	{
		var refused = await Assert.ThrowsAsync<HostException>(() => _Page.ConnectAsync(_Endpoint, "old"));
		Assert.Equal("hello.token", refused.Code);
		Assert.Equal((1, 0, 0), (_Opened, _Asked, _Clock.Waiting));
	}
}
