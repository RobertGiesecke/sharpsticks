using System.Buffers.Binary;
using System.Diagnostics;
using SharpSticks.InputSynthesis.Calls;
using SharpSticks.InputSynthesis.Linux.Calls;
using SharpSticks.InputSynthesis.Windows.Calls;

namespace SharpSticks.Tests;

/// <summary>Sounds, speech, programs and profiles as steps. Nothing is played, spoken or started here.</summary>
public sealed class MacroCallTests : MacroTestSetup
{
	private ButtonMacroRoute Steps(params ImmutableArray<IMacroAction> steps) => new() { Binding = Stick.BindButton(1), OnPress = steps };

	private List<PartProblem> Problems()
	{
		var problems = new List<PartProblem>();
		((ITraceableRuntime)Runtime).ReadProblems(problems);
		return problems;
	}

	[Fact]
	public void TheHostGetsWhatTheStepsSay()
	{
		Start(Steps(Macros.PlaySound("gear.wav", 0.5), Macros.Say("Gear down", "Zira", 1.5), Macros.StartProgram(@"C:\Tools\a.exe", "-x 1"), Macros.StartProfile("Landing"), Log.Step("next")));
		Assert.Equal(4, Host.Calls.Count);
		Assert.Empty(Host.Started);
		Assert.Equal("next", Press());
		Assert.Equal(
			[
				new PlaySoundCall { File = "gear.wav", Volume = 0.5 }, new SpeakCall { Text = "Gear down", Voice = "Zira", Speed = 1.5 },
				new StartProgramCall { Program = @"C:\Tools\a.exe", Arguments = "-x 1" }, new StartProfileCall { Profile = "Landing" },
			], Host.Started);
		Assert.Empty(Problems());
	}

	[Fact]
	public void AStepCanWaitForTheEnd()
	{
		Start(Steps(Macros.Say("Gear down", waitForEnd: true), Log.Step("next")));
		Assert.Equal("", Press());
		Assert.Equal("", Run(100));
		Assert.Single(Host.Started);
		Host.Calls[0].End();
		Assert.Equal("next", Run(4));
		Release();
		// The next press says it again.
		Press();
		Assert.Equal(2, Host.Started.Count);
	}

	[Fact]
	public void WhoeverEndsTheMacroEndsTheSoundItWaitsFor()
	{
		Start(Steps(Macros.PlaySound("a.wav", waitForEnd: true), Log.Step("next")), new ButtonMacroRoute { Binding = Stick.BindButton(2), OnPress = [Macros.PlaySound("b.wav")] });
		Press();
		Press(2);
		Runtime.Pause();
		Assert.Equal([1, 0], Host.Calls.Select(static call => call.Cancels));
		Runtime.Resume();
		Assert.Equal("", Run(100));
	}

	[Fact]
	public void TheEndOfTheSetupEndsThem()
	{
		Start(Steps(Macros.PlaySound("a.wav")));
		Runtime.Dispose();
		Assert.True(Assert.Single(Host.Calls).IsDisposed);
	}

	[Fact]
	public void WithoutSpeechEverythingElseWorks()
	{
		Host = new() { ProblemOf = static call => call is SpeakCall ? "This PC can't speak." : null };
		Start(Steps(Macros.Say("Gear down"), Output.BindButton(1).Press()));
		Press();
		Assert.True(Output.GetButtonState(1));
		var problem = Assert.Single(Problems());
		Assert.Equal("This PC can't speak.", problem.Text);
		Assert.IsType<SpeakCall>(problem.Part);
	}

	[Fact]
	public void WhatTheHostDoesNotKnowIsAProblemAndNoError()
	{
		Host = new() { Knows = static _ => false };
		Start(Steps(Macros.StartProfile("Landing"), Log.Step("next")));
		Assert.Equal("next", Press());
		Assert.Contains("Landing", Assert.Single(Problems()).Text);
	}

	[Fact]
	public void APreviewAsksForNothing()
	{
		Runtime = Make(static options => options with { OpensExtensionOutputs = false }, Steps(Macros.PlaySound("a.wav", waitForEnd: true), Log.Step("next")));
		Pass(0);
		Assert.Equal("next", Press());
		Assert.Empty(Host.Calls);
	}

	[Fact]
	public void AStepCanEndTheSetup()
	{
		Host = new() { Knows = static call => call is not StopProfileCall };
		Runtime = Make(Steps(Macros.StopProfile()));
		using var stop = new CancellationTokenSource();
		var loop = Task.Factory.StartNew(() => Runtime.Run(stop.Token), TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
		try
		{
			// The button may be down before the loop has seen it up, so it goes up and down until the end.
			Assert.True(SpinWait.SpinUntil(() =>
			{
				Stick.SetButtonState(1, !Stick.GetButtonState(1));
				return loop.Wait(5);
			}, TimeSpan.FromSeconds(10)));
		}
		finally
		{
			stop.Cancel();
		}
	}

	[Fact]
	public void CallsAllocateNothing()
	{
		Start(Steps(Macros.PlaySound("a.wav")) with { Repeat = MacroRepeat.WhileHeld(TimeSpan.Zero) });
		Press();
		Host.Started.EnsureCapacity(10_000);
		Run(100);
		var before = AllocatedBytes.Start();
		for (var frame = 0; frame < 500; frame++)
		{
			Pass(4);
		}

		Assert.Equal(0, AllocatedBytes.Since(before));
	}

	// ── The work on another thread ──────────────────────────────────────

	private sealed class SlowCall : BackgroundCall
	{
		public List<string> Did { get; } = [];
		public string? FailWith { get; set; }
		public ManualResetEventSlim Began { get; } = new();

		protected override void Work(int number)
		{
			if (FailWith is { } text)
			{
				throw new InvalidOperationException(text);
			}

			Did.Add("begins");
			Began.Set();
			while (!IsOver(number))
			{
				Changed.WaitOne();
			}

			Did.Add("ends");
		}

		public void WaitUntilDone() => Assert.True(SpinWait.SpinUntil(() => !IsRunning, TimeSpan.FromSeconds(10)));
	}

	[Fact]
	public void StartingAnewEndsTheLastOneFirst()
	{
		using var call = new SlowCall();
		call.Start();
		Assert.True(call.IsRunning);
		call.Began.Wait(TestContext.Current.CancellationToken);
		call.Began.Reset();
		call.Start();
		call.Began.Wait(TestContext.Current.CancellationToken);
		call.Cancel();
		call.WaitUntilDone();
		Assert.Equal(["begins", "ends", "begins", "ends"], call.Did);
	}

	[Fact]
	public void AnErrorBecomesTheProblemUntilItWorksAgain()
	{
		using var call = new SlowCall { FailWith = "No voice." };
		call.Start();
		call.WaitUntilDone();
		Assert.Equal("No voice.", call.Problem);
		call.FailWith = null;
		call.Start();
		call.Began.Wait(TestContext.Current.CancellationToken);
		call.Cancel();
		call.WaitUntilDone();
		Assert.Null(call.Problem);
	}

	[Fact]
	public void DisposingEndsIt()
	{
		var call = new SlowCall();
		call.Start();
		call.Began.Wait(TestContext.Current.CancellationToken);
		call.Dispose();
		Assert.Equal("ends", call.Did[^1]);
		call.Start();
		Assert.Equal(2, call.Did.Count);
	}

	// ── Programs ────────────────────────────────────────────────────────

	[Theory]
	[InlineData("notepad.exe")]
	[InlineData(@"Tools\a.exe")]
	[InlineData(@"C:\Tools\a.bat")]
	[InlineData(@"C:\Tools\a.CMD")]
	[InlineData(@"C:\Tools\a.cmd. ")]
	public void WhatIsNoProgramWithItsWholePathIsNeverStarted(string program)
	{
		var started = 0;
		using var call = new ProgramCall(new() { Program = program }, _ => started++);
		Assert.NotNull(call.Problem);
		call.Start();
		Assert.True(SpinWait.SpinUntil(() => !call.IsRunning, TimeSpan.FromSeconds(10)));
		Assert.Equal(0, started);
		Assert.NotNull(call.Problem);
	}

	[Fact]
	public void AProgramStartsWithoutAShell()
	{
		ProcessStartInfo? started = null;
		using var call = new ProgramCall(new() { Program = "/opt/my tools/a", Arguments = "-x \"1 2\"" }, info => started = info);
		call.Start();
		Assert.True(SpinWait.SpinUntil(() => !call.IsRunning, TimeSpan.FromSeconds(10)));
		Assert.False(started!.UseShellExecute);
		Assert.Equal(("/opt/my tools/a", "-x \"1 2\""), (started.FileName, started.Arguments));
		Assert.Equal("my tools", Path.GetFileName(started.WorkingDirectory));
		Assert.Equal("\"/opt/my tools/a\" -x \"1 2\"", new StartProgramCall { Program = started.FileName, Arguments = started.Arguments }.Command);
	}

	// ── Sounds and speech, without playing or saying anything ───────────

	private static byte[] Wav(int format, int bits, int channels, params byte[] data)
	{
		var file = new byte[44 + data.Length];
		"RIFF"u8.CopyTo(file);
		BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), file.Length - 8);
		"WAVEfmt "u8.CopyTo(file.AsSpan(8));
		BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), 16);
		BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(20), (short)format);
		BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(22), (short)channels);
		BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(24), 44100);
		BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(34), (short)bits);
		"data"u8.CopyTo(file.AsSpan(36));
		BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(40), data.Length);
		data.CopyTo(file, 44);
		return file;
	}

	[Fact]
	public void ReadsWavFiles()
	{
		Assert.Equal([0x0201, 0x0403], SoundData.TryReadWav(Wav(1, 16, 2, 1, 2, 3, 4))!.Samples);
		Assert.Equal([0, -32768], SoundData.TryReadWav(Wav(1, 8, 1, 128, 0))!.Samples);
		Assert.Equal([0x0302], SoundData.TryReadWav(Wav(1, 24, 1, 1, 2, 3))!.Samples);
		Assert.Equal([32767], SoundData.TryReadWav(Wav(3, 32, 1, BitConverter.GetBytes(2f)))!.Samples);
		Assert.Equal([0x0100], SoundData.TryReadWav(Wav(1, 16, 1, 0, 2))!.At(0.5).Samples);
		// What the system has to read, what is cut off, and what is none at all.
		Assert.Null(SoundData.TryReadWav(Wav(85, 16, 1, 1, 2)));
		Assert.Null(SoundData.TryReadWav(Wav(1, 16, 1, 1, 2).AsSpan(0, 30)));
		Assert.Null(SoundData.TryReadWav("ID3 and more of it"u8));
	}

	[Fact]
	public void AMissingSoundFileIsNamed() =>
		Assert.Contains("gear.wav", Assert.Throws<FileNotFoundException>(() => SoundData.Load("/nowhere/gear.wav", static _ => null!)).Message);

	[Theory]
	[InlineData(1, 0)]
	[InlineData(3, 10)]
	[InlineData(1 / 3.0, -10)]
	[InlineData(100, 10)]
	[InlineData(0, 0)]
	public void WindowsCountsTheSpeedInItsOwnWay(double speed, int rate) => Assert.Equal(rate, WindowsSpeechCall.RateOf(speed));

	[Fact]
	public void LinuxGetsTheTextAsOneArgument()
	{
		var command = LinuxSpeechCall.CommandFor(new() { Text = "--gear \"down\"; now", Speed = 2, Volume = 0.5, Voice = "Anna" });
		Assert.False(command.UseShellExecute);
		Assert.Equal(["--wait", "--rate", "50", "--volume", "0", "--synthesis-voice", "Anna", "--", "--gear \"down\"; now"], command.ArgumentList);
	}
}