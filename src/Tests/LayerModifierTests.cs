namespace SharpSticks.Tests;

public sealed class LayerModifierTests : IDisposable
{
	private const double Precision = 1e-9;
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeOutputDevice _Output;

	public LayerModifierTests()
	{
		_Stick = _Fakes.AddInputDevice("Stick")
			.AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddAxis(Axis.Slider1)
			.AddButtons(6).Build();
		_Output = _Fakes.AddOutputDevice()
			.AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	[Fact]
	public void AbsoluteRelativeAxisModifier_ResumesRampWithoutIntegratingHiddenTime()
	{
		var mode = new Layer("mode");
		var options = new AbsoluteRelativeAxisOptions
		{
			IncreaseAxis = _Output.BindAxis(Axis.X),
			DecreaseAxis = _Output.BindAxis(Axis.X),
			InitialValue = 0.0,
			Minimum = 0.0,
			Maximum = 1.0,
			SourceInputMinimum = 0.0,
			SourceInputMaximum = 1.0,
			OutputRiseTime = TimeSpan.FromSeconds(4),
			OutputFallTime = TimeSpan.FromSeconds(4),
			IncreaseTimeToFull = TimeSpan.Zero,
			DecreaseTimeToFull = TimeSpan.Zero,
			Gain = 10.0,
		};
		using var runtime = Build(mode,
			_Stick.BindAxis(Axis.X).RouteAbsoluteRelative(options),
			_Stick.BindAxis(Axis.Y).RouteTo(_Output.BindAxis(Axis.X)).In(mode),
			_Stick.BindButton(6).UseLayer(mode));

		_Stick.SetAxisValue(Axis.X, 1.0);
		runtime.ProcessFrame(TimeSpan.FromSeconds(1));
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X), Precision);

		_Stick.SetAxisValue(Axis.Y, 0.8);
		_Stick.PressButton(6);
		runtime.ProcessFrame(TimeSpan.Zero);
		runtime.ProcessFrame(TimeSpan.FromSeconds(5));
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), Precision);

		_Stick.ReleaseButton(6);
		runtime.ProcessFrame(TimeSpan.Zero);
		Assert.Equal(0.25, _Output.GetAxisValue(Axis.X), Precision);
		runtime.ProcessFrame(TimeSpan.FromSeconds(1));
		Assert.Equal(0.5, _Output.GetAxisValue(Axis.X), Precision);
	}

	[Fact]
	public void SharedBlendedAxisCurve_HiddenRoutePausesWhileInheritedRouteKeepsDecaying()
	{
		var mode = new Layer("mode");
		var modifier = new BlendedAxisCurve
		{
			NormalCurve = new AxisCurve { Max = 1.0 },
			PrecisionCurve = new AxisCurve { Max = 0.5 },
			ModifierAxes = [_Stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned }],
			Stateful = true,
			OffsetDecayTime = TimeSpan.FromSeconds(1),
		};
		using var runtime = Build(mode,
			_Stick.BindAxis(Axis.X).RouteToSameAxisOnOutput(_Output, modifier: modifier),
			_Stick.BindAxis(Axis.Y).RouteToSameAxisOnOutput(_Output, modifier: modifier),
			_Stick.BindAxis(Axis.Z).RouteTo(_Output.BindAxis(Axis.X)).In(mode),
			_Stick.BindButton(6).UseLayer(mode));

		_Stick.SetAxisValue(Axis.X, 0.8);
		_Stick.SetAxisValue(Axis.Y, 0.8);
		runtime.ProcessFrame(TimeSpan.Zero);
		_Stick.SetAxisValue(Axis.Slider1, 1.0);
		runtime.ProcessFrame(TimeSpan.Zero);
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), Precision);
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.Y), Precision);

		_Stick.PressButton(6);
		runtime.ProcessFrame(TimeSpan.Zero);
		runtime.ProcessFrame(TimeSpan.FromSeconds(5));
		Assert.Equal(0.4 + 0.4 * Math.Exp(-5), _Output.GetAxisValue(Axis.Y), Precision);

		_Stick.ReleaseButton(6);
		runtime.ProcessFrame(TimeSpan.Zero);
		Assert.Equal(0.8, _Output.GetAxisValue(Axis.X), Precision);
		Assert.Equal(0.4 + 0.4 * Math.Exp(-5), _Output.GetAxisValue(Axis.Y), Precision);

		runtime.ProcessFrame(TimeSpan.FromSeconds(1));
		Assert.Equal(0.4 + 0.4 * Math.Exp(-1), _Output.GetAxisValue(Axis.X), Precision);
		Assert.Equal(0.4 + 0.4 * Math.Exp(-6), _Output.GetAxisValue(Axis.Y), Precision);
	}

	private IFakesOutputRuntimeContext Build(Layer mode, params IConfigurableRoute[] routes) =>
		FakesRuntime.Build(new()
		{
			Name = "layer-modifier",
			ConnectedDevices = _Fakes.InputDevices,
			OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			TimeSource = new FakeTimeSource(),
			Layers = [mode],
			Routes = [..routes],
		});
}