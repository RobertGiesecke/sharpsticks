namespace SharpSticks.Tests;

/// <summary>
/// The run loop sleeps on <c>WaitAny</c> with the timeout
/// <c>ComputeWaitTimeoutMs</c> derives from the earliest macro / zone-pulse
/// deadline. A live deadline must never round down to a shorter wait that
/// re-enters the loop before it's due — waking a fraction of a millisecond
/// early re-runs ProcessFrame without firing anything and turns the wait into
/// a busy spin until the deadline finally passes.
/// </summary>
public sealed class WakeTimeoutTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public WakeTimeoutTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddButtons(4).Build();
		_Output = _Fakes.AddOutputDevice().AddButtons(8).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	[Fact]
	public void IdleMacroRoute_WaitsForever()
	{
		using var runtime = Build(WaitMacro(50.Milliseconds));

		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(System.Threading.Timeout.Infinite, runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void SleepingMacro_DrivesTheWakeTimeout_WithTheRemainingTime()
	{
		using var runtime = Build(WaitMacro(50.Milliseconds));

		StartWait(runtime);
		Assert.Equal(50, runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void SubMillisecondRemainder_RoundsUpToAWholeMillisecond()
	{
		using var runtime = Build(WaitMacro(50.Milliseconds));

		StartWait(runtime);

		// Step to 0.4 ms before the deadline — the macro must still hold...
		runtime.ProcessFrame(49.6.Milliseconds);
		Assert.True(_Output.GetButtonState(3));

		// ...and the wake timeout must round UP to 1 ms. Truncating to 0 makes
		// WaitAny return immediately and the run loop spin full frames until
		// the deadline passes.
		Assert.Equal(1, runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void PassedDeadline_WakesImmediately()
	{
		using var runtime = Build(WaitMacro(50.Milliseconds));

		StartWait(runtime);

		// Time passes without a frame (the loop was busy elsewhere).
		runtime.TimeSource.Advance(60.Milliseconds);
		Assert.Equal(0, runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void ZonePulseDeadline_DrivesTheWakeTimeout()
	{
		using var runtime = Build(_Stick.BindAxis(Axis.X).RouteWhenInRange(
			0.3, 0.6, _Output.BindButton(2),
			new() { Mode = AxisZoneTriggerMode.Pulse, PulseDuration = 50.Milliseconds }));

		_Stick.SetAxisValue(Axis.X, 0.4);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(2));

		Assert.Equal(50, runtime.ComputeWaitTimeoutMs());
	}

	/// <summary>Counts how often it is called, and is done after that many times.</summary>
	private sealed class RepeatingStep(int times) : IMacroAction, IRuntimeMacroAction
	{
		public int Calls { get; private set; }
		public ManualResetEventSlim IsDone { get; } = new();

		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		public IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext runtimeContext) => this;

		public MacroStatus Step(MacroContext ctx)
		{
			if (++Calls < times)
			{
				return MacroStatus.RunAgainNextFrame;
			}

			IsDone.Set();
			return MacroStatus.Done;
		}
	}

	private ButtonMacroRoute Repeat(RepeatingStep step) => new() { Binding = _Stick.BindButton(1), OnPress = [step] };

	[Fact]
	public void RepeatingStep_WakesForTheNextFrame()
	{
		var step = new RepeatingStep(3);
		using var runtime = Build(Repeat(step));
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(1);

		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal((1, 4), (step.Calls, runtime.ComputeWaitTimeoutMs()));

		// An input can cause a frame before that, and the step gets it too.
		runtime.ProcessFrame(1.Milliseconds);
		Assert.Equal((2, 4), (step.Calls, runtime.ComputeWaitTimeoutMs()));

		runtime.ProcessFrame(1.Milliseconds);
		Assert.Equal((3, System.Threading.Timeout.Infinite), (step.Calls, runtime.ComputeWaitTimeoutMs()));
	}

	[Fact]
	public void RepeatingStep_UsesTheUpdateInterval()
	{
		using var runtime = FakesRuntime.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			UpdateInterval = 10.Milliseconds,
			Routes = [Repeat(new(3))],
		});
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal(10, runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void RepeatingStep_GetsItsFramesInTheRealLoop()
	{
		var step = new RepeatingStep(20);
		using var runtime = Build(Repeat(step));
		runtime.ProcessWithDefaultFrameTime();
		using var stop = new CancellationTokenSource();
		var loop = new Thread(() => runtime.Run(stop.Token)) { IsBackground = true };
		loop.Start();
		try
		{
			// The only input there is.
			_Stick.PressButton(1);
			Assert.True(step.IsDone.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), $"It stood still after {step.Calls} calls.");
		}
		finally
		{
			stop.Cancel();
			Assert.True(loop.Join(TimeSpan.FromSeconds(10)));
		}
	}

	[Fact]
	public void StepsOfALayer_StartRightAfterAMacroHasActivatedIt()
	{
		var mode = new Layer("mode") { OnActivated = [Macros.Press(_Output.BindButton(5))] };
		using var runtime = FakesRuntime.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			Layers = [mode],
			Routes = [new ButtonMacroRoute { Binding = _Stick.BindButton(1), OnPress = [Macros.ActivateLayer(mode)] }],
		});
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();

		// The layer's own steps had their turn in this frame already, so they need another one at once.
		Assert.False(_Output.GetButtonState(5));
		Assert.Equal(0, runtime.ComputeWaitTimeoutMs());
		runtime.ProcessFrame(TimeSpan.Zero);
		Assert.True(_Output.GetButtonState(5));
		Assert.Equal(System.Threading.Timeout.Infinite, runtime.ComputeWaitTimeoutMs());
	}

	private ButtonMacroRoute WaitMacro(TimeSpan wait) => new()
	{
		Binding = _Stick.BindButton(1),
		OnPress =
		[
			Macros.Press(_Output.BindButton(3)),
			Macros.WaitFor(wait),
			Macros.Release(_Output.BindButton(3)),
		],
	};

	/// <summary>Warm up, press, and run the frame that anchors the wait.</summary>
	private void StartWait(IFakesOutputRuntimeContext runtime)
	{
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.True(_Output.GetButtonState(3));
	}

	private IFakesOutputRuntimeContext Build(params IConfigurableRoute[] routes) =>
		FakesRuntime.Build(new()
		{
			Name = "test",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			Routes = [..routes],
		});
}
