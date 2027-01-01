namespace SharpSticks.Tests;

/// <summary>Zones, toggles and inverted buttons in the runtime.</summary>
public sealed class StateTests : IDisposable
{
	private static readonly TimeSpan _FrameTime = TimeSpan.FromMilliseconds(1);

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>? _Runtime;

	public StateTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(8).Build();
	}

	public void Dispose()
	{
		_Runtime?.Dispose();
		_Fakes.Dispose();
	}

	private AxisBinding X => _Stick.BindAxis(Axis.X);
	private ButtonBinding Button(int number) => _Stick.BindButton(number);

	private void Build(ImmutableArray<Layer> layers, params IConfigurableRoute[] routes) =>
		_Runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [..routes], Layers = layers,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
		});

	/// <summary>Puts each source on the output button with its number, from 1 on.</summary>
	private void Show(params IButtonSource[] sources) =>
		Build([], [..sources.Select((source, index) => source.RouteTo(_Output.BindButton(index + 1)))]);

	private bool Step(int output = 1)
	{
		_Fakes.TimeSource.Advance(_FrameTime);
		_Runtime!.ProcessFrame();
		return _Output.GetButtonState(output);
	}

	private bool At(double position)
	{
		_Stick.SetAxisValue(Axis.X, position);
		return Step();
	}

	private bool Press(int button, bool pressed = true)
	{
		_Stick.SetButtonState(button, pressed);
		return Step();
	}

	// ---- Zones ------------------------------------------------------------------------------------

	[Fact]
	public void AZone_LetsGoOnlyBeyondItsMargin()
	{
		Show(X.InZone(0.4, 0.6, margin: 0.1));
		Assert.False(At(0.35));
		Assert.True(At(0.5));
		Assert.True(At(0.35));
		Assert.False(At(0.25));
		Assert.False(At(0.35));
		Assert.True(At(0.5));
		Assert.True(At(0.65));
		Assert.False(At(0.75));
		Assert.False(At(0.65));
	}

	/// <summary>With the whole margin, the axis would have to go past its end.</summary>
	[Fact]
	public void AZoneNearAnEnd_LetsGoBeforeTheEnd()
	{
		var lever = X with { Mode = AxisMode.Unsigned };
		Show(lever.InZone(0.01, 1), lever.InZone(0, 0.99), lever.InZone(0, 1));
		At(0.5);
		Assert.Equal("111", Shown());
		At(0);
		Assert.Equal("011", Shown());
		At(1);
		Assert.Equal("101", Shown());

		string Shown() => string.Concat(Enumerable.Range(1, 3).Select(button => _Output.GetButtonState(button) ? '1' : '0'));
	}

	[Fact]
	public void EqualZones_FillTheAxis_OrAPartOfIt()
	{
		static string Text(IEnumerable<AxisZoneState> zones) => string.Join(", ", zones.Select(static zone => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{zone.Min:0.###} to {zone.Max:0.###}")));
		Assert.Equal("-1 to -0.5, -0.5 to 0, 0 to 0.5, 0.5 to 1", Text(X.InEqualZones(4)));
		Assert.Equal("0.1 to 0.267, 0.267 to 0.433, 0.433 to 0.6", Text(X.InEqualZones(3, from: 0.1, to: 0.6)));
		Assert.Equal("0 to 0.5, 0.5 to 1", Text((X with { Mode = AxisMode.Unsigned }).InEqualZones(2)));
		Assert.Throws<ArgumentOutOfRangeException>(() => X.InEqualZones(0));

		Show([..X.InEqualZones(4, margin: 0)]);
		At(0.7);
	}

	[Fact]
	public void BothEdges_BelongToTheZone()
	{
		Show(X.InZone(-1, 0, margin: 0));
		Assert.True(At(0));
		Assert.False(At(0.001));
		Assert.True(At(-1));
	}

	[Fact]
	public void AnInvertedZone_IsPressedOutside()
	{
		Show(X.InZone(0.4, 0.6, margin: 0.1).Inverted());
		Assert.True(At(0));
		Assert.False(At(0.5));
		Assert.False(At(0.35));
		Assert.True(At(0.25));
	}

	[Fact]
	public void AZoneWithoutItsDevice_IsNotPressed_AndHasToBeEnteredAgain()
	{
		Show(X.InZone(0.4, 0.6, margin: 0.1), X.InZone(0.4, 0.6, margin: 0.1).Inverted());
		Assert.True(At(0.5));
		_Stick.FailWith = "gone";
		Assert.False(Step());
		Assert.False(Step(2));
		_Stick.FailWith = null;
		Assert.False(At(0.35));
		Assert.True(Step(2));
		Assert.True(At(0.5));
	}

	[Theory]
	[InlineData(0.5, 0.4, 0.02)]
	[InlineData(0.4, 0.5, -0.1)]
	[InlineData(double.NaN, 0.5, 0.02)]
	[InlineData(0.4, 0.5, double.NaN)]
	public void AZoneThatCantWork_IsRefused(double min, double max, double margin) =>
		Assert.Throws<InvalidOperationException>(() => Show(X.InZone(min, max, margin)));

	// ---- Toggles ----------------------------------------------------------------------------------

	[Fact]
	public void EachPress_Switches()
	{
		Show(Button(1).Toggled(), Button(1).Toggled().Inverted());
		Assert.False(Step());
		Assert.True(Step(2));
		Assert.True(Press(1));
		Assert.True(Step());
		Assert.False(Step(2));
		Assert.True(Press(1, false));
		Assert.False(Press(1));
		Assert.True(Step(2));
	}

	[Fact]
	public void AButtonThatIsHeldAtTheStart_IsNoPress()
	{
		_Stick.PressButton(1);
		Show(Button(1).Toggled());
		Assert.False(Step());
		Assert.False(Press(1, false));
		Assert.True(Press(1));
	}

	[Fact]
	public void AToggle_KeepsItsValueWhileTheDeviceIsAway()
	{
		Show(Button(1).Toggled());
		Step();
		Assert.True(Press(1));
		Press(1, false);
		_Stick.FailWith = "gone";
		Assert.True(Step());
		Assert.True(Press(1));
		_Stick.FailWith = null;
		Assert.True(Step());
		Press(1, false);
		Assert.False(Press(1));
	}

	// ---- Inverted ---------------------------------------------------------------------------------

	[Fact]
	public void AnInvertedButton_IsNotPressedWithoutItsDevice()
	{
		Show(Button(1).Inverted());
		Assert.True(Step());
		Assert.False(Press(1));
		Assert.True(Press(1, false));
		_Stick.FailWith = "gone";
		Assert.False(Step());
	}

	[Fact]
	public void AStateOnTopOfAStateOfALostDevice_IsOffToo()
	{
		var zone = X.InZone(0.4, 0.6);
		var both = new ComputedSourceTests.BothHeld { First = zone, Second = zone };
		Show(both, both.Inverted(), zone.Inverted());
		Assert.False(At(0.9));
		Assert.True(Step(2));
		Assert.True(Step(3));

		_Stick.FailWith = "gone";
		Assert.False(Step());
		// Not on because what it reads is off: nobody moved the stick out of the zone.
		Assert.False(Step(2));
		Assert.False(Step(3));
	}

	[Fact]
	public void AStateThatIsAsBeforeTheLoss_IsNoNewPress()
	{
		var inverted = Button(1).Inverted();
		Show(inverted, inverted.Toggled(), new ComputedSourceTests.BothHeld { First = inverted, Second = inverted }.Inverted());
		Assert.True(Step());
		// What is on from the start is no press for the toggle.
		Assert.False(Step(2));

		_Stick.FailWith = "gone";
		Assert.False(Step());
		_Stick.FailWith = null;
		// Released as before: it stays off until the button has really been pressed once, and nothing that reads it sees a press.
		Assert.False(Step());
		Assert.False(Step(2));
		Assert.False(Step(3));

		Assert.False(Press(1));
		// Only now the one on top is on: the button is really down.
		Assert.True(Step(3));
		// And letting it go is the first press that the toggle sees.
		Assert.True(Press(1, false));
		Assert.True(Step(2));
	}

	[Fact]
	public void AStateThatChangedWhileItsDeviceWasAway_IsAPress()
	{
		var inverted = Button(1).Inverted();
		Show(inverted, inverted.Toggled(), X.InZone(0.4, 0.6));
		Assert.False(Press(1));
		Assert.False(Step(2));
		Assert.False(At(0.9));

		_Stick.FailWith = "gone";
		Assert.False(Step());
		_Stick.SetButtonState(1, false);
		_Stick.SetAxisValue(Axis.X, 0.5);
		_Stick.FailWith = null;

		Assert.True(Step());
		Assert.True(Step(3));
		// A toggle takes whatever comes back on as held all the time, as it does with a button.
		Assert.False(Step(2));
	}

	[Fact]
	public void InvertingTwice_GivesTheSourceItself()
	{
		IButtonSource[] sources = [Button(1), Button(1).Toggled(), X.InZone(0, 1), Button(1).Inverted()];
		foreach (var source in sources)
		{
			Assert.NotEqual(source, source.Inverted());
			Assert.Equal(source, source.Inverted().Inverted());
		}
	}

	// ---- In each other ----------------------------------------------------------------------------

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void States_ReadEachOtherInTheSameFrame_WhateverComesFirst(bool isReversed)
	{
		var zone = X.InZone(0.5, 1);
		var toggle = zone.Toggled();
		IButtonSource[] sources = [zone, toggle, toggle.Inverted().Toggled()];
		var routes = sources.Select((source, index) => source.RouteTo(_Output.BindButton(index + 1)));
		Build([], [..isReversed ? routes.Reverse() : routes]);

		Assert.False(At(0));
		Assert.True(At(1));
		Assert.True(_Output.GetButtonState(2));
		Assert.False(_Output.GetButtonState(3));
		Assert.False(At(0));
		Assert.True(_Output.GetButtonState(2));
		Assert.True(At(1));
		Assert.False(_Output.GetButtonState(2));
		// The inverted toggle went on now, which is a press for the last one.
		Assert.True(_Output.GetButtonState(3));
	}

	[Fact]
	public void AState_SwitchesALayerInTheSameFrame()
	{
		Build([new("boost")],
			X.InZone(0.5, 1).UseLayer("boost"),
			Button(1).RouteTo(_Output.BindButton(1)),
			Button(1).RouteTo(_Output.BindButton(2)).In("boost"));
		_Stick.PressButton(1);
		Assert.True(At(0));
		Assert.False(At(1));
		Assert.True(_Output.GetButtonState(2));
	}

	/// <summary>Leads back to itself through a toggle, as only code can.</summary>
	private sealed record Loop(string Name) : IComputedButtonSource
	{
		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice
		{
			context.RegisterButtonSource(new Loop(Name).Toggled());
			throw new InvalidOperationException("Not reached.");
		}

		public override string ToString() => Name;
	}

	private sealed record Endless(int Number) : IComputedButtonSource
	{
		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice
		{
			context.RegisterButtonSource(new Endless(Number + 1));
			throw new InvalidOperationException("Not reached.");
		}
	}

	[Fact]
	public void ACircle_IsRefusedWithItsPath()
	{
		var problem = Assert.Throws<InvalidOperationException>(() => Show(Button(1), new Loop("A")));
		Assert.StartsWith("These sources read each other in a loop: A -> ", problem.Message);
		Assert.EndsWith(" -> A.", problem.Message);
	}

	[Fact]
	public void EverNewSources_AreRefused()
	{
		var problem = Assert.Throws<InvalidOperationException>(() => Show(new Endless(0)));
		Assert.StartsWith("More than 64 sources", problem.Message);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	public void AState_CanRecenterTheMouse(int state)
	{
		IButtonSource source = state switch
		{
			0 => X.InZone(0.5, 1),
			1 => Button(1).Toggled(),
			_ => Button(1).Inverted(),
		};
		_Stick.SetButtonState(1, source is InvertedButton);
		Build([], Mouse.X.AsVirtualStick(100, source).RouteTo(_Output.BindAxis(Axis.X)));
		Step();
		Move(30, 0.3);

		// In the frame of the press already.
		_Stick.SetAxisValue(Axis.X, 0.7);
		_Stick.SetButtonState(1, source is not InvertedButton);
		Move(30, 0);
		Move(30, 0);

		_Stick.SetAxisValue(Axis.X, 0);
		_Stick.SetButtonState(1, source is InvertedButton);
		// The toggle is still on.
		Move(-20, source is ToggleState ? 0 : -0.2);
		return;

		void Move(int counts, double expected)
		{
			_Fakes.HostInput.Mouse.Move(counts, 0);
			Step();
			Assert.Equal(expected, _Output.GetAxisValue(Axis.X), 1e-9);
		}
	}

	// ---- The rest ---------------------------------------------------------------------------------

	[Fact]
	public void TheNextRuntime_KeepsWhatIsOn()
	{
		Show(Button(1).Toggled(), X.InZone(0.4, 0.6, margin: 0.1), Button(2).Toggled());
		At(0.5);
		Assert.True(Press(1));

		using var next = new StateTests();
		// Inverting a state in between doesn't switch it.
		next.Show(next.Button(1).Toggled().Inverted(), next.X.InZone(0.4, 0.6, margin: 0.1), next.Button(2).Toggled());
		next._Stick.PressButton(1);
		next._Stick.PressButton(2);
		next._Stick.SetAxisValue(Axis.X, 0.35);
		Traceable(next).ContinueFrom(Traceable(this));
		Assert.False(next.Step());
		Assert.True(next._Output.GetButtonState(2));
		Assert.False(next._Output.GetButtonState(3));

		static ITraceableRuntime Traceable(StateTests rig) => (ITraceableRuntime)rig._Runtime!;
	}

	/// <summary>Windows waits for no more than 64 handles at once, so the programs share one.</summary>
	[Fact]
	public void MoreThan64Programs_WakeTheRealLoop()
	{
		var programs = Enumerable.Range(0, 70).Select(static number => ProcessEvents.For($"game{number}.exe").Running).ToArray();
		Build([], [..programs.Select(program => program.RouteTo(_Output.BindButton(1)))]);
		using var stop = new CancellationTokenSource();
		Exception? failure = null;
		var loop = new Thread(() => failure = Record.Exception(() => _Runtime!.Run(stop.Token))) { IsBackground = true };
		loop.Start();
		try
		{
			// The last one, long after the loop has gone to sleep.
			Thread.Sleep(50);
			_Fakes.HostInput.SetProcess("game69.exe", running: true);
			Assert.True(SpinWait.SpinUntil(() => failure is not null || _Output.GetButtonState(1), TimeSpan.FromSeconds(10)));
			Assert.Null(failure);
		}
		finally
		{
			stop.Cancel();
			Assert.True(loop.Join(TimeSpan.FromSeconds(10)));
		}
	}

	[Fact]
	public void Frames_DontAllocate()
	{
		Show(X.InZone(0.5, 1), Button(1).Toggled(), Button(1).Inverted(), X.InZone(0.5, 1).Toggled().Inverted());
		for (var frame = 0; frame < 50; frame++)
		{
			Change(frame);
		}

		var before = AllocatedBytes.Start();
		for (var frame = 0; frame < 200; frame++)
		{
			Change(frame);
		}

		Assert.Equal(0, AllocatedBytes.Since(before));

		void Change(int frame)
		{
			_Stick.SetAxisValue(Axis.X, frame % 2);
			Press(1, frame % 3 == 0);
		}
	}
}
