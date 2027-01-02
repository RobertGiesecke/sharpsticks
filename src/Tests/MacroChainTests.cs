namespace SharpSticks.Tests;

/// <summary>Macros whose presses run one part after the other.</summary>
public sealed class MacroChainTests : MacroTestSetup
{
	private ButtonMacroRoute Chain(TimeSpan? startOverAfter = null) => new()
	{
		Binding = Stick.BindButton(1),
		OnPress = [Log.Step("1"), Macros.WaitForNextPress(startOverAfter), Log.Step("2"), Macros.WaitForNextPress(startOverAfter), Log.Step("3")],
		OnRelease = [Log.Step("up")],
	};

	[Fact]
	public void EachPressRunsTheNextPart()
	{
		Start(Chain());
		Assert.Equal("1 up", Tap());
		Run(10_000);
		Assert.Equal("2 up", Tap());
		Assert.Equal("3 up", Tap());
		Assert.Equal("1 up", Tap());
	}

	[Fact]
	public void ALatePressStartsOver()
	{
		Start(Chain(Ms(500)));
		Tap();
		Pass(500);
		Assert.Equal("2 up", Tap());
		Pass(501);
		Assert.Equal("1 up", Tap());
		// Nothing has to wake the loop for that.
		Assert.Equal(Timeout.Infinite, Runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void TheTimeCountsFromTheEndOfThePart()
	{
		Start(new ButtonMacroRoute
		{
			Binding = Stick.BindButton(1),
			OnPress = [Log.Step("1"), Macros.WaitFor(Ms(300)), Macros.WaitForNextPress(Ms(100)), Log.Step("2")],
		});
		Tap();
		Pass(300);
		Pass(90);
		Assert.Equal("2", Tap());
	}

	[Fact]
	public void PressesInTheQueueGoOneByOne()
	{
		Start(new ButtonMacroRoute
		{
			Binding = Stick.BindButton(1),
			OnPress = [Log.Step("1"), Macros.WaitFor(Ms(20)), Macros.WaitForNextPress(), Log.Step("2")],
		});
		Tap();
		Tap();
		Tap();
		Assert.Equal("2 1", Run(24));
	}

	[Fact]
	public void APartCanBeEmpty()
	{
		Start(new ButtonMacroRoute { Binding = Stick.BindButton(1), OnPress = [Log.Step("1"), Macros.WaitForNextPress()], OnRelease = [Log.Step("up")] });
		Assert.Equal("1 up", Tap());
		Assert.Equal("up", Tap());
		Assert.Equal("1 up", Tap());
	}

	[Fact]
	public void OnlyThePartOfThePressRepeats()
	{
		Start(Chain() with { Repeat = MacroRepeat.Times(2, Ms(20)) });
		Tap();
		Run(100);
		Assert.Equal("2", Press());
		Assert.Equal("", Release());
		Assert.Equal("2 up", Run(100));
	}

	[Fact]
	public void ThePlaceStaysThroughAModeAndAPause()
	{
		Start(Chain().In(Other), Stick.BindButton(2).UseLayer(Other));
		Press(2);
		Pass(4);
		Assert.Equal("1 up", Tap());
		Release(2);
		Press(2);
		Pass(4);
		Assert.Equal("2 up", Tap());
		Runtime.Pause();
		Runtime.Resume();
		Assert.Equal("3 up", Tap());
	}

	[Fact]
	public void ThePlaceStaysWhenTheSetupIsChanged()
	{
		Start(Chain());
		Tap();
		ChangeTo(Chain(Ms(500)));
		Assert.Equal("2 up", Tap());
		// With another number of parts it is another chain.
		ChangeTo(new ButtonMacroRoute { Binding = Stick.BindButton(1), OnPress = [Log.Step("x"), Macros.WaitForNextPress(), Log.Step("y")] });
		Assert.Equal("x", Tap());
	}

	[Fact]
	public void OnlyAmongTheStepsOfThePress()
	{
		Assert.Throws<InvalidOperationException>(() => Make(new ButtonMacroRoute { Binding = Stick.BindButton(1), OnRelease = [Macros.WaitForNextPress()] }));
		Assert.Throws<InvalidOperationException>(() => Make(options => options with { Layers = [new Layer("x") { OnActivated = [Macros.WaitForNextPress()] }] }));
	}

	[Fact]
	public void AShortPressHoldsAsLongAsTheSharedTimeSays()
	{
		Start(
			Stick.BindButton(1).PressShortly(Output.BindButton(1)),
			new ButtonMacroRoute
			{
				Binding = Stick.BindButton(2),
				OnPress = [Output.BindButton(2).Press(), Macros.WaitWhileHolding(new() { HeldMs = 40 }), Output.BindButton(2).Release()],
			});
		Press();
		Press(2);
		Pass(14);
		Assert.True(Output.GetButtonState(1));
		Pass(1);
		Assert.False(Output.GetButtonState(1));
		Pass(24);
		Assert.True(Output.GetButtonState(2));
		Pass(1);
		Assert.False(Output.GetButtonState(2));
	}

	[Fact]
	public void AChainAllocatesNothing()
	{
		Start(Chain(Ms(20)));
		for (var press = 0; press < 10; press++)
		{
			Stick.PressButton(1);
			Pass(4);
			Stick.ReleaseButton(1);
			Pass(4);
		}

		var before = AllocatedBytes.Start();
		for (var press = 0; press < 200; press++)
		{
			Stick.PressButton(1);
			Pass(4);
			Stick.ReleaseButton(1);
			Pass(press % 7 * 5);
		}

		Assert.Equal(0, AllocatedBytes.Since(before));
	}
}