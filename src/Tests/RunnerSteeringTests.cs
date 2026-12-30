using System.IO.Pipes;
using SharpSticks.App;
using SharpSticks.Profiles;
using SharpSticks.Testing;

namespace SharpSticks.Tests;

/// <summary>How the app tells a profile's process to pause, to go on, and to hold its keys back, and how it follows the real conditions for programs.</summary>
public sealed class RunnerSteeringTests
{
	private static readonly TimeSpan _Patience = Patience.Limit;

	[Fact]
	public void TheCommandLine_SaysHowItStarts()
	{
		Assert.Equal(["run", "p.json", "--supervised"], new RunnerCommand("p.json", false).Arguments);
		Assert.Equal(["run", "p.json", "--supervised", "--paused", "--held-back"],
			new RunnerCommand("p.json", false) { Steering = new(true, true) }.Arguments);
		// A profile that is only watched sends nothing anyway.
		Assert.Equal(["run", "p.json", "--supervised", "--watch"], new RunnerCommand("p.json", true) { Steering = new(true, true) }.Arguments);
		Assert.Equal(["run", "p.json", "--supervised", "--watch", "profiles"], new RunnerCommand("p.json", true) { DeviceFolder = "profiles" }.Arguments);

		Assert.Equal(new RunSteering(true, false), RunSteering.FromOptions(["--paused"]));
		Assert.Equal(new RunSteering(false, true), RunSteering.FromOptions(["--held-back"]));
		Assert.Equal(default(RunSteering), RunSteering.FromOptions([]));
		Assert.Null(RunSteering.FromOptions(["--watch"]));
	}

	[Fact]
	public void TheProfilesSide_FollowsWhatItIsTold()
	{
		using var toProfile = new AnonymousPipeServerStream(PipeDirection.Out);
		using var commands = new AnonymousPipeClientStream(PipeDirection.In, toProfile.ClientSafePipeHandle);
		using var host = new SupervisedRunnerHost(new StreamReader(commands), Stream.Null, new(IsPaused: true, HoldsInputBack: false));
		using var condition = host.Options.Pause!.OpenCondition(null);
		var held = new List<bool>();
		host.OfferHoldBack(value =>
		{
			lock (held)
			{
				held.Add(value);
			}
		});
		Assert.True(condition.IsActive);
		Assert.Equal([false], held);

		using var stop = new CancellationTokenSource();
		using var listening = host.StopWhenAsked(stop);
		var input = new RunnerInput(new StreamWriter(toProfile));
		input.Steer(new(IsPaused: false, HoldsInputBack: true));
		Assert.True(SpinWait.SpinUntil(() => !condition.IsActive, _Patience));
		lock (held)
		{
			Assert.Equal([false, true], held);
		}

		input.Steer(new(IsPaused: true, HoldsInputBack: false));
		Assert.True(SpinWait.SpinUntil(() => condition.IsActive, _Patience));

		// The profile was loaded again: the new one is told what holds now.
		var again = new List<bool>();
		host.OfferHoldBack(again.Add);
		Assert.Equal([false], again);

		input.Stop();
		Assert.True(stop.Token.WaitHandle.WaitOne(_Patience));
	}

	[Fact]
	public void TheSystemsConditions_SayWhichProgramRunsAndIsInFront()
	{
		using var system = new FakeHostInput();
		using var watch = new HostProgramWatch(system);
		// Not disposed: the thread of the watch can still set it while this ends, which would end the whole test program.
		var changed = new AutoResetEvent(false);
		watch.Changed += () => changed.Set();
		Assert.True(watch.FocusKnown);

		watch.Watch(["Game.exe", "Other.exe"]);
		Assert.False(watch.IsRunning("Game.exe"));

		system.SetProcess("Game.exe", running: true);
		Assert.True(changed.WaitOne(_Patience));
		Assert.True(watch.IsRunning("game"));
		Assert.False(watch.IsFocused("Game.exe"));

		system.SetProcess("Game.exe", running: true, focused: true);
		Assert.True(SpinWait.SpinUntil(() => watch.IsFocused("Game.exe"), _Patience));

		// Not followed anymore: nothing is known about it.
		watch.Watch(["Other.exe"]);
		Assert.False(watch.IsRunning("Game.exe"));
	}

	[Fact]
	public void ASystemThatCanNotTellWhichWindowIsInFront_SaysSo_AndStillSaysWhichProgramRuns()
	{
		using var system = new FakeHostInput { KnowsWindowInFront = false };
		using var watch = new HostProgramWatch(system);
		// Not disposed: the thread of the watch can still set it while this ends, which would end the whole test program.
		var changed = new AutoResetEvent(false);
		watch.Changed += () => changed.Set();
		Assert.False(watch.FocusKnown);

		watch.Watch(["Game.exe"]);
		system.SetProcess("Game.exe", running: true, focused: true);
		Assert.True(changed.WaitOne(_Patience));

		Assert.True(watch.IsRunning("Game.exe"));
		// The system's condition for "in front" holds while the program runs. Nothing is in front for the app then.
		Assert.False(watch.IsFocused("Game.exe"));
	}

	[Fact]
	public void WithoutSuchConditions_FocusIsUnknown_AndNothingRuns()
	{
		using var system = new FakeHostInput { Supported = false };
		using var watch = new HostProgramWatch(system);
		Assert.False(watch.FocusKnown);
		watch.Watch(["Game.exe"]);
		Assert.False(watch.IsRunning("Game.exe"));

		using var none = new HostProgramWatch(null);
		Assert.False(none.FocusKnown);
		Assert.Empty(none.Running());
	}
}
