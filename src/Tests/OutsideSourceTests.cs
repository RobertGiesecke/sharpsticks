using System.Runtime.CompilerServices;

namespace SharpSticks.Tests;

/// <summary>Computed sources whose data comes from outside, in the runtime.</summary>
public sealed class OutsideSourceTests : IDisposable
{
	private static readonly TimeSpan _FrameTime = TimeSpan.FromMilliseconds(4);
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private readonly string _Name = Guid.NewGuid().ToString();
	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice>? _Runtime;

	public OutsideSourceTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(16).Build();
	}

	public void Dispose()
	{
		_Runtime?.Dispose();
		_Fakes.Dispose();
	}

	private FakeGame Game => FakeGame.Named(_Name);
	private FakeGame.Button Gear => new() { Game = _Name };
	private FakeGame.GameAxis Lever => new() { Game = _Name };

	private RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> Options(params IConfigurableRoute[] routes) => new()
	{
		Name = "test", ConnectedDevices = _Fakes.InputDevices, Routes = [..routes],
		OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
	};

	private void Build(RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options) =>
		_Runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);

	/// <summary>Puts each source on the output button with its number, from 1 on.</summary>
	private void Show(params IButtonSource[] sources) =>
		Build(Options([..sources.Select((source, index) => source.RouteTo(_Output.BindButton(index + 1)))]));

	/// <summary>Runs a frame.</summary>
	/// <param name="count">The output buttons to look at, from 1 on.</param>
	private bool[] Step(int count = 1)
	{
		_Fakes.TimeSource.Advance(_FrameTime);
		_Runtime!.ProcessFrame();
		return [..Enumerable.Range(1, count).Select(_Output.GetButtonState)];
	}

	// ---- Without data -----------------------------------------------------------------------------

	[Fact]
	public void ItsValues_ReachTheOutputs()
	{
		Build(Options(Gear.RouteTo(_Output.BindButton(1)), Lever.RouteTo(_Output.BindAxis(Axis.X))));
		Assert.Equal([false], Step());
		Game.IsGearDown = true;
		Game.Lever = -0.6;
		Assert.Equal([true], Step());
		Assert.Equal(-0.6, _Output.GetAxisValue(Axis.X), 6);
	}

	/// <summary>Not at its last value, as an axis that is only unavailable would be. Also one that is made from it.</summary>
	[Fact]
	public void WithoutData_TheAxisIsAtRest()
	{
		Build(Options(
			Lever.RouteTo(_Output.BindAxis(Axis.X), scale: 0.5, offset: 0.25),
			new ComputedSourceTests.Distance { Axis = Lever }.RouteTo(_Output.BindAxis(Axis.Y))));
		Game.Lever = -0.8;
		Step();
		Assert.Equal(-0.15, _Output.GetAxisValue(Axis.X), 6);
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.Y), 6);

		Game.HasData = false;
		Step();
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X), 6);
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.Y), 6);

		Game.HasData = true;
		Step();
		Assert.Equal(-0.15, _Output.GetAxisValue(Axis.X), 6);
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.Y), 6);
	}

	/// <summary>An axis from two buttons of the game goes back too, and doesn't stay where it was.</summary>
	[Fact]
	public void WithoutData_AnAxisThatIsMadeFromItsButtons_IsAtRest()
	{
		var axis = new ComputedSourceTests.ButtonAxis { Left = _Stick.BindButton(1), Right = Gear, Ramp = TimeSpan.Zero };
		Build(Options(axis.RouteTo(_Output.BindAxis(Axis.X)), (axis with { Right = Lever.InZone(0.5, 1) }).RouteTo(_Output.BindAxis(Axis.Y))));
		Game.IsGearDown = true;
		Game.Lever = 1;
		Step();
		Assert.Equal((1.0, 1.0), (_Output.GetAxisValue(Axis.X), _Output.GetAxisValue(Axis.Y)));
		Game.HasData = false;
		Step();
		Assert.Equal((0.0, 0.0), (_Output.GetAxisValue(Axis.X), _Output.GetAxisValue(Axis.Y)));
	}

	[Fact]
	public void WithoutData_NoStateIsOn_InvertedOrNot()
	{
		var zone = Lever.InZone(0.4, 0.6);
		Show(Gear, Gear.Inverted(), zone, zone.Inverted(), new ComputedSourceTests.BothHeld { First = Gear, Second = Gear }.Inverted());
		Assert.Equal([false, true, false, true, true], Step(5));
		Game.HasData = false;
		Assert.Equal([false, false, false, false, false], Step(5));
		// And it stays so.
		Assert.Equal([false, false, false, false, false], Step(5));
	}

	/// <summary>A stick's button has to be let go first. A game that says the same as before would never get out of that.</summary>
	[Fact]
	public void WhenTheDataIsBack_EveryStateCountsAtOnce()
	{
		var zone = Lever.InZone(0.4, 0.6);
		Show(Gear, zone, zone.Inverted(), new ComputedSourceTests.BothHeld { First = Gear, Second = Gear }, Gear.Inverted());
		Game.IsGearDown = true;
		Game.Lever = 0.5;
		Assert.Equal([true, true, false, true, false], Step(5));
		Game.HasData = false;
		Assert.Equal([false, false, false, false, false], Step(5));
		Game.HasData = true;
		Assert.Equal([true, true, false, true, false], Step(5));

		Game.IsGearDown = false;
		Game.Lever = 0;
		Assert.Equal([false, false, true, false, true], Step(5));
		Game.HasData = false;
		Assert.Equal([false, false, false, false, false], Step(5));
		Game.HasData = true;
		Assert.Equal([false, false, true, false, true], Step(5));
	}

	/// <summary>A state that reads both still waits because of the stick, as without a game.</summary>
	[Fact]
	public void ALostStick_StillMakesItsStatesWait_AlsoIfTheDataWasGoneToo()
	{
		var either = new ComputedSourceTests.BothHeld { First = Gear, Second = _Stick.BindButton(1) }.Inverted();
		Show(either, _Stick.BindButton(1).Inverted(), Gear);
		Game.IsGearDown = true;
		Assert.Equal([true, true, true], Step(3));

		Game.HasData = false;
		Assert.Equal([false, true, false], Step(3));
		_Stick.FailWith = "gone";
		Assert.Equal([false, false, false], Step(3));
		Game.HasData = true;
		Assert.Equal([false, false, true], Step(3));
		_Stick.FailWith = null;
		Assert.Equal([false, false, true], Step(3));

		// Once really off, both go on.
		_Stick.PressButton(1);
		Assert.Equal([false, false, true], Step(3));
		_Stick.ReleaseButton(1);
		Assert.Equal([true, true, true], Step(3));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void WithoutData_AMacroRunsItsReleasePart(bool ofAState)
	{
		IButtonSource source = ofAState ? Gear.Inverted() : Gear;
		Build(Options(new ButtonMacroRoute
		{
			Binding = source,
			OnPress = [Macros.Press(_Output.BindButton(1))],
			OnRelease = [Macros.Release(_Output.BindButton(1)), Macros.Press(_Output.BindButton(2))],
		}));
		Game.IsGearDown = !ofAState;
		Step();
		Assert.Equal([true, false], Step(2));
		Game.HasData = false;
		Step();
		Assert.Equal([false, true], Step(2));
	}

	[Fact]
	public void WithoutData_ItsModeIsLeft_WithTheStepsForThat()
	{
		var landing = new Layer("landing") { OnDeactivated = [Macros.Press(_Output.BindButton(3))] };
		var parked = new Layer("parked");
		Build(Options(
			Gear.Inverted().UseLayer(parked), Gear.UseLayer(landing),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(landing),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(4)).In(parked)) with { Layers = [landing, parked] });
		_Stick.PressButton(1);
		Game.IsGearDown = true;
		Step();
		Assert.Equal([false, true, false, false], Step(4));
		Game.HasData = false;
		Step();
		Assert.Equal([true, false, true, false], Step(4));
	}

	/// <summary>"While the gear isn't down" is not true just because the game isn't running.</summary>
	[Fact]
	public void WithoutData_AnInvertedHoldSelectsNothing()
	{
		var flying = new Layer("flying");
		Build(Options(
			Gear.UseLayer(flying, inverted: true), _Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(flying)) with { Layers = [flying] });
		_Stick.PressButton(1);
		Assert.Equal([false, true], Step(2));
		Game.HasData = false;
		Assert.Equal([true, false], Step(2));
	}

	[Fact]
	public void WithLostDevicesUnavailable_ItIsUnavailableToo()
	{
		Build(Options(Lever.RouteTo(_Output.BindAxis(Axis.X)), Gear.RouteTo(_Output.BindButton(1)), Gear.Inverted().RouteTo(_Output.BindButton(2)))
			with { LostDevices = LostDevices.Unavailable });
		Game.Lever = 0.7;
		Assert.Equal([false, true], Step(2));
		Game.HasData = false;
		Assert.Equal([false, false], Step(2));
		// It keeps its last value then, as that of a stick.
		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), 6);
		Game.HasData = true;
		Assert.Equal([false, true], Step(2));
	}

	/// <summary>Also in the frame in which the data goes, whatever comes before and after it.</summary>
	[Fact]
	public void EverySource_IsAskedOncePerFrame()
	{
		var (before, after) = (new ComputedSourceTests.Counter(), new ComputedSourceTests.Counter());
		Build(Options(
			new ComputedSourceTests.Distance { Axis = _Stick.BindAxis(Axis.X), Calls = before }.InZone(0.5, 1).Toggled().RouteTo(_Output.BindButton(1)),
			Gear.RouteTo(_Output.BindButton(2)), Gear.Inverted().RouteTo(_Output.BindButton(3)),
			new ComputedSourceTests.Distance { Axis = _Stick.BindAxis(Axis.X), Factor = 0.5, Calls = after }.InZone(0.25, 1).Toggled().RouteTo(_Output.BindButton(4))));
		Step();
		Step();
		Game.HasData = false;
		_Stick.SetAxisValue(Axis.X, 1);
		// Each toggle switches once, and not twice or never.
		Assert.Equal([true, false, false, true], Step(4));
		Game.HasData = true;
		Assert.Equal([true, false, true, true], Step(4));
		Assert.Equal((4, 4, 3), (before.Count, after.Count, Game.Reads));
	}

	// ---- Opening and closing ----------------------------------------------------------------------

	[Fact]
	public void EqualSources_OpenOneConnection_WhichIsClosedOnce()
	{
		Show(Gear, Gear.Inverted(), new FakeGame.Button { Game = _Name });
		Assert.Equal((1, 1), (Game.Open, Game.Opened));
		_Runtime!.Dispose();
		_Runtime.Dispose();
		Assert.Equal(["open 1", "close 1"], Game.Log);
		// The thread of a source can be late.
		Game.Signal();
	}

	[Fact]
	public void APause_ClosesNothing()
	{
		Show(Gear);
		Step();
		_Runtime!.Pause();
		Game.IsGearDown = true;
		Assert.Equal(1, Game.Open);
		Assert.False(_Output.GetButtonState(1));
		_Runtime.Resume();
		Assert.True(_Output.GetButtonState(1));
		Assert.Equal(1, Game.Opened);
	}

	/// <summary>Whatever else goes wrong afterwards, while the runtime is made or right after it.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ARuntimeThatCantBeBuilt_LeavesNothingOpen(bool isBuiltAlready)
	{
		var options = isBuiltAlready
			? Options(Gear.RouteTo(_Output.BindButton(1)), Lever.RouteTo(_Output.BindAxis(Axis.X))) with { PauseWhen = ProcessEvents.For("game.exe").Running, HostInput = null }
			: Options(Gear.RouteTo(_Output.BindButton(1)), Lever.RouteTo(_Output.BindAxis(Axis.X)), 				// Macros come last.
				new ButtonMacroRoute { Binding = new Faulty(), OnPress = [Macros.Press(_Output.BindButton(2))] });
		Assert.ThrowsAny<Exception>(() => Build(options));
		Assert.Equal((0, 2), (Game.Open, Game.Opened));
		// The last one first.
		Assert.Equal(["open 1", "open 2", "close 2", "close 1"], Game.Log);
	}

	[Fact]
	public void OneThatCantBeClosed_DoesntKeepTheOthersOpen()
	{
		var stuck = new Stuck();
		Show(Gear, stuck, new FakeGame.Button { Game = _Name + "2" });
		_Runtime!.Dispose();
		Assert.Equal(0, Game.Open);
		Assert.Equal(0, FakeGame.Named(_Name + "2").Open);
	}

	/// <summary>So that an extension can go on with one connection instead of making a new one.</summary>
	[Fact]
	public void TheNextRuntime_OpensBeforeTheOldOneCloses()
	{
		var options = Options(Gear.RouteTo(_Output.BindButton(1))) with { DeviceOwnership = DeviceOwnership.Caller };
		using var old = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);
		Game.IsGearDown = true;
		old.ProcessFrame();
		var changes = _Output.ButtonChanges;
		using var next = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);
		((IHandoverRuntime)next).TakeOverFrom((IHandoverRuntime)old);
		old.Dispose();
		next.ProcessFrame();
		Assert.Equal(["open 1", "open 2", "close 1"], Game.Log);
		Assert.True(_Output.GetButtonState(1));
		Assert.Equal(changes, _Output.ButtonChanges);
	}

	/// <summary>The game says that there is data, and still nothing of it counts.</summary>
	[Fact]
	public void ARuntimeThatOpensNothing_HasNoData()
	{
		Game.IsGearDown = true;
		Game.Lever = 1;
		Build(Options(Gear.RouteTo(_Output.BindButton(1)), Gear.Inverted().RouteTo(_Output.BindButton(2)), Lever.RouteTo(_Output.BindAxis(Axis.X)))
			with { OpensOutsideSources = false });
		Assert.Equal([false, false], Step(2));
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 6);
		Assert.Equal((0, 0), (Game.Opened, Game.Reads));
	}

	/// <summary>Nobody would close what a modifier opens.</summary>
	[Fact]
	public void AModifier_GetsNoSignal()
	{
		var asked = new Asking();
		Build(Options(Lever.RouteTo(_Output.BindAxis(Axis.X), modifier: asked)));
		Assert.True(asked.IsAsked);
		Assert.Null(asked.Signal);
	}

	// ---- The loop ---------------------------------------------------------------------------------

	private async Task RunAsync(Func<Task> meanwhile)
	{
		using var stop = new CancellationTokenSource();
		var loop = Task.Factory.StartNew(() => _Runtime!.Run(stop.Token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
		try
		{
			await meanwhile();
		}
		finally
		{
			await stop.CancelAsync();
			await loop.WaitAsync(Patience.Limit);
		}
	}

	private static async Task UntilAsync(Func<bool> isSo, [CallerArgumentExpression(nameof(isSo))] string? what = null)
	{
		var end = DateTime.UtcNow + Patience.Limit;
		while (!isSo())
		{
			Assert.True(DateTime.UtcNow < end, what);
			await Task.Delay(2, TestContext.Current.CancellationToken);
		}
	}

	/// <summary>Without a condition in the setup, and without a device that moves.</summary>
	[Fact]
	public async Task ItsSignal_WakesTheLoop()
	{
		Game.Lever = 0.5;
		Build(Options(Gear.RouteTo(_Output.BindButton(1)), Lever.RouteTo(_Output.BindAxis(Axis.X))));
		await RunAsync(async () =>
		{
			// What is there from the start needs no signal.
			await UntilAsync(() => Math.Abs(_Output.GetAxisValue(Axis.X) - 0.5) < 1e-6);
			Game.IsGearDown = true;
			await UntilAsync(() => _Output.GetButtonState(1));
			Game.HasData = false;
			await UntilAsync(() => !_Output.GetButtonState(1) && _Output.GetAxisValue(Axis.X) == 0);
		});
	}

	[Fact]
	public async Task ItsSignal_WakesTheLoop_TogetherWithConditions()
	{
		Build(Options(Gear.RouteTo(_Output.BindButton(1)), ProcessEvents.For("game.exe").Running.RouteTo(_Output.BindButton(2))));
		await RunAsync(async () =>
		{
			Game.IsGearDown = true;
			await UntilAsync(() => _Output.GetButtonState(1));
			_Fakes.HostInput.SetProcess("game.exe", running: true);
			await UntilAsync(() => _Output.GetButtonState(2));
		});
	}

	[Fact]
	public async Task ASignalDuringAPause_ChangesNothingUntilItGoesOn()
	{
		using var pause = new PauseSwitch();
		Build(Options(Gear.RouteTo(_Output.BindButton(1))) with { PauseWhen = pause, PauseUnless = ProcessEvents.For("game.exe").Running, PauseDelay = TimeSpan.Zero });
		_Fakes.HostInput.SetProcess("game.exe", running: true);
		await RunAsync(async () =>
		{
			pause.IsOn = true;
			await UntilAsync(() => _Runtime!.IsPaused);
			Game.IsGearDown = true;
			await Task.Delay(30, TestContext.Current.CancellationToken);
			Assert.True(_Runtime!.IsPaused);
			Assert.False(_Output.GetButtonState(1));
			pause.IsOn = false;
			await UntilAsync(() => _Output.GetButtonState(1));
		});
	}

	[Fact]
	public void Frames_DontAllocate_AlsoWhenTheDataGoesAndComes()
	{
		var game = new Switch();
		Build(Options(game.RouteTo(_Output.BindButton(1)), game.Inverted().RouteTo(_Output.BindButton(2)), game.Toggled().RouteTo(_Output.BindButton(3))));
		Frames(20);
		var before = AllocatedBytes.Start();
		Frames(200);
		Assert.Equal(0, AllocatedBytes.Since(before));

		void Frames(int count)
		{
			for (var frame = 0; frame < count; frame++)
			{
				(game.HasData, game.IsOn) = (frame % 5 != 0, frame % 2 == 0);
				_Fakes.TimeSource.Advance(_FrameTime);
				_Runtime!.ProcessFrame();
			}
		}
	}

	// ---- What keeps it from working ---------------------------------------------------------------

	private List<PartProblem> Problems()
	{
		var problems = new List<PartProblem>();
		((ITraceableRuntime)_Runtime!).ReadProblems(problems);
		return problems;
	}

	[Fact]
	public void WhatIsWrong_IsThereWithTheSourceItBelongsTo()
	{
		var other = new FakeGame.Button { Game = _Name + "2" };
		Show(Gear.Inverted(), other, new Silent());
		Assert.Empty(Problems());
		Game.Problem = "The game isn't running.";
		Assert.Equal([new(Gear, "The game isn't running.")], Problems());
		Game.Problem = " ";
		Assert.Empty(Problems());
		// One that fails says that instead.
		FakeGame.Named(_Name + "2").ProblemFails = new InvalidOperationException("No access.");
		Assert.Equal([new(other, "No access.")], Problems());
		_Runtime!.Dispose();
		Assert.Empty(Problems());
	}

	[Fact]
	public void TheLiveValue_IsNoneWithoutData()
	{
		Show(Gear, Gear.Inverted());
		var runtime = (ITraceableRuntime)_Runtime!;
		var trace = runtime.EnableTrace();
		var frame = trace.CreateFrame();
		trace.Watch([], controls: true);
		Assert.Equal([false, true], Now());
		Game.HasData = false;
		Assert.Equal([null, null], Now());
		Game.HasData = true;
		Game.IsGearDown = true;
		Assert.Equal([true, false], Now());

		bool?[] Now()
		{
			Step();
			Assert.True(trace.TryRead(frame));
			return
			[
				..runtime.Controls.Index().Where(static control => control.Item.Kind == RuntimeControlKind.ComputedButton)
					.Select(control => frame.Controls[control.Index] is { IsAvailable: true, Value: var value } ? value != 0 : (bool?)null),
			];
		}
	}
	// ---- Further sources --------------------------------------------------------------------------

	private sealed record Faulty : IComputedButtonSource
	{
		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => throw new InvalidOperationException("on purpose");
	}

	private sealed record Stuck : IComputedButtonSource
	{
		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Runtime();

		private sealed class Runtime : IRuntimeButtonSource, IOutsideRuntimeSource
		{
			public bool IsAvailable => true;
			public bool IsPressed(InputFrame frame) => false;
			public void Dispose() => throw new InvalidOperationException("on purpose");
		}
	}

	/// <summary>Has nothing to say: the text is optional.</summary>
	private sealed record Silent : IComputedButtonSource
	{
		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => new Runtime();

		private sealed class Runtime : IRuntimeButtonSource, IOutsideRuntimeSource
		{
			public bool IsAvailable => false;
			public bool IsPressed(InputFrame frame) => true;

			public void Dispose()
			{
			}
		}
	}

	/// <summary>Changes without allocating anything itself.</summary>
	private sealed class Switch : IComputedButtonSource, IRuntimeButtonSource, IOutsideRuntimeSource
	{
		public bool HasData { get; set; }
		public bool IsOn { get; set; }
		public bool IsAvailable => HasData;
		public bool IsPressed(InputFrame frame) => IsOn;

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice => this;

		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public void Dispose()
		{
		}
	}

	private sealed class Asking : IAxisModifier
	{
		public bool IsAsked { get; private set; }
		public OutsideSignal? Signal { get; private set; }

		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice
		{
			(IsAsked, Signal) = (true, context.OutsideSignal);
			return new AxisCurve().CreateModifierRuntimeContext(context);
		}

		public void FillDevices(ICollection<int> deviceIds)
		{
		}
	}

	// ---- May choose, may not press ----------------------------------------------------------------

	private string Refused(RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options) => Assert.Throws<InvalidOperationException>(() => Build(options)).Message;

	[Fact]
	public void AMarkedSource_CantWorkARoute_InASetupInCode()
	{
		var rule = new FakeGame.Rule { Game = _Name };
		var state = new FakeGame.State { Game = _Name };
		var button = _Output.BindButton(1);

		Assert.Equal("'Rule' can't be the input of a route. The game doesn't allow that.", Refused(Options(rule.RouteTo(button))));
		Assert.Equal("'State' can't press anything, so it can't be the input of a route.", Refused(Options(state.RouteTo(button))));
		Assert.Equal("What comes from 'Rule' can't be the input of a route. The game doesn't allow that.", Refused(Options(rule.Toggled().Inverted().RouteTo(button))));
		Assert.Equal("What comes from 'State' can't press anything, so it can't be the input of a route.", Refused(Options(state.Inverted().RouteTo(button))));
		Assert.Equal("'Rule' can't start a macro. The game doesn't allow that.", Refused(Options(new ButtonMacroRoute { Binding = rule, OnPress = [button.Press()], OnRelease = [button.Release()] })));
	}

	[Fact]
	public void AMarkedSource_MayChooseALayer_ButNotOneWithSteps()
	{
		var rule = new FakeGame.Rule { Game = _Name };
		var button = _Output.BindButton(1);
		var plain = new Layer("Landing");
		var steps = new Layer("Docking") { OnActivated = [button.Press()], OnDeactivated = [button.Release()] };
		var above = new Layer("Above", steps);

		Assert.Equal("'Rule' can't switch to 'Docking', which has steps that run when it starts or ends. The game doesn't allow that.", Refused(Options(rule.UseLayer(steps)) with { Layers = [steps] }));
		Assert.Equal("'Rule' can't switch to 'Above', which is based on 'Docking' with its steps. The game doesn't allow that.", Refused(Options(rule.UseLayer(above)) with { Layers = [steps, above] }));
		Assert.Equal("'Rule' can't switch to 'Landing', because that can end 'Docking', which has steps that run when it starts or ends. The game doesn't allow that.",
			Refused(Options(_Stick.BindButton(1).CycleLayers(steps, Layer.Main), rule.UseLayer(plain)) with { Layers = [plain, steps] }));
	}

	[Fact]
	public void AMarkedSource_ChoosesALayer()
	{
		var button = _Output.BindButton(1);
		var plain = new Layer("Landing");
		Build(Options(new FakeGame.Rule { Game = _Name }.UseLayer(plain), _Stick.BindButton(1).RouteTo(button).In(plain)) with { Layers = [plain] });
		Game.IsGearDown = true;
		_Stick.PressButton(1);
		Assert.Equal([true], Step());
	}
}
