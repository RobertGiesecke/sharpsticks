using MacroRepeatKind = SharpSticks.InputAbstractions.MacroRepeatKind;

namespace SharpSticks.Tests;

/// <summary>Macros that do the steps of their press again, and those that keep the others waiting.</summary>
public sealed class MacroRepeatTests : MacroTestSetup
{
	private static readonly TimeSpan _Pause = TimeSpan.FromMilliseconds(50);

	private ButtonMacroRoute Macro(MacroRepeat repeat, MacroReentry reentry = MacroReentry.QueueUntilDone, int button = 1) => new()
	{
		Binding = Stick.BindButton(button),
		Repeat = repeat,
		Reentry = reentry,
		OnPress = [Log.Step("a"), Macros.WaitFor(Ms(20)), Log.Step("b")],
		OnRelease = [Log.Step("up")],
	};

	[Fact]
	public void OnceIsWhatMacrosDoOtherwise()
	{
		Start(Macro(MacroRepeat.Once));
		Assert.Equal("a", Press());
		Assert.Equal("b", Run(500));
		Assert.Equal("up", Release());
	}

	[Fact]
	public void ANumberOfTimesWithThePauseBetween()
	{
		Start(Macro(MacroRepeat.Times(3, _Pause)));
		Assert.Equal("a", Press());
		Pass(20);
		Assert.Equal("b", Log.Take());
		// From the end of the steps.
		Pass(49);
		Assert.Equal("", Log.Take());
		Pass(1);
		Assert.Equal("a", Log.Take());
		Assert.Equal("b a b", Run(1000));
		Assert.Equal("up", Release());
	}

	[Fact]
	public void TheLoopWaitsExactlyForTheNextTime()
	{
		Start(Macro(MacroRepeat.Times(2, _Pause)));
		Press();
		Pass(20);
		Assert.Equal(50, Runtime.ComputeWaitTimeoutMs());
		Pass(50);
		Assert.Equal(20, Runtime.ComputeWaitTimeoutMs());
		Pass(20);
		Assert.Equal(Timeout.Infinite, Runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void WithoutAPauseOfItsOwnTheSharedOneCounts()
	{
		Start(Macro(MacroRepeat.Times(2)), Macro(MacroRepeat.Times(2) with { Follows = new() { PauseMs = 30 } }, button: 2));
		Press();
		Pass(20);
		Assert.Equal((int)new MacroTimes().PauseMs, Runtime.ComputeWaitTimeoutMs());
		Run(500);
		Press(2);
		Pass(20);
		Assert.Equal(30, Runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void StepsWithoutAWaitAndWithoutAPauseRunOnceInEachFrame()
	{
		Start(new ButtonMacroRoute { Binding = Stick.BindButton(1), Repeat = MacroRepeat.WhileHeld(TimeSpan.Zero), OnPress = [Log.Step("x")] });
		Assert.Equal("x", Press());
		Pass(4);
		Assert.Equal("x", Log.Take());
		Pass(4);
		Assert.Equal("x", Log.Take());
	}

	[Theory]
	[InlineData(MacroReentry.QueueUntilDone)]
	[InlineData(MacroReentry.DropIfBusy)]
	public void WhileHeldFinishesWhatHasBegun(MacroReentry reentry)
	{
		Start(Macro(MacroRepeat.WhileHeld(_Pause), reentry));
		Assert.Equal("a", Press());
		Assert.Equal("b a b a b", Run(192));
		// In the pause, it ends at once.
		Assert.Equal("up", Release());
		Assert.Equal("", Run(500));

		Press();
		Assert.Equal("", Release());
		Assert.Equal("b up", Run(500));
	}

	[Fact]
	public void WhileHeldWithStartingOverEndsAtOnce()
	{
		Start(Macro(MacroRepeat.WhileHeld(_Pause), MacroReentry.CancelAndRestart));
		Press();
		Assert.Equal("up", Release());
		Assert.Equal("", Run(500));
	}

	[Fact]
	public void PressesInTheQueueRunOnceEach()
	{
		Start(Macro(MacroRepeat.WhileHeld(_Pause)));
		Press();
		Release();
		Press();
		Release();
		Assert.Equal("b up a b up", Run(500));
	}

	[Fact]
	public void APressThatIsDroppedTakesItsReleaseAlong()
	{
		Start(Macro(MacroRepeat.WhileHeld(_Pause), MacroReentry.DropIfBusy));
		Press();
		Release();
		Press();
		Release();
		Assert.Equal("b up", Run(500));
		Assert.Equal("a", Press());
	}

	[Fact]
	public void LettingGoDoesNotTakeAwayTheNumberOfTimes()
	{
		Start(Macro(MacroRepeat.Times(2, _Pause), MacroReentry.CancelAndRestart));
		Press();
		Release();
		Assert.Equal("b a b up", Run(500));
		Press();
		Release();
		Pass(10);
		// A new press starts over.
		Assert.Equal("a", Press());
		Release();
		Assert.Equal("b a b up", Run(500));
	}

	[Fact]
	public void UntilPressedAgain()
	{
		Start(Macro(MacroRepeat.UntilPressedAgain(_Pause)));
		Assert.Equal("a", Press());
		Assert.Equal("", Release());
		Assert.Equal("b a b a b", Run(192));
		Assert.Equal("up", Press());
		Assert.Equal("", Release());
		Assert.Equal("", Run(500));
		Assert.Equal("a", Press());
		// While the steps run, they are finished first.
		Release();
		Assert.Equal("", Press());
		Assert.Equal("b up", Run(500));
	}

	[Fact]
	public void UntilPressedAgainGoesOnIfPressedOnceMoreInTime()
	{
		Start(Macro(MacroRepeat.UntilPressedAgain(_Pause)));
		Press();
		Release();
		Press();
		Release();
		Press();
		Release();
		Assert.Equal("b a b", Run(96));
	}

	[Fact]
	public void UntilPressedAgainWithStartingOverStopsAtOnce()
	{
		Start(Macro(MacroRepeat.UntilPressedAgain(_Pause), MacroReentry.CancelAndRestart));
		Press();
		Release();
		Assert.Equal("up", Press());
		Assert.Equal("", Run(500));
	}

	[Theory]
	[InlineData(MacroRepeatKind.Count)]
	[InlineData(MacroRepeatKind.WhileHeld)]
	[InlineData(MacroRepeatKind.UntilPressedAgain)]
	public void AChangeOfTheModeEndsItAndLetsGo(MacroRepeatKind kind)
	{
		var target = Output.BindButton(3);
		Start(
			new ButtonMacroRoute
			{
				Binding = Stick.BindButton(1), Repeat = new() { Kind = kind, Count = 9, PauseMs = 50 },
				OnPress = [target.Press(), Log.Step("x"), Macros.WaitFor(TimeSpan.FromMilliseconds(20))],
			}.In(Other),
			Stick.BindButton(2).UseLayer(Other));
		Press(2);
		Pass(4);
		Assert.Equal("x", Press());
		Assert.True(Output.GetButtonState(3));
		Run(40);
		Release(2);
		Pass(4);
		Assert.False(Output.GetButtonState(3));
		Log.Take();
		Stick.ReleaseButton(1);
		Assert.Equal("", Run(500));
	}

	[Theory]
	[InlineData(MacroRepeatKind.Count)]
	[InlineData(MacroRepeatKind.WhileHeld)]
	[InlineData(MacroRepeatKind.UntilPressedAgain)]
	public void APauseEndsIt(MacroRepeatKind kind)
	{
		Start(Macro(new() { Kind = kind, Count = 9, PauseMs = 50 }));
		Press();
		Run(40);
		Runtime.Pause();
		Runtime.Resume();
		Assert.Equal("", Run(500));
	}

	[Theory]
	[InlineData(MacroRepeatKind.WhileHeld)]
	[InlineData(MacroRepeatKind.UntilPressedAgain)]
	public void ItGoesOnWhenTheSetupIsChanged(MacroRepeatKind kind)
	{
		Start(Macro(new() { Kind = kind, PauseMs = 50 }));
		Press();
		Run(40);
		ChangeTo(Macro(new() { Kind = kind, PauseMs = 80 }));
		Assert.Equal("a", Log.Take());
		Pass(20);
		Assert.Equal(80, Runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void OthersWaitUntilItIsThrough()
	{
		Start(Macro(MacroRepeat.Once, button: 2), Macro(MacroRepeat.Times(2, _Pause)) with { OthersWait = true }, Macro(MacroRepeat.Once, MacroReentry.DropIfBusy, 3));
		Press();
		Assert.Equal("", Press(2));
		Assert.Equal("", Release(2));
		Assert.Equal("", Press(3));
		Assert.Equal("", Release(3));
		// Dropped, with its release: one waits already.
		Press(3);
		Release(3);
		Pass(20);
		Pass(50);
		Assert.Equal("b a", Log.Take());
		Pass(20);
		// The third one comes after it in the same frame, the second one in the next, which comes at once.
		Assert.Equal("b a", Log.Take());
		Assert.Equal(0, Runtime.ComputeWaitTimeoutMs());
		Pass(0);
		Assert.Equal("a", Log.Take());
		Assert.Equal("b up b up", Run(500));
	}

	[Fact]
	public void WhatRunsAlreadyGoesOnBesideIt()
	{
		Start(Macro(MacroRepeat.Once, button: 2), Macro(MacroRepeat.Once) with { OthersWait = true });
		Press(2);
		Pass(10);
		Press();
		Pass(10);
		Assert.Equal("b", Log.Take());
		// A release belongs to a press that is through.
		Assert.Equal("up", Release(2));
	}

	[Fact]
	public void OthersGoOnWhenItIsCutShort()
	{
		Start((Macro(MacroRepeat.WhileHeld()) with { OthersWait = true }).In(Other), Macro(MacroRepeat.Once, button: 2), Stick.BindButton(3).UseLayer(Other));
		Press(3);
		Pass(4);
		Press();
		Assert.Equal("", Press(2));
		Assert.Equal("a", Release(3));
	}

	[Fact]
	public void LessThanOnceIsRefused() =>
		Assert.Throws<InvalidOperationException>(() => Make(Macro(MacroRepeat.Times(0))));

	[Fact]
	public void RepeatingAllocatesNothing()
	{
		Start(Macro(MacroRepeat.WhileHeld(TimeSpan.Zero)), Macro(MacroRepeat.UntilPressedAgain(TimeSpan.Zero), button: 2) with { OthersWait = true });
		Press();
		Press(2);
		Run(400);
		var before = AllocatedBytes.Start();
		for (var frame = 0; frame < 500; frame++)
		{
			Pass(4);
		}

		Assert.Equal(0, AllocatedBytes.Since(before));
	}
}