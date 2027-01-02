using System.Diagnostics;
using SharpSticks.InputSynthesis.Calls;
using SharpSticks.InputSynthesis.Linux.Calls;

namespace SharpSticks.Tests;

/// <summary>Sounds and texts that never end, or that the system ends in its own way. All made up: nothing is played, spoken or started.</summary>
public sealed class MacroCallLimitTests : IDisposable
{
	private enum Voice
	{
		GoesOn,
		NeverEnds,
		IsThrough,
		ComesBackAtOnce,
	}

	private sealed class Clock : TimeProvider
	{
		private long _Now;

		public override long TimestampFrequency => TimeSpan.TicksPerSecond;
		public override long GetTimestamp() => Volatile.Read(ref _Now);
		public void Advance(TimeSpan time) => Interlocked.Add(ref _Now, time.Ticks);
	}

	/// <summary>In place of spd-say.</summary>
	private sealed class MadeUpProgram(MacroCallLimitTests test, bool isSilence) : ISpeechProgram
	{
		public int ExitCode => 0;

		public bool WaitForExit(int milliseconds)
		{
			if (isSilence || test._Voice == Voice.ComesBackAtOnce)
			{
				return true;
			}

			if (test._Voice == Voice.GoesOn)
			{
				Thread.Sleep(1);
				return false;
			}

			test._Clock.Advance(test._Voice == Voice.IsThrough ? TimeSpan.FromSeconds(4) : TimeSpan.FromMilliseconds(milliseconds));
			return test._Voice == Voice.IsThrough;
		}

		public void Kill() => test.Add("end");

		public void Dispose()
		{
		}
	}

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly Clock _Clock = new();
	private readonly List<string> _Did = [];
	private volatile Voice _Voice;

	public void Dispose() => Directory.Delete(_Folder, true);

	private void Add(string what)
	{
		lock (_Did)
		{
			_Did.Add(what);
		}
	}

	private string[] Did()
	{
		lock (_Did)
		{
			return [.._Did];
		}
	}

	private LinuxSpeechCall Say(string text) => new(new() { Text = text }, Start, new(_Clock));

	private ISpeechProgram Start(ProcessStartInfo command)
	{
		var isSilence = command.ArgumentList is ["-S"];
		Add(isSilence ? "silence" : command.ArgumentList[^1]);
		return new MadeUpProgram(this, isSilence);
	}

	private static void Until(Func<bool> isSo) => Assert.True(SpinWait.SpinUntil(isSo, TimeSpan.FromSeconds(10)));

	[Fact]
	public void ATextThatEndsEarly_IsSilenced_BeforeTheNextOne()
	{
		using var call = Say("Gear down");
		call.Start();
		Until(() => Did().Length == 1);
		call.Start();
		Until(() => Did().Length == 4);
		call.Cancel();
		Until(() => !call.IsRunning);
		Assert.Equal(["Gear down", "end", "silence", "Gear down", "end", "silence"], Did());
		Assert.Null(call.Problem);
	}

	[Fact]
	public void TheEndOfTheProfile_SilencesIt()
	{
		var call = Say("Gear down");
		call.Start();
		Until(() => Did().Length == 1);
		call.Dispose();
		Assert.Equal(["Gear down", "end", "silence"], Did());
	}

	[Fact]
	public void ATextThatIsThrough_LeavesTheVoiceToOthers()
	{
		_Voice = Voice.IsThrough;
		var call = Say("Gear down");
		call.Start();
		Until(() => !call.IsRunning);
		call.Cancel();
		call.Dispose();
		Assert.Equal(["Gear down"], Did());
	}

	[Fact]
	public void AVoiceThatNeverEnds_HoldsUpNobody()
	{
		_Voice = Voice.NeverEnds;
		using var call = Say("Gear down");
		call.Start();
		Until(() => !call.IsRunning);
		Assert.Equal("The voice doesn't finish. Is a sound device connected?", call.Problem);
		Assert.Equal(["Gear down", "end", "silence"], Did());

		_Voice = Voice.IsThrough;
		call.Start();
		Until(() => !call.IsRunning);
		Assert.Null(call.Problem);
	}

	[Fact]
	public void AVoiceThatComesBackAtOnce_StillSpeaks_AsLongAsTheTextUsuallyTakes()
	{
		_Voice = Voice.ComesBackAtOnce;
		using var call = Say("Gear down");
		call.Start();
		Until(() => Did().Length == 1);
		Thread.Sleep(50);
		Assert.True(call.IsRunning);
		_Clock.Advance(CallLimits.UsualOfSpeech(new() { Text = "Gear down" }));
		Until(() => !call.IsRunning);
		Assert.Equal(["Gear down"], Did());

		call.Start();
		Until(() => Did().Length == 2);
		call.Cancel();
		Until(() => !call.IsRunning);
		Assert.Equal(["Gear down", "Gear down", "silence"], Did());
	}

	[Fact]
	public void TextsAtOnce_EachHaveTheTimeOfThoseBefore()
	{
		var turns = new SpeechTurns(_Clock);
		// 5 s and 15 s, and at double speed 5 s and 7.5 s.
		using var first = turns.Begin(new() { Text = new('a', 100) });
		var second = turns.Begin(new() { Text = new('a', 100), Speed = 2 });
		_Clock.Advance(TimeSpan.FromSeconds(21));
		Assert.Equal((true, false), (first.IsTooLong, second.IsTooLong));
		_Clock.Advance(TimeSpan.FromSeconds(12));
		Assert.True(second.IsTooLong);
		second.Dispose();
		first.Dispose();
		using var alone = turns.Begin(new() { Text = "a" });
		_Clock.Advance(TimeSpan.FromSeconds(6));
		Assert.True(alone.IsTooLong);
	}

	/// <summary>A system whose calls don't come back before <see cref="Comes"/>.</summary>
	private sealed class StuckSound(string file) : SoundCall(new() { File = file })
	{
		public ManualResetEventSlim Comes { get; } = new();
		public int Played;

		protected override TimeSpan LongestTime(SoundData sound) => TimeSpan.FromMilliseconds(100);
		protected override SoundData ReadOther(string path) => new(1000, 1, [1, 2, 3]);

		protected override void Play(SoundData sound, int number) => PlayAside(sound, number, _ =>
		{
			Interlocked.Increment(ref Played);
			Comes.Wait();
		});
	}

	[Fact]
	public void ASoundThatNeverEnds_HoldsUpNobody()
	{
		var file = Path.Combine(_Folder, "a.mp3");
		File.WriteAllText(file, "made up");
		using var call = new StuckSound(file);
		for (var time = 0; time < 2; time++)
		{
			call.Start();
			Until(() => !call.IsRunning);
			Assert.Equal("The sound doesn't finish. Is a sound device connected?", call.Problem);
			// Only one thread is left behind, however often the macro runs.
			Assert.Equal(1, call.Played);
		}

		call.Comes.Set();
		Until(() =>
		{
			call.Start();
			Until(() => !call.IsRunning);
			return call.Problem is null;
		});
		Assert.Equal(TimeSpan.FromSeconds(7), CallLimits.OfSound(new(1000, 2, new short[4000])));
	}
}
