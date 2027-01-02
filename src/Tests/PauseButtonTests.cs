namespace SharpSticks.Tests;

/// <summary>A button that pauses a setup for as long as it is pressed.</summary>
public sealed class PauseButtonTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public PauseButtonTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> Options(IButtonSource? pause, params IConfigurableRoute[] routes) => new()
	{
		Name = "test",
		ConnectedDevices = _Fakes.InputDevices,
		OutputDeviceFactory = _Fakes.OutputDeviceFactory,
		HostInput = _Fakes.HostInput,
		TimeSource = _Fakes.TimeSource,
		PauseWhilePressed = pause,
		Routes = [..routes],
	};

	/// <summary>Runs until it is so. The loop has its own thread, as in a real setup.</summary>
	private static void Until(Func<bool> isSo, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(isSo))] string? what = null)
	{
		var end = Environment.TickCount64 + 5000;
		while (!isSo())
		{
			Assert.True(Environment.TickCount64 < end, $"It didn't happen in time: {what}");
			Thread.Sleep(1);
		}
	}

	private void Running(IFakesOutputRuntimeContext runtime, Action test)
	{
		using var stop = new CancellationTokenSource();
		var loop = Task.Run(() => runtime.Run(stop.Token), TestContext.Current.CancellationToken);
		try
		{
			test();
		}
		finally
		{
			stop.Cancel();
			loop.GetAwaiter().GetResult();
		}
	}

	[Fact]
	public void WhileItIsPressed_NothingIsHeld_AndAfterwardsEverythingGoesOn()
	{
		using var runtime = FakesRuntime.Build(Options(_Stick.BindButton(8),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X))));
		_Stick.PressButton(1);
		_Stick.SetAxisValue(Axis.X, 0.5);
		Running(runtime, () =>
		{
			Until(() => _Output.GetButtonState(1) && Math.Abs(_Output.GetAxisValue(Axis.X) - 0.5) < 0.001);
			_Stick.PressButton(8);
			Until(() => runtime.IsPaused && !_Output.GetButtonState(1) && _Output.GetAxisValue(Axis.X) == 0.0);
			_Stick.ReleaseButton(8);
			Until(() => !runtime.IsPaused && _Output.GetButtonState(1) && Math.Abs(_Output.GetAxisValue(Axis.X) - 0.5) < 0.001);
		});
	}

	/// <summary>Whoever shows the setup hears of it: once at the start, and then of each change. By then everything is let go.</summary>
	[Fact]
	public void ItTells_WhenItPauses()
	{
		using var runtime = FakesRuntime.Build(Options(_Stick.BindButton(8), _Stick.BindButton(1).RouteTo(_Output.BindButton(1))));
		var told = new System.Collections.Concurrent.ConcurrentQueue<(bool IsPaused, bool IsSent)>();
		runtime.PauseButtonChanged += isPaused => told.Enqueue((isPaused, _Output.GetButtonState(1)));
		_Stick.PressButton(1);
		Running(runtime, () =>
		{
			Until(() => _Output.GetButtonState(1));
			_Stick.PressButton(8);
			Until(() => told.Count == 2);
			_Stick.ReleaseButton(8);
			Until(() => told.Count == 3 && _Output.GetButtonState(1));
		});
		Assert.Equal([false, true, false], told.Select(static news => news.IsPaused));
		Assert.False(told.ElementAt(1).IsSent);
	}

	[Fact]
	public void PressedAtTheStart_NothingIsEverSent()
	{
		using var runtime = FakesRuntime.Build(Options(_Stick.BindButton(8), _Stick.BindButton(1).RouteTo(_Output.BindButton(1))));
		_Stick.PressButton(1);
		_Stick.PressButton(8);
		Running(runtime, () =>
		{
			Until(() => runtime.IsPaused);
			Assert.Equal(0, _Output.ButtonChanges);
			_Stick.ReleaseButton(8);
			Until(() => _Output.GetButtonState(1));
		});
	}

	[Fact]
	public void TwoButtonsTogether_PauseToo()
	{
		using var runtime = FakesRuntime.Build(Options(State.AllOf(_Stick.BindButton(8), _Stick.BindButton(7)), _Stick.BindButton(1).RouteTo(_Output.BindButton(1))));
		_Stick.PressButton(1);
		Running(runtime, () =>
		{
			Until(() => _Output.GetButtonState(1));
			_Stick.PressButton(8);
			_Stick.PressButton(7);
			Until(() => runtime.IsPaused);
			_Stick.ReleaseButton(7);
			Until(() => !runtime.IsPaused && _Output.GetButtonState(1));
		});
	}

	[Fact]
	public void OnePress_Pauses_AndTheNextGoesOn()
	{
		using var runtime = FakesRuntime.Build(Options(_Stick.BindButton(8).Toggled(), _Stick.BindButton(1).RouteTo(_Output.BindButton(1))));
		_Stick.PressButton(1);
		Running(runtime, () =>
		{
			Until(() => _Output.GetButtonState(1));
			_Stick.PressButton(8);
			Until(() => runtime.IsPaused && !_Output.GetButtonState(1));
			// It is read only when something has changed.
			var held = _Stick.Reads;
			_Stick.ReleaseButton(8);
			Until(() => _Stick.Reads > held);
			Assert.True(runtime.IsPaused);
			_Stick.PressButton(8);
			Until(() => !runtime.IsPaused && _Output.GetButtonState(1));
		});
	}

	[Fact]
	public void HeldForAWhile_ItPauses()
	{
		using var runtime = FakesRuntime.Build(Options(_Stick.BindButton(8).HeldFor(500), _Stick.BindButton(1).RouteTo(_Output.BindButton(1))));
		_Stick.PressButton(1);
		Running(runtime, () =>
		{
			Until(() => _Output.GetButtonState(1));
			_Stick.PressButton(8);
			Until(() =>
			{
				_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(50));
				return runtime.IsPaused;
			});
			_Stick.ReleaseButton(8);
			Until(() => !runtime.IsPaused && _Output.GetButtonState(1));
		});
	}

	[Fact]
	public void AnotherPause_IsNotEndedByTheButton()
	{
		using var pause = new PauseSwitch();
		using var runtime = FakesRuntime.Build(Options(_Stick.BindButton(8), _Stick.BindButton(1).RouteTo(_Output.BindButton(1))) with { PauseWhen = pause, PauseDelay = TimeSpan.Zero });
		_Stick.PressButton(1);
		Running(runtime, () =>
		{
			Until(() => _Output.GetButtonState(1));
			pause.IsOn = true;
			Until(() => runtime.IsPaused);
			_Stick.PressButton(8);
			Thread.Sleep(20);
			_Stick.ReleaseButton(8);
			Thread.Sleep(20);
			Assert.True(runtime.IsPaused);
			pause.IsOn = false;
			Until(() => !runtime.IsPaused && _Output.GetButtonState(1));
		});
	}
}