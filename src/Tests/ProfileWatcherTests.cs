using System.Collections.Concurrent;
using System.Text.Json;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Which profiles are watched, with processes that only end when the test says so. See <see cref="ProfileWatchTests"/> for real ones.</summary>
public sealed class ProfileWatcherTests : IAsyncDisposable
{
	private static readonly TimeSpan _Patience = Patience.Limit;

	private readonly TelemetryHub _Hub = new(static _ => 1);
	private readonly BlockingCollection<Watch> _Started = [];
	private readonly ConcurrentDictionary<string, WatchObstacle> _Broken = [];
	private readonly ConcurrentBag<Watch> _All = [];
	private readonly ProfileWatcher _Watcher;

	public ProfileWatcherTests() => _Watcher = new(_Hub, Start) { Limit = 3, Linger = TimeSpan.FromHours(1) };

	public async ValueTask DisposeAsync()
	{
		var end = _Watcher.DisposeAsync();
		foreach (var watch in _All)
		{
			watch.End();
		}

		await end;
	}

	private sealed class Watch(string profileId) : IWatchProcess
	{
		private readonly TaskCompletionSource _Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly TaskCompletionSource _Asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public string ProfileId => profileId;
		public Task Ended => _Ended.Task;
		public bool HasRun { get; set; }
		public string? FailureText { get; set; }

		/// <summary>Completes when it is asked to end.</summary>
		public Task Asked => _Asked.Task;

		public void End() => _Ended.TrySetResult();
		public bool TryReload() => true;

		public Task StopAsync()
		{
			_Asked.TrySetResult();
			return Ended;
		}
	}

	private WatchStart Start(string profileId)
	{
		if (_Broken.TryGetValue(profileId, out var obstacle))
		{
			return new(null, obstacle);
		}

		var watch = new Watch(profileId);
		// As a process it is one of its profile only if the last one is gone.
		Assert.DoesNotContain(_All, other => other.ProfileId == profileId && !other.Ended.IsCompleted);
		_All.Add(watch);
		_Started.Add(watch);
		return new(watch, null);
	}

	private object Open(string profileId)
	{
		var page = new object();
		Show(page, profileId);
		return page;
	}

	private void Show(object page, string profileId, Action<string>? send = null) => _Hub.Subscribe(page, profileId, ["roll"], 60, send ?? (static _ => { }), controls: true);

	/// <summary>A page and what it is told.</summary>
	private BlockingCollection<string> Listen(string profileId)
	{
		var told = new BlockingCollection<string>();
		Show(told, profileId, told.Add);
		return told;
	}

	private static void AssertTold(BlockingCollection<string> told, string? reason, string? text = null)
	{
		Assert.True(told.TryTake(out var line, _Patience), $"Nothing came: {reason}.");
		using var message = JsonDocument.Parse(line);
		Assert.Equal("telemetry.state", message.RootElement.GetProperty("type").GetString());
		Assert.Equal((reason, text), (message.RootElement.GetProperty("reason").GetString(), message.RootElement.TryGetProperty("text", out var given) ? given.GetString() : null));
	}

	private Watch Next(string profileId)
	{
		Assert.True(_Started.TryTake(out var watch, _Patience), $"'{profileId}' is not watched.");
		Assert.Equal(profileId, watch.ProfileId);
		return watch;
	}

	private static Task AskedToEnd(Watch watch) => watch.Asked.WaitAsync(_Patience, TestContext.Current.CancellationToken);

	[Fact]
	public async Task MoreProfilesThanTheLimit_WatchesThoseThatWereAskedForLast()
	{
		Open("a");
		var a = Next("a");
		Open("b");
		var b = Next("b");
		var pageOfC = Open("c");
		var c = Next("c");

		Open("d");
		Next("d");
		await AskedToEnd(a);
		a.End();
		Assert.False(b.Asked.IsCompleted);

		// There is room again, and the page of the first one is still there.
		Show(pageOfC, "b");
		Next("a");
		await AskedToEnd(c);
	}

	[Fact]
	public async Task PageThatAsksAgain_CountsAsTheLastOne()
	{
		var pageOfA = Open("a");
		var a = Next("a");
		Open("b");
		var b = Next("b");
		Open("c");
		Next("c");

		Show(pageOfA, "a");
		Open("d");

		Next("d");
		await AskedToEnd(b);
		Assert.False(a.Asked.IsCompleted);
	}

	[Fact]
	public void ProfileThatCantBeWatched_TakesNoPlace()
	{
		_Broken["d"] = new(WatchObstacleKind.Problems);
		Open("a");
		var a = Next("a");
		Open("b");
		Next("b");
		Open("d");
		Open("c");
		Next("c");

		Assert.False(a.Asked.IsCompleted);
	}

	[Fact]
	public async Task ProcessThatTakesItsTimeToEnd_HoldsUpNoOtherProfile()
	{
		Open("a");
		var a = Next("a");
		var claimOfA = _Watcher.ClaimAsync("a");
		await AskedToEnd(a);

		Open("b");
		var b = Next("b");
		var claimOfB = _Watcher.ClaimAsync("b");
		await AskedToEnd(b);
		b.End();
		(await claimOfB.WaitAsync(_Patience, TestContext.Current.CancellationToken)).Dispose();
		Next("b");

		a.End();
		(await claimOfA.WaitAsync(_Patience, TestContext.Current.CancellationToken)).Dispose();
		Next("a");
	}

	[Fact]
	public void ProfileThatCantBeWatched_IsSaidToItsPages_AlsoToOneThatComesLater()
	{
		_Broken["a"] = new(WatchObstacleKind.Problems);
		Open("b");
		Next("b");

		AssertTold(Listen("a"), "problems");
		AssertTold(Listen("A"), "problems");
	}

	[Fact]
	public void ProcessThatEndsByItself_IsSaidWithWhatItSays()
	{
		var page = Listen("a");
		var a = Next("a");
		(a.HasRun, a.FailureText) = (true, "No memory.");
		a.End();
		AssertTold(page, "stopped", "No memory.");

		_Hub.Retry("a");
		Next("a").End();
		AssertTold(page, "failed");
	}

	[Fact]
	public void AnotherTryThatFailsInTheSameWay_IsSaidAgain()
	{
		_Broken["a"] = new(WatchObstacleKind.Failed, "Access is denied.");
		var page = Listen("a");
		AssertTold(page, "failed", "Access is denied.");

		_Hub.Retry("a");

		AssertTold(page, "failed", "Access is denied.");
	}

	[Fact]
	public void ProfileThatRuns_TakesTheReasonBack()
	{
		_Broken["a"] = new(WatchObstacleKind.Code);
		var page = Listen("a");
		AssertTold(page, "code");

		_Broken.Clear();
		_Watcher.Restart("a");
		Next("a");
		using var running = _Hub.Start("a", static _ => { });

		AssertTold(page, null);
		Assert.Empty(Listen("a"));
	}

	[Fact]
	public void ProfileThatHasToMakeRoom_IsSaid_AndComesBackWhenItsPageAsksAgain()
	{
		var page = Listen("a");
		var a = Next("a");
		foreach (var other in new[] { "b", "c", "d" })
		{
			Open(other);
			Next(other);
		}

		a.End();
		AssertTold(page, "limit");

		Show(page, "a", page.Add);
		Next("a");
	}

	[Fact]
	public async Task End_AsksAllAtOnce()
	{
		Open("a");
		var a = Next("a");
		Open("b");
		var b = Next("b");

		var end = _Watcher.DisposeAsync().AsTask();

		await Task.WhenAll(AskedToEnd(a), AskedToEnd(b));
		Assert.False(end.IsCompleted);
		a.End();
		b.End();
		await end.WaitAsync(_Patience, TestContext.Current.CancellationToken);
	}
}