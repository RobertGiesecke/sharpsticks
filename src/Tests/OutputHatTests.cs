using SharpSticks.OutputAbstractions;

namespace SharpSticks.Tests;

/// <summary>Hats of output devices: each direction is a target like a button, and the hat goes to the sum of what is held.</summary>
public sealed class OutputHatTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public OutputHatTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(12).AddHats(1).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).AddHats(2).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> Options(params IConfigurableRoute[] routes) => new()
	{
		Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource,
		HostInput = _Fakes.HostInput, DeviceOwnership = DeviceOwnership.Caller, Routes = [..routes],
	};

	private Runtime<FakeJoystickDevice, FakeOutputDevice> Build(params IConfigurableRoute[] routes) =>
		(Runtime<FakeJoystickDevice, FakeOutputDevice>)Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(Options(routes));

	/// <summary>Button n pushes the hat in the n-th direction, from up and then clockwise.</summary>
	private IConfigurableRoute[] EightButtons() =>
		[..Enum.GetValues<HatDirection>().Select(direction => _Stick.BindButton((int)direction + 1).RouteTo(_Output.BindHat(1, direction)))];

	[Theory]
	[InlineData(HatDirection.Up, HatDirection.Up)]
	[InlineData(HatDirection.DownLeft, HatDirection.DownLeft)]
	[InlineData(HatDirection.UpRight, HatDirection.Up, HatDirection.Right)]
	[InlineData(HatDirection.DownRight, HatDirection.Right, HatDirection.Down)]
	[InlineData(HatDirection.DownLeft, HatDirection.Left, HatDirection.Down)]
	[InlineData(HatDirection.UpLeft, HatDirection.Up, HatDirection.Left)]
	[InlineData(null, HatDirection.Up, HatDirection.Down)]
	[InlineData(null, HatDirection.Left, HatDirection.Right)]
	[InlineData(HatDirection.Right, HatDirection.Up, HatDirection.Right, HatDirection.Down)]
	[InlineData(HatDirection.Up, HatDirection.Up, HatDirection.Right, HatDirection.Left)]
	[InlineData(null, HatDirection.Up, HatDirection.Right, HatDirection.Down, HatDirection.Left)]
	[InlineData(HatDirection.UpRight, HatDirection.UpRight, HatDirection.Up)]
	[InlineData(HatDirection.Right, HatDirection.UpRight, HatDirection.Down)]
	public void TheHatGoesToTheSumOfWhatIsHeld(HatDirection? expected, params HatDirection[] held)
	{
		using var runtime = Build(EightButtons());
		foreach (var direction in held)
		{
			_Stick.PressButton((int)direction + 1);
		}

		runtime.ProcessFrame();
		Assert.Equal(expected, _Output.GetHat(1));
		Assert.Null(_Output.GetHat(2));

		foreach (var direction in held)
		{
			_Stick.ReleaseButton((int)direction + 1);
		}

		runtime.ProcessFrame();
		Assert.Null(_Output.GetHat(1));
	}

	/// <summary>A game must not see the hat at rest on its way, and the device gets it once.</summary>
	[Fact]
	public void FromOneDirectionToTheNext_IsOneWrite()
	{
		using var runtime = Build(EightButtons());
		_Stick.PressButton(1);
		runtime.ProcessFrame();
		var writes = _Output.HatWrites;

		_Stick.ReleaseButton(1);
		_Stick.PressButton(3);
		runtime.ProcessFrame();
		runtime.ProcessFrame();

		Assert.Equal(HatDirection.Right, _Output.GetHat(1));
		Assert.Equal(writes + 1, _Output.HatWrites);
	}

	[Fact]
	public void TwoRoutesOnOneDirection_CountLikeOnOneButton()
	{
		using var runtime = Build(
			_Stick.BindButton(1).RouteTo(_Output.BindHat(1, HatDirection.Up)),
			_Stick.BindButton(2).RouteTo(_Output.BindHat(1, HatDirection.Up)));
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		runtime.ProcessFrame();
		_Stick.ReleaseButton(1);
		runtime.ProcessFrame();
		Assert.Equal(HatDirection.Up, _Output.GetHat(1));
		_Stick.ReleaseButton(2);
		runtime.ProcessFrame();
		Assert.Null(_Output.GetHat(1));
	}

	/// <summary>The four main directions of an input hat are enough for all eight places.</summary>
	[Fact]
	public void AWholeHat_IsPassedOnWithFourRoutes()
	{
		HatDirection[] main = [HatDirection.Up, HatDirection.Right, HatDirection.Down, HatDirection.Left];
		using var runtime = Build([..main.Select(direction => _Stick.BindHat(1, direction).RouteTo(_Output.BindHat(2, direction)))]);
		foreach (var direction in Enum.GetValues<HatDirection>().Select(static direction => (HatDirection?)direction).Append(null))
		{
			_Stick.SetHat(1, direction);
			runtime.ProcessFrame();
			Assert.Equal(direction, _Output.GetHat(2));
		}
	}

	[Fact]
	public void MacrosAndZones_PushItToo()
	{
		var wait = Macros.WaitFor(TimeSpan.FromMilliseconds(10));
		using var runtime = Build(
			_Stick.BindButton(1).ComplexRoute(new()
			{
				OnPress = [_Output.BindHat(1, HatDirection.Up).Press(), wait, _Output.BindHat(1, HatDirection.Right).Press(), wait,
					_Output.BindHat(1, HatDirection.Up).Release(), wait, _Output.BindHat(1, HatDirection.Right).Release()],
			}),
			_Stick.BindAxis(Axis.X).RouteWhenInRange(0.5, 1, _Output.BindHat(2, HatDirection.Left)));
		_Stick.PressButton(1);
		_Stick.SetAxisValue(Axis.X, 0.8);
		List<HatDirection?> seen = [];
		for (var step = 0; step < 4; step++)
		{
			runtime.ProcessFrame();
			seen.Add(_Output.GetHat(1));
			_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(11));
		}

		Assert.Equal([HatDirection.Up, HatDirection.UpRight, HatDirection.Right, null], seen);
		Assert.Equal(HatDirection.Left, _Output.GetHat(2));
		_Stick.SetAxisValue(Axis.X, 0);
		runtime.ProcessFrame();
		Assert.Null(_Output.GetHat(2));
	}

	[Fact]
	public void AFrameAllocatesNothing()
	{
		using var runtime = Build([
			..EightButtons(),
			_Stick.BindButton(9).ComplexRoute(new()
			{
				OnPress = [..Enum.GetValues<HatDirection>().Select(direction => _Output.BindHat(2, direction).Press())],
				OnRelease = [..Enum.GetValues<HatDirection>().Select(direction => _Output.BindHat(2, direction).Release())],
			}),
		]);
		Run();
		var writes = _Output.HatWrites;
		var start = AllocatedBytes.Start();
		Run();
		Assert.Equal(0, AllocatedBytes.Since(start));
		Assert.True(_Output.HatWrites > writes + 60);

		void Run()
		{
			for (var frame = 0; frame < 120; frame++)
			{
				_Stick.SetButtonState(frame % 9 + 1, frame % 2 == 0);
				_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(4));
				runtime.ProcessFrame();
			}
		}
	}

	[Fact]
	public void APause_LetsItGo_AndItIsBackAfterwards()
	{
		using var runtime = Build(EightButtons());
		_Stick.PressButton(1);
		runtime.ProcessFrame();
		runtime.Pause();
		Assert.Null(_Output.GetHat(1));

		_Stick.PressButton(3);
		runtime.Resume();
		Assert.Equal(HatDirection.UpRight, _Output.GetHat(1));
	}

	/// <summary>Another profile has the device for a while, and is killed with a hat that is pushed.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void AHatThatAnotherProfileLeftPushed_IsPutRight(bool goesOn)
	{
		using var runtime = Build(EightButtons());
		_Stick.PressButton(1);
		runtime.ProcessFrame();
		runtime.Pause();
		HashSet<uint> ids = [_Output.DeviceId];
		runtime.ReleaseOutputs(ids);
		_Output.PushAsAnother(1, HatDirection.Down);
		_Output.PushAsAnother(2, HatDirection.Down);

		if (goesOn)
		{
			runtime.ReclaimOutputsAndResume(ids);
		}
		else
		{
			runtime.ReclaimOutputs(ids);
		}

		Assert.Equal(goesOn ? HatDirection.Up : null, _Output.GetHat(1));
		Assert.Null(_Output.GetHat(2));
	}

	[Fact]
	public void GivenUpAsAWhole_ItIsWrittenAgain()
	{
		using var runtime = Build(EightButtons());
		runtime.ProcessFrame();
		runtime.ReleaseOutputs();
		_Output.PushAsAnother(1, HatDirection.Down);
		runtime.ReclaimOutputs();
		runtime.ProcessFrame();
		Assert.Null(_Output.GetHat(1));
	}

	/// <summary>An Apply while the hat is pushed: it stays where it is if the new state pushes it too.</summary>
	[Fact]
	public void TheNextRuntime_TakesItOver()
	{
		using var old = Build([..EightButtons(), _Stick.BindButton(10).RouteTo(_Output.BindHat(2, HatDirection.Left))]);
		_Stick.PressButton(1);
		_Stick.PressButton(10);
		old.ProcessFrame();
		Assert.Equal(HatDirection.Left, _Output.GetHat(2));

		using var same = Build(EightButtons());
		same.TakeOverFrom(old);
		Assert.Equal(HatDirection.Up, _Output.GetHat(1));
		Assert.Null(_Output.GetHat(2));

		// The same button pushes it somewhere else now.
		using var other = Build(_Stick.BindButton(1).RouteTo(_Output.BindHat(1, HatDirection.Right)));
		other.TakeOverFrom(same);
		Assert.Equal(HatDirection.Right, _Output.GetHat(1));

		using var none = Build(_Stick.BindButton(1).RouteTo(_Output.BindButton(1)));
		none.TakeOverFrom(other);
		Assert.Null(_Output.GetHat(1));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void TheNextProcess_LetsGoOfWhatItDoesntHold(bool isPaused)
	{
		using var old = Build([..EightButtons(), _Stick.BindButton(10).RouteTo(_Output.BindHat(2, HatDirection.Left))]);
		_Stick.PressButton(1);
		_Stick.PressButton(10);
		old.ProcessFrame();
		var handover = old.CaptureHandover();
		Assert.Equal([new(1, 1), new(1, 2)], handover.HeldHats.OrderBy(static hat => hat.Hat));

		var pause = new PauseSwitch { IsOn = isPaused };
		using var next = (Runtime<FakeJoystickDevice, FakeOutputDevice>)Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(
			Options(EightButtons()) with { KeepOutputValues = true, PauseWhen = pause, PauseDelay = TimeSpan.Zero });
		next.TakeOver(handover);
		Assert.Equal(isPaused ? null : HatDirection.Up, _Output.GetHat(1));
		Assert.Null(_Output.GetHat(2));
	}

	/// <summary>A vJoy device keeps what was written last, so a script that ends would leave the hat pushed.</summary>
	[Fact]
	public async Task TheEndOfAScript_LetsEverythingGo()
	{
		using var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(Options(
			_Stick.BindButton(1).RouteTo(_Output.BindHat(1, HatDirection.Up)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1))) with { DeviceOwnership = DeviceOwnership.Runtime });
		_Stick.PressButton(1);
		runtime.ProcessFrame();
		Assert.Equal((HatDirection.Up, true), (_Output.GetHat(1), _Output.GetButtonState(1)));
		using var stop = new CancellationTokenSource();
		await stop.CancelAsync();
		runtime.Run(stop.Token);
		Assert.Null(_Output.GetHat(1));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(5)]
	public void AHatThatCantBe_IsRefused(int number)
	{
		var exception = Assert.Throws<InvalidOperationException>(() => Build(_Stick.BindButton(1).RouteTo(_Output.BindHat(number, HatDirection.Up))));
		Assert.Contains("from 1 to 4", exception.Message);
	}

	private sealed class Asked : IOutputDeviceFactory<FakeOutputDevice>
	{
		public List<OutputDeviceRequest> Requests { get; } = [];
		public IInputSynthesizer? InputSynthesizer => null;

		public Collections.Pooled.PooledList<FakeOutputDevice> EnumerateConnectedOutputDevices(IReadOnlyCollection<OutputDeviceRequest> requests,
			IReadOnlyList<JoystickDevice> availableInputs)
		{
			Requests.AddRange(requests);
			return [..requests.Select(static request => new FakeOutputDevice(request.DeviceId))];
		}
	}

	/// <summary>As many as were declared, or as are used if that is more. Only the used ones must be there.</summary>
	[Theory]
	[InlineData(0, 2, 2, 2)]
	[InlineData(4, 2, 4, 2)]
	[InlineData(1, 0, 1, 0)]
	public void TheDeviceIsAskedForItsHats(uint declared, int used, uint expected, uint highest)
	{
		// A number that no other test uses, because the list of declared devices is the same for all.
		var output = DeclaredOutputDevices.Register(70 + declared, 4, [Axis.X], declared);
		Assert.Equal(declared, output.HatCount);
		var factory = new Asked();
		using var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(Options(
			_Stick.BindButton(1).RouteTo(used == 0 ? output.BindButton(1) : output.BindHat(used, HatDirection.Up))) with { OutputDeviceFactory = factory });
		var request = Assert.Single(factory.Requests);
		Assert.Equal((expected, highest), (request.HatCount, request.HighestUsedHat));
	}

	/// <summary>A route from a hat of an output back to the same hat.</summary>
	[Fact]
	public void WhatPushesTheHatThatItReads_IsACircle()
	{
		var shadow = _Fakes.AddInputDevice("Virtual", deviceId: 9).AddButtons(1).AddHats(1).WithProductGuid(VirtualOutputProducts.VJoyProductGuid).Build();
		var route = shadow.BindHat(1, HatDirection.Up).RouteTo(_Output.BindHat(1, HatDirection.Right));
		var options = Options(route) with { PossibleCircles = PossibleCircles.Throw };
		var exception = Assert.Throws<InvalidOperationException>(() => Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options));
		Assert.Contains("hat 1", exception.Message);
		using var meant = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options with { ReadBack = [_Output.BindHat(1, HatDirection.Up)] });
	}
}
