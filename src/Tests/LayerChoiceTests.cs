namespace SharpSticks.Tests;

/// <summary>Which layer is chosen: the one before, the one at the start, the last one, and a layer that takes over nothing.</summary>
public sealed class LayerChoiceTests : IDisposable
{
	private sealed class Kept(string? layer = null) : ILastLayer
	{
		public string? Layer { get; private set; } = layer;
		public int Writes { get; private set; }
		public string? Read() => Layer;

		public void Write(string layer)
		{
			Layer = layer;
			Writes++;
		}
	}

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;
	private readonly Layer _First = new("first");
	private readonly Layer _Second = new("second");

	public LayerChoiceTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> Options(Layer[] layers, params IConfigurableRoute[] routes) => new()
	{
		Name = "test",
		DeviceOwnership = DeviceOwnership.Caller,
		ConnectedDevices = _Fakes.InputDevices,
		OutputDeviceFactory = _Fakes.OutputDeviceFactory,
		HostInput = _Fakes.HostInput,
		TimeSource = _Fakes.TimeSource,
		Layers = [..layers],
		Routes = [..routes],
	};

	/// <summary>Button 1 is held, and its output says which layer is active: 1 for the base, 2 for the first and 3 for the second.</summary>
	private IConfigurableRoute[] Shown(params IConfigurableRoute[] more) =>
	[
		_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
		_Stick.BindButton(1).RouteTo(_Output.BindButton(2)).In(_First),
		_Stick.BindButton(1).RouteTo(_Output.BindButton(3)).In(_Second),
		..more,
	];

	private int Active => Enumerable.Range(1, 3).Single(number => _Output.GetButtonState(number));

	private int Press(IFakesOutputRuntimeContext runtime, int button)
	{
		_Stick.PressButton(button);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.ReleaseButton(button);
		runtime.ProcessWithDefaultFrameTime();
		return Active;
	}

	[Fact]
	public void Back_GoesToTheLayerBefore_AndASecondTimeForwardAgain()
	{
		using var runtime = FakesRuntime.Build(Options([_First, _Second],
			Shown(_Stick.BindButton(5).CycleLayers(_First), _Stick.BindButton(6).CycleLayers(_Second), _Stick.BindButton(7).BackToPreviousLayer())));
		_Stick.PressButton(1);

		// Nothing was chosen before.
		Assert.Equal(1, Press(runtime, 7));
		Assert.Equal(2, Press(runtime, 5));
		Assert.Equal(3, Press(runtime, 6));
		Assert.Equal(2, Press(runtime, 7));
		Assert.Equal(3, Press(runtime, 7));
	}

	[Fact]
	public void Back_IsOnePress_AndALayerThatIsOnlyHeldIsNotTheOneBefore()
	{
		using var runtime = FakesRuntime.Build(Options([_First, _Second],
			Shown(_Stick.BindButton(5).CycleLayers(_First), _Stick.BindButton(6).UseLayer(_Second), _Stick.BindButton(7).BackToPreviousLayer())));
		_Stick.PressButton(1);
		Assert.Equal(2, Press(runtime, 5));
		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(3, Active);
		_Stick.ReleaseButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(2, Active);

		_Stick.PressButton(7);
		for (var frame = 0; frame < 5; frame++)
		{
			runtime.ProcessWithDefaultFrameTime();
			Assert.Equal(1, Active);
		}
	}

	[Fact]
	public void Back_IsAStepOfAMacroToo()
	{
		using var runtime = FakesRuntime.Build(Options([_First, _Second],
			Shown(_Stick.BindButton(5).CycleLayers(_First), _Stick.BindButton(7).ComplexRoute(new() { OnPress = [Macros.BackToPreviousLayer()] }))));
		_Stick.PressButton(1);
		Assert.Equal(2, Press(runtime, 5));
		Assert.Equal(1, Press(runtime, 7));
	}

	[Fact]
	public void TheLayerBefore_IsKnownAfterAnApply()
	{
		IConfigurableRoute[] routes = Shown(_Stick.BindButton(5).CycleLayers(_First), _Stick.BindButton(6).CycleLayers(_Second), _Stick.BindButton(7).BackToPreviousLayer());
		using var old = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(Options([_First, _Second], routes));
		_Stick.PressButton(1);
		PressIn(old, 5);
		PressIn(old, 6);
		using var next = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(Options([_First, _Second], routes));
		((IHandoverRuntime)next).TakeOverFrom((IHandoverRuntime)old);
		Step(next);
		Assert.Equal(3, Active);
		PressIn(next, 7);
		Assert.Equal(2, Active);

		void PressIn(IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> runtime, int button)
		{
			_Stick.PressButton(button);
			Step(runtime);
			_Stick.ReleaseButton(button);
			Step(runtime);
		}

		void Step(IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> runtime)
		{
			_Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(4));
			runtime.ProcessFrame();
		}
	}

	[Fact]
	public void ALayerThatTakesOverNothing_HasOnlyItsOwnRoutes_AndOneBelowItHasTheSame()
	{
		var alone = new Layer("alone") { TakesOverNothing = true };
		var child = new Layer("child", alone);
		using var runtime = FakesRuntime.Build(Options([alone, child],
			_Stick.BindButton(1).RouteTo(_Output.BindButton(1)),
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Stick.BindButton(2).RouteTo(_Output.BindButton(2)).In(alone),
			_Stick.BindButton(3).RouteTo(_Output.BindButton(3)).In(child),
			_Stick.BindButton(5).UseLayer(alone),
			_Stick.BindButton(6).UseLayer(child)));
		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Stick.PressButton(3);
		_Stick.SetAxisValue(Axis.X, 0.7);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal([1], Down());
		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), 6);

		_Stick.PressButton(5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal([2], Down());
		// Nobody moves it now, so it is where it rests and not where it was.
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 6);

		_Stick.ReleaseButton(5);
		_Stick.PressButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal([2, 3], Down());

		_Stick.ReleaseButton(6);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal([1], Down());
		Assert.Equal(0.7, _Output.GetAxisValue(Axis.X), 6);

		int[] Down() => [..Enumerable.Range(1, 3).Where(number => _Output.GetButtonState(number))];
	}

	[Fact]
	public void TheStartLayer_IsActiveFromTheFirstFrame_AndOneThatIsGoneIsNot()
	{
		using (var runtime = FakesRuntime.Build(Options([_First, _Second], Shown(_Stick.BindButton(5).CycleLayers(_First, _Second))) with { StartLayer = _Second }))
		{
			_Stick.PressButton(1);
			runtime.ProcessWithDefaultFrameTime();
			Assert.Equal(3, Active);
			_Stick.ReleaseButton(1);
			runtime.ProcessWithDefaultFrameTime();
		}

		// What was kept wins over the start, but only as long as the setup has it.
		Assert.Equal(2, StartWith(new("first")));
		Assert.Equal(3, StartWith(new("gone")));
		Assert.Equal(3, StartWith(new()));
	}

	private int StartWith(Kept last)
	{
		using var runtime = FakesRuntime.Build(Options([_First, _Second], Shown(_Stick.BindButton(5).CycleLayers(_First, _Second))) with { StartLayer = _Second, LastLayer = last });
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		var active = Active;
		_Stick.ReleaseButton(1);
		runtime.ProcessWithDefaultFrameTime();
		return active;
	}

	[Fact]
	public void TheLastLayer_IsKeptAtTheEnd_AndNotInAFrame()
	{
		var last = new Kept();
		using var runtime = FakesRuntime.Build(Options([_First, _Second], Shown(_Stick.BindButton(5).CycleLayers(_First))) with { LastLayer = last });
		_Stick.PressButton(1);
		Press(runtime, 5);
		Assert.Equal(0, last.Writes);

		using var stop = new CancellationTokenSource();
		stop.Cancel();
		runtime.Run(stop.Token);
		Assert.Equal(("first", 1), (last.Layer, last.Writes));
	}

	[Fact]
	public void TheFileOfTheLastLayer_IsReadAgain_AndADamagedPlaceDoesNoHarm()
	{
		var folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
		try
		{
			var path = Path.Combine(folder, "state", "profile.mode");
			var file = new LastLayerFile(path);
			Assert.Null(file.Read());
			file.Write("landing");
			Assert.Equal("landing", new LastLayerFile(path).Read());

			// It can't be read or written: a folder has its name.
			Assert.Null(new LastLayerFile(folder).Read());
			File.WriteAllText(path, new string('x', 5000));
			Assert.Null(new LastLayerFile(path).Read());
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}
}