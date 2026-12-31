using System.Collections.Concurrent;
using System.IO.Pipes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What can happen while a profile is paused and watched, one after the other and in any order.</summary>
public sealed class PausedProfileAnyOrderTests : ProfileWatchTestBase
{
	/// <summary>Neither Apply is about the mode, and the second one comes right after the first. It stays where it was.</summary>
	[Fact]
	public void TwoAppliesWhilePaused_LeaveTheModeAsItIs()
	{
		var (run, page) = RunInCruise();
		_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
		NextWatcher();
		FromWatcher(page);
		Edit(_Halved, isApply: true);
		var first = _Supervisor.ApplyAsync(Entry());
		Edit(_Routes, isApply: true);
		Assert.True(Task.WhenAll(first, _Supervisor.ApplyAsync(Entry())).Wait(_Patience, TestContext.Current.CancellationToken));
		Until(() => run.Builds >= 2, "It hasn't taken the new state.");
		for (var turn = 0; turn < 20; turn++)
		{
			Thread.Sleep(10);
			Assert.Equal("cruise", _Supervisor.DetailsOf(Entry()).Mode);
		}

		page.Subscribe("test", ["roll"], controls: true);
		_Supervisor.Steer(default);
		FromWatcher(page, isWatch: false);
		run.Stick.PressButton(8);
		// The button leads from Main to Cruise, and from there back.
		Assert.Equal("main", Text(page.Next("a cycled mode", static message => Text(message, "cause") == "cycle"), "layer"));
		Assert.Empty(_Failures);
	}

	/// <summary>The watcher hangs in a driver, for example. Nobody who goes back to the game may notice that.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void GoingOn_DoesNotWaitForTheWatcher(bool forAnother)
	{
		Save("other", _Routes);
		var (run, page) = RunInCruise();
		if (forAnother)
		{
			Assert.True(_Supervisor.PauseAndSwitchToAsync(Entry("other"), default).Wait(_Patience, TestContext.Current.CancellationToken));
			NextChild();
		}
		else
		{
			_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
		}

		var watcher = NextWatcher();
		FromWatcher(page);
		using var hangs = new ManualResetEventSlim();
		using var goOn = new ManualResetEventSlim();
		watcher.BeforeReload = () =>
		{
			hangs.Set();
			goOn.Wait(_Patience);
		};
		_Supervisor.RestartWatcher("test");
		Assert.True(hangs.Wait(_Patience, TestContext.Current.CancellationToken));
		run.Stick.PressButton(1);

		var time = System.Diagnostics.Stopwatch.StartNew();
		if (forAnother)
		{
			Assert.True(_Supervisor.PauseAndSwitchToAsync(Entry(), default).Wait(_Patience, TestContext.Current.CancellationToken));
		}
		else
		{
			_Supervisor.Steer(default);
		}

		Until(() => run.Output.GetButtonState(1), "It doesn't go on.");
		var took = time.Elapsed;
		Assert.False(watcher.HasEnded);
		goOn.Set();
		FromWatcher(page, isWatch: false);
		Until(() => watcher.HasEnded, "The watcher is still there.");
		Assert.True(took < TimeSpan.FromSeconds(0.8), $"It took {took}.");
	}

	/// <summary>The devices are other ones, and the process for them can't be started: the old one stays paused, is watched, and goes on.</summary>
	[Fact]
	public void WhenTheNextProcessDoesNotStart_ItIsStillWatched_AndGoesOn()
	{
		var (run, page) = RunInCruise();
		_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
		NextWatcher();
		FromWatcher(page);
		_LaunchFails = true;
		Edit(_Routes, OtherPedals, isApply: true);
		_Supervisor.ApplyAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken);
		Assert.Equal("cruise", LayerOf(NextWatcher()));
		FromWatcher(page);
		Assert.Equal("cruise", _Supervisor.DetailsOf(Entry()).Mode);

		_Supervisor.Steer(default);
		FromWatcher(page, isWatch: false);
		run.Stick.SetAxisValue(Axis.X, 0.25);
		Assert.Equal((0.25, 0.25), Read(page.Route("roll")));
		Until(() => _All.Where(static child => child.Command.IsWatch).All(static child => child.HasEnded), "It is still watched.");
	}

	/// <summary>Any order of what a user, a program and a page can do.</summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	public void AnyOrder_LeavesNoWatcherBesideTheProfile(int seed)
	{
		var random = new Random(seed);
		Save("other", _Routes);
		var pages = Enumerable.Range(0, 2).Select(_ => new Page(_Hub)).ToArray();
		var log = new List<string>();
		var paused = new RunSteering(IsPaused: true, HoldsInputBack: false);
		var tasks = new List<Task>();
		var other = false;
		Run();
		for (var step = 0; step < 50; step++)
		{
			var what = random.Next(12);
			log.Add($"{step}:{what}");
			switch (what)
			{
				case 0 or 1 or 2: _Supervisor.Steer(paused); break;
				case 3 or 4: _Supervisor.Steer(default); break;
				case 5: pages[random.Next(2)].Subscribe("test", ["roll"], controls: true); break;
				case 6: pages[random.Next(2)].Leave(); break;
				case 7: Edit(Scaled(step), other ? OtherPedals : null, isApply: true); tasks.Add(_Supervisor.ApplyAsync(Entry())); break;
				case 8: other = !other; Edit(Scaled(step), other ? OtherPedals : null, isApply: true); tasks.Add(_Supervisor.ApplyAsync(Entry())); break;
				case 9: tasks.Add(_Supervisor.PauseAndSwitchToAsync(Entry("other"), default)); break;
				case 10: tasks.Add(_Supervisor.PauseAndSwitchToAsync(Entry(), random.Next(2) == 0 ? default : paused)); break;
				case 11 when random.Next(3) == 0: tasks.Add(_Supervisor.StopAsync(Entry())); break;
				case 11: _All.LastOrDefault(static child => !child.HasEnded && !child.Command.IsWatch)?.Kill(); break;
			}

			Thread.Sleep(random.Next(3) switch { 0 => 0, 1 => 20, _ => 120 });
			var watching = Watchers();
			Assert.True(watching.Length <= 1, $"{watching.Length} watchers at once. {string.Join(' ', log)}");
		}

		Assert.True(Task.WhenAll(tasks).Wait(_Patience, TestContext.Current.CancellationToken), string.Join(' ', log));

		// It runs, with a page: its own values and nobody else.
		Assert.True(_Supervisor.PauseAndSwitchToAsync(Entry(), default).Wait(_Patience, TestContext.Current.CancellationToken));
		_Supervisor.Steer(default);
		var last = new Page(_Hub);
		last.Subscribe("test", ["roll"], controls: true);
		Until(() => Watchers().Length == 0, $"A watcher stays beside the profile. {string.Join(' ', log)}");
		FromWatcher(last, isWatch: false);

		// Paused, with a page: a watcher where the profile is.
		_Supervisor.Steer(paused);
		FromWatcher(last);
		Assert.Equal(_Supervisor.DetailsOf(Entry()).Mode, LayerOf(Assert.Single(Watchers())));

		// Without a page: nobody. The same if it is stopped.
		foreach (var page in pages.Append(last))
		{
			page.Leave();
		}

		Until(() => Watchers().Length == 0, $"A watcher stays without a page. {string.Join(' ', log)}");
		_Supervisor.Steer(default);
		last.Subscribe("test", ["roll"], controls: true);
		FromWatcher(last, isWatch: false);
		Assert.Empty(Watchers());

		static string Scaled(int step) => _Routes.Replace(AxisRoute(), AxisRoute(extra: $", \"scale\": 0.{step + 10}"));

		Child[] Watchers() => [.._All.Where(static child => !child.HasEnded && child.Command.IsWatch && child.Command.Path.Contains("test", StringComparison.Ordinal))];
	}

	/// <summary>The file is gone, and the profile with it.</summary>
	[Fact]
	public void ADeletedProfile_IsNotWatchedAnymore()
	{
		var (_, page) = RunInCruise();
		_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
		var watcher = NextWatcher();
		FromWatcher(page);
		var entry = Entry();
		File.Delete(entry.Path);
		_Store.Refresh();
		Assert.True(_Supervisor.StopAsync(entry).Wait(_Patience, TestContext.Current.CancellationToken));
		Until(() => watcher.HasEnded, "It is still watched.");
		AssertNothingStarts();
	}
}
