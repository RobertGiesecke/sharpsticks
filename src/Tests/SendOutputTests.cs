using SharpSticks.OutputAbstractions;

namespace SharpSticks.Tests;

/// <summary>One output that is used by itself after some seconds, so that a game can be told what it is for.</summary>
public sealed class SendOutputTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public SendOutputTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).AddHats(2).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private Runtime<FakeJoystickDevice, FakeOutputDevice> Build(params IConfigurableRoute[] routes) => Build(null, routes);

	private Runtime<FakeJoystickDevice, FakeOutputDevice> Build(IConditionSource? pause, params IConfigurableRoute[] routes) =>
		(Runtime<FakeJoystickDevice, FakeOutputDevice>)Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource,
			HostInput = _Fakes.HostInput, DeviceOwnership = DeviceOwnership.Caller, PauseWhen = pause, PauseDelay = TimeSpan.Zero,
			Routes =
			[
				_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)), _Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
				_Stick.BindButton(2).RouteTo(_Output.BindHat(1, HatDirection.Up)), ..routes,
			],
		});

	/// <summary>The loop takes an order at the end of a frame, and starts with it in the next one.</summary>
	private static void SendNow(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime, SentControl control, int times = 1)
	{
		Assert.True(runtime.Send(new() { Control = control, After = TimeSpan.Zero, Times = times }));
		runtime.ProcessFrame();
	}

	/// <summary>Half a second at a time, beginning with what is there before the first one.</summary>
	private List<T> Watch<T>(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime, int halfSeconds, Func<T> read)
	{
		List<T> seen = [];
		for (var step = 0; step < halfSeconds; step++)
		{
			runtime.ProcessFrame();
			seen.Add(read());
			_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(500));
		}

		return seen;
	}

	[Fact]
	public void AButton_GoesDownAfterThreeSeconds_ForOne()
	{
		using var runtime = Build();
		runtime.ProcessFrame();
		Assert.True(runtime.Send(new() { Control = _Output.BindButton(5) }));
		Assert.Equal([false, false, false, false, false, false, true, true, false, false], Watch(runtime, 10, () => _Output.GetButtonState(5)));
		Assert.Equal(Timeout.Infinite, runtime.ComputeWaitTimeoutMs());
	}

	[Fact]
	public void ThreeTimes_HasOneSecondBetween()
	{
		using var runtime = Build();
		SendNow(runtime, _Output.BindHat(2, HatDirection.DownLeft), times: 3);
		var (down, up) = ((HatDirection?)HatDirection.DownLeft, (HatDirection?)null);
		Assert.Equal([down, down, up, up, down, down, up, up, down, down, up, up], Watch(runtime, 12, () => _Output.GetHat(2)));
	}

	/// <summary>To one end and to the other, and then back to where its route has it.</summary>
	[Theory]
	[InlineData(Axis.X, 0.25)]
	[InlineData(Axis.Z, 0)]
	public void AnAxis_GoesToBothEnds_AndBack(Axis axis, double after)
	{
		using var runtime = Build();
		_Stick.SetAxisValue(Axis.X, 0.25);
		SendNow(runtime, _Output.BindAxis(axis));
		Assert.Equal([1, -1, after, after], Watch(runtime, 4, () => _Output.GetAxisValue(axis)));
	}

	/// <summary>The loop has to wake up for each step, also if no input moves.</summary>
	[Fact]
	public void TheLoop_WakesUpForEachStep()
	{
		using var runtime = Build();
		runtime.ProcessFrame();
		runtime.Send(new() { Control = _Output.BindButton(5), After = TimeSpan.FromSeconds(3) });
		runtime.ProcessFrame();
		Assert.Equal(3000, runtime.ComputeWaitTimeoutMs());
		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(3));
		Assert.Equal(0, runtime.ComputeWaitTimeoutMs());
		runtime.ProcessFrame();
		Assert.Equal(1000, runtime.ComputeWaitTimeoutMs());
	}

	/// <summary>A game takes the first thing that moves. So nothing else does, and afterwards everything is as the inputs are then.</summary>
	[Fact]
	public void NothingElseMoves_WhileItIsSent()
	{
		using var runtime = Build();
		_Stick.SetAxisValue(Axis.X, 0.25);
		runtime.Send(new() { Control = _Output.BindButton(5), After = TimeSpan.FromSeconds(1) });
		runtime.ProcessFrame();
		_Stick.SetAxisValue(Axis.X, 0.5);
		runtime.ProcessFrame();
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X));

		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(1));
		_Stick.SetAxisValue(Axis.X, 0.75);
		_Stick.PressButton(1);
		runtime.ProcessFrame();
		Assert.Equal((0.5, false, true), (_Output.GetAxisValue(Axis.X), _Output.GetButtonState(1), _Output.GetButtonState(5)));

		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(1));
		runtime.ProcessFrame();
		Assert.Equal((0.75, true, false), (_Output.GetAxisValue(Axis.X), _Output.GetButtonState(1), _Output.GetButtonState(5)));
	}

	/// <summary>An output that a route holds goes up first, because the game only takes a press. It is held again afterwards.</summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	public void WhatARouteHolds_IsLetGoFirst_AndHeldAgain(int button)
	{
		using var runtime = Build();
		_Stick.PressButton(button);
		runtime.ProcessFrame();
		SendNow(runtime, button == 1 ? _Output.BindButton(1) : _Output.BindHat(1, HatDirection.Up));
		Assert.Equal([false, false, true, true, true, true], Watch(runtime, 6, () => button == 1 ? _Output.GetButtonState(1) : _Output.GetHat(1) == HatDirection.Up));
		_Stick.ReleaseButton(button);
		runtime.ProcessFrame();
		Assert.Equal((false, null), (_Output.GetButtonState(1), _Output.GetHat(1)));
	}

	/// <summary>It was ended, or something else is sent instead.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ANewOrder_EndsTheOneBefore(bool isAnother)
	{
		using var runtime = Build();
		SendNow(runtime, _Output.BindButton(5), times: 3);
		runtime.ProcessFrame();
		Assert.True(_Output.GetButtonState(5));
		Assert.True(runtime.Send(isAnother ? new() { Control = _Output.BindButton(6), After = TimeSpan.FromSeconds(1) } : null));
		runtime.ProcessFrame();
		Assert.False(_Output.GetButtonState(5));
		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(1));
		runtime.ProcessFrame();
		Assert.Equal(isAnother, _Output.GetButtonState(6));
	}

	[Fact]
	public void OnlyAnOutputThatItHas_IsSent()
	{
		using var runtime = Build();
		Assert.False(runtime.Send(new() { Control = new OutputButtonBinding(7, 1) }));
		runtime.Pause();
		HashSet<uint> ids = [_Output.DeviceId];
		runtime.ReleaseOutputs(ids);
		Assert.False(runtime.Send(new() { Control = _Output.BindButton(5) }));
		runtime.ReclaimOutputs(ids);
		Assert.True(runtime.Send(new() { Control = _Output.BindButton(5) }));
		runtime.Dispose();
		Assert.False(runtime.Send(new() { Control = _Output.BindButton(5) }));
	}

	/// <summary>The profile is paused as long as the editor is in front. It goes on when the game is, and that is when the game can see it.</summary>
	[Theory]
	[InlineData(4, true)]
	[InlineData(14, false)]
	public void PausedUntilTheGameIsInFront_ItWaits_ButNotForever(int seconds, bool isSent)
	{
		using var runtime = Build(new PauseSwitch());
		runtime.ProcessFrame();
		runtime.Pause();
		Assert.True(runtime.Send(new() { Control = _Output.BindButton(5) }));
		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(seconds));
		runtime.Resume();
		Assert.Equal(isSent, _Output.GetButtonState(5));
	}

	[Fact]
	public void APause_LetsItGo()
	{
		using var runtime = Build();
		SendNow(runtime, _Output.BindButton(5), times: 3);
		runtime.ProcessFrame();
		runtime.Pause();
		Assert.False(_Output.GetButtonState(5));
		_Fakes.TimeSource.Advance(TimeSpan.FromSeconds(1));
		runtime.Resume();
		Assert.False(_Output.GetButtonState(5));
	}

	/// <summary>An Apply in that moment.</summary>
	[Fact]
	public void TheNextRuntime_DoesntFindItPressed()
	{
		using var old = Build();
		_Stick.PressButton(1);
		old.ProcessFrame();
		SendNow(old, _Output.BindButton(5));
		old.ProcessFrame();
		Assert.True(_Output.GetButtonState(5));
		using var next = Build();
		next.TakeOverFrom(old);
		Assert.Equal((false, true), (_Output.GetButtonState(5), _Output.GetButtonState(1)));
	}

	/// <summary>The device doesn't have it. Everything else goes on.</summary>
	[Fact]
	public void WhatTheDeviceRefuses_EndsNothingElse()
	{
		using var runtime = Build();
		_Stick.SetAxisValue(Axis.X, 0.5);
		SendNow(runtime, _Output.BindButton(99));
		runtime.ProcessFrame();
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X));
	}
}
