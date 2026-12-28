namespace SharpSticks.Tests;

/// <summary>Layers that switch off single inherited routes, or everything one input does.</summary>
public sealed class LayerBlockTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public LayerBlockTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private IFakesOutputRuntimeContext Build(Layer[] layers, params IConfigurableRoute[] routes) => _Fakes.BuildRuntime(new()
	{
		Name = "test",
		ConnectedDevices = _Fakes.InputDevices,
		Layers = [..layers],
		Routes = [..routes],
	});

	private ButtonToTargetRoute Button(int input, int output) => _Stick.BindButton(input).RouteTo(_Output.BindButton(output));

	private string Pressed() => string.Concat(Enumerable.Range(1, 8).Where(_Output.GetButtonState));

	public static TheoryData<string, double> Outputs => new()
	{
		{ "keep", 0.5 },
		{ "center", 0.0 },
		{ "min", -1.0 },
		{ "max", 1.0 },
		{ "-0.25", -0.25 },
	};

	private static BlockedAxisOutput Parse(string output) => output switch
	{
		"keep" => BlockedAxisOutput.Keep,
		"center" => default,
		"min" => BlockedAxisOutput.Min,
		"max" => BlockedAxisOutput.Max,
		_ => BlockedAxisOutput.At(-0.25),
	};

	[Theory]
	[MemberData(nameof(Outputs))]
	public void BlockedRoute_LeavesItsAxisWhereTheBlockSays(string output, double expected)
	{
		var roll = _Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X));
		CheckAxis(roll, LayerBlock.Of(roll, Parse(output)), expected);
	}

	[Theory]
	[MemberData(nameof(Outputs))]
	public void BlockedInput_LeavesItsAxisWhereTheBlockSays(string output, double expected) =>
		// Its settings don't matter: it is the same input.
		CheckAxis(
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			LayerBlock.Input(_Stick.BindAxis(Axis.X) with { Invert = true }, Parse(output)),
			expected);

	private void CheckAxis(IConfigurableRoute roll, LayerBlock block, double expected)
	{
		var mode = new Layer("mode") { Blocks = [block] };
		var plain = new Layer("plain") { HideSameTarget = true };
		using var runtime = Build([mode, plain],
			roll,
			_Stick.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.Y)),
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.Z)).In(plain),
			_Stick.BindButton(7).UseLayer(mode),
			_Stick.BindButton(8).UseLayer(plain));

		_Stick.SetAxisValue(Axis.X, 0.5);
		_Stick.SetAxisValue(Axis.Y, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X), 3);

		_Stick.PressButton(7);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(expected, _Output.GetAxisValue(Axis.X), 3);

		_Stick.SetAxisValue(Axis.X, 0.75);
		_Stick.SetAxisValue(Axis.Y, 0.75);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(expected, _Output.GetAxisValue(Axis.X), 3);
		Assert.Equal(0.75, _Output.GetAxisValue(Axis.Y), 3);

		// A layer without a route or a block for the axis centers it, whatever the last one did.
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.0, _Output.GetAxisValue(Axis.X), 3);

		_Stick.ReleaseButton(7);
		_Stick.ReleaseButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.75, _Output.GetAxisValue(Axis.X), 3);
	}

	[Fact]
	public void AnotherRouteToTheAxis_WinsOverTheBlock()
	{
		var roll = _Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X));
		var mode = new Layer("mode") { Blocks = [LayerBlock.Of(roll, BlockedAxisOutput.Max)] };
		using var runtime = Build([mode],
			roll,
			_Stick.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.X)).In(mode),
			_Stick.BindButton(8).UseLayer(mode));

		_Stick.SetAxisValue(Axis.Y, 0.25);
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X), 3);
	}

	[Fact]
	public void BlockedButton_IsReleasedWhileHeld_AndItsSiblingsGoOn()
	{
		var fire = Button(1, 1);
		var mode = new Layer("mode") { Blocks = [LayerBlock.Of(fire)] };
		using var runtime = Build([mode],
			fire,
			Button(1, 2),
			Button(2, 1),
			_Stick.BindButton(8).UseLayer(mode));

		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("12", Pressed());
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("2", Pressed());
		_Stick.PressButton(2);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("12", Pressed());
	}

	[Fact]
	public void BlockedInput_HidesAllInheritedRoutes_ButNotTheLayersOwn()
	{
		var mode = new Layer("mode") { Blocks = [LayerBlock.Input(_Stick.BindButton(1))] };
		using var runtime = Build([mode],
			Button(1, 1),
			Button(1, 2),
			Button(2, 3),
			Button(1, 4).In(mode).Replacing(),
			_Stick.BindButton(8).UseLayer(mode));

		_Stick.PressButton(1);
		_Stick.PressButton(2);
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("34", Pressed());
	}

	[Fact]
	public void Block_StaysInForceInChildLayers_UntilOneHasItsOwnRoute()
	{
		var fire = Button(1, 1);
		var parent = new Layer("parent") { Blocks = [LayerBlock.Of(fire)] };
		var child = new Layer("child", parent);
		var again = new Layer("again", parent);
		using var runtime = Build([parent, child, again],
			fire,
			Button(1, 1).In(again),
			_Stick.BindButton(7).UseLayer(child),
			_Stick.BindButton(8).UseLayer(again));

		_Stick.PressButton(1);
		_Stick.PressButton(7);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("", Pressed());
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("1", Pressed());
	}

	[Fact]
	public void TheNearestBlock_DecidesAboutTheAxis_AndARouteBlockBeatsAnInputBlock()
	{
		var roll = _Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X));
		var parent = new Layer("parent")
		{
			Blocks = [LayerBlock.Of(roll, BlockedAxisOutput.Min), LayerBlock.Input(_Stick.BindAxis(Axis.X), BlockedAxisOutput.At(0.5))],
		};
		var child = new Layer("child", parent) { Blocks = [LayerBlock.Input(_Stick.BindAxis(Axis.X), BlockedAxisOutput.Max)] };
		using var runtime = Build([parent, child],
			roll,
			_Stick.BindButton(7).UseLayer(parent),
			_Stick.BindButton(8).UseLayer(child));

		_Stick.PressButton(7);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(-1.0, _Output.GetAxisValue(Axis.X), 3);
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(1.0, _Output.GetAxisValue(Axis.X), 3);
		_Stick.ReleaseButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(-1.0, _Output.GetAxisValue(Axis.X), 3);
	}

	[Fact]
	public void BlockedInput_DoesNotMoveAnAxisThatTheInputDidNotDrive()
	{
		// The parent already gave the output to another input.
		var parent = new Layer("parent") { HideSameTarget = true };
		var child = new Layer("child", parent) { Blocks = [LayerBlock.Input(_Stick.BindAxis(Axis.X), BlockedAxisOutput.Max)] };
		using var runtime = Build([parent, child],
			_Stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)),
			_Stick.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.X)).In(parent),
			_Stick.BindButton(8).UseLayer(child));

		_Stick.SetAxisValue(Axis.Y, 0.25);
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X), 3);
	}

	[Theory]
	[InlineData(false, 1.0, 0.0)]
	[InlineData(true, 0.5, null)]
	public void BlockedFineAxis_SetsTheCoarseOutput_AndCentersTheFineOne(bool keep, double coarse, double? fine)
	{
		var pitch = new FineAxisRoute
		{
			Binding = _Stick.BindAxis(Axis.Y),
			Options = new() { CoarseAxis = _Output.BindAxis(Axis.Y), FineAxis = _Output.BindAxis(Axis.Z), FineAxisScale = 0.05 },
		};
		var mode = new Layer("mode") { Blocks = [LayerBlock.Of(pitch, keep ? BlockedAxisOutput.Keep : BlockedAxisOutput.Max)] };
		using var runtime = Build([mode], pitch, _Stick.BindButton(8).UseLayer(mode));

		_Stick.SetAxisValue(Axis.Y, 0.5);
		runtime.ProcessWithDefaultFrameTime();
		var (coarseBefore, fineBefore) = (_Output.GetAxisValue(Axis.Y), _Output.GetAxisValue(Axis.Z));

		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.SetAxisValue(Axis.Y, -0.5);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal(keep ? coarseBefore : coarse, _Output.GetAxisValue(Axis.Y), 3);
		Assert.Equal(fine ?? fineBefore, _Output.GetAxisValue(Axis.Z), 3);
	}

	[Fact]
	public void BlockedMacro_DoesNotStart()
	{
		var macro = new ButtonMacroRoute { Binding = _Stick.BindButton(1), OnPress = [Macros.ActivateLayer("other")] };
		var mode = new Layer("mode") { Blocks = [LayerBlock.Of(macro)] };
		using var runtime = Build([mode, new("other")],
			macro,
			Button(2, 2).In("other"),
			_Stick.BindButton(8).UseLayer(mode));

		_Stick.PressButton(2);
		_Stick.PressButton(8);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.PressButton(1);
		runtime.ProcessWithDefaultFrameTime();
		_Stick.ReleaseButton(8);
		_Stick.ReleaseButton(1);
		runtime.ProcessWithDefaultFrameTime();
		Assert.Equal("", Pressed());
	}

	[Fact]
	public void BlockingARouteThatIsNotInherited_Fails() =>
		Assert.Throws<InvalidOperationException>(() => Build([new("mode") { Blocks = [LayerBlock.Of("missing")] }], Button(1, 1)));

	[Fact]
	public void BlockedAxisOutput_StaysWithinTheAxis()
	{
		Assert.Throws<ArgumentOutOfRangeException>(static () => BlockedAxisOutput.At(1.1));
		Assert.Throws<ArgumentOutOfRangeException>(static () => BlockedAxisOutput.At(double.NaN));
	}
}
