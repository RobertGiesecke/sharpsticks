using SharpSticks.InputSynthesis.Keyboard;

namespace SharpSticks.Tests;

/// <summary>A macro that waits in the middle until its button is let go.</summary>
public sealed class MacroReleaseWaitTests : MacroTestSetup
{
	private ButtonMacroRoute Holding(MacroReentry reentry = MacroReentry.QueueUntilDone) => new()
	{
		Binding = Stick.BindButton(1),
		OnPress = [Log.Step("down"), Output.BindButton(1).Press(), Macros.WaitForRelease(), Output.BindButton(1).Release(), Log.Step("go")],
		OnRelease = [Log.Step("up")],
		Reentry = reentry,
	};

	[Fact]
	public void TheStepsAfterIt_RunWhenTheButtonIsLetGo()
	{
		Start(Holding());
		Assert.Equal("down", Press());
		Assert.True(Output.GetButtonState(1));
		Assert.Equal("", Run(1000));
		// The button wakes the loop by itself.
		Assert.Equal(Timeout.Infinite, Runtime.ComputeWaitTimeoutMs());
		Assert.Equal("go up", (Release() + " " + Run(8)).Trim());
		Assert.False(Output.GetButtonState(1));
	}

	[Fact]
	public void AButtonThatIsUpAlready_IsNotWaitedFor()
	{
		Start(new ButtonMacroRoute { Binding = Stick.BindButton(1), OnPress = [Log.Step("1"), Macros.WaitFor(Ms(50)), Macros.WaitForRelease(), Log.Step("2")] });
		Assert.Equal("1", Tap());
		Assert.Equal("2", Run(60));
	}

	[Fact]
	public void APressThatWaitedItsTurn_IsOverAlready()
	{
		Start(Holding() with { OnPress = [Log.Step("1"), Macros.WaitFor(Ms(50)), Macros.WaitForRelease(), Log.Step("2")], OnRelease = [] });
		Tap();
		Tap();
		Assert.Equal("2 1 2", Run(150));
	}

	[Theory]
	[InlineData(MacroReentry.DropIfBusy)]
	[InlineData(MacroReentry.CancelAndRestart)]
	public void LettingGo_NeverStopsIt(MacroReentry reentry)
	{
		Start(Holding(reentry));
		Press();
		Assert.Equal("go up", (Release() + " " + Run(8)).Trim());
		Assert.False(Output.GetButtonState(1));
		Assert.Equal("down", Press());
	}

	[Fact]
	public void AMode_LetsGoOfAllThatItHolds()
	{
		Start(
			new ButtonMacroRoute { Binding = Stick.BindButton(1), OnPress = [Output.BindButton(1).Press(), Macros.PressKey(NamedKey.A), Macros.WaitForRelease(), Log.Step("go")] }.In(Other),
			Stick.BindButton(2).UseLayer(Other));
		Press(2);
		Pass(4);
		Press();
		Assert.True(Output.GetButtonState(1));
		Assert.Equal([FakeInputSynthesizer.EventKind.KeyDown], Synthesizer.Events.Select(static one => one.Kind));
		Release(2);
		Run(8);
		Assert.False(Output.GetButtonState(1));
		Assert.Equal([FakeInputSynthesizer.EventKind.KeyDown, FakeInputSynthesizer.EventKind.KeyUp], Synthesizer.Events.Select(static one => one.Kind));
		Assert.Equal("", Release());
	}

	[Fact]
	public void APause_LetsGoOfAllThatItHolds()
	{
		Start(Holding());
		Press();
		Runtime.Pause();
		Assert.False(Output.GetButtonState(1));
		Stick.ReleaseButton(1);
		Runtime.Resume();
		Run(8);
		Assert.Equal("down", Press());
	}

	[Fact]
	public void ALostDevice_CountsAsLetGo()
	{
		Start(Holding());
		Press();
		Stick.ReadError = "gone";
		Assert.Equal("go up", Run(100));
		Assert.False(Output.GetButtonState(1));
	}

	[Fact]
	public void EachRepeat_WaitsOnlyTheFirstTime()
	{
		Start(Holding() with { Repeat = MacroRepeat.Times(3, Ms(20)) });
		Assert.Equal("down", Press());
		Assert.Equal("go down go down go up", (Release() + " " + Run(100)).Trim());
	}

	[Fact]
	public void InAChain_EachPartCanWait()
	{
		Start(new ButtonMacroRoute
		{
			Binding = Stick.BindButton(1),
			OnPress = [Log.Step("1"), Macros.WaitForRelease(), Log.Step("1up"), Macros.WaitForNextPress(), Log.Step("2"), Macros.WaitForRelease(), Log.Step("2up")],
		});
		Assert.Equal("1", Press());
		Assert.Equal("1up", (Release() + " " + Run(8)).Trim());
		Assert.Equal("2", Press());
		Assert.Equal("2up", (Release() + " " + Run(8)).Trim());
	}

	[Fact]
	public void OnlyAmongTheStepsOfThePress() =>
		Assert.Throws<InvalidOperationException>(() => Make(new ButtonMacroRoute { Binding = Stick.BindButton(1), OnRelease = [Macros.WaitForRelease()] }));

	[Fact]
	public void WaitingAllocatesNothing()
	{
		Start(Holding());
		Press();
		Run(100);
		var before = GC.GetAllocatedBytesForCurrentThread();
		for (var frame = 0; frame < 1000; frame++)
		{
			Runtime.ProcessFrame();
		}

		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
	}
}
