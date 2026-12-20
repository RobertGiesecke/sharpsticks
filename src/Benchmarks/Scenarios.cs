namespace SharpSticks.Benchmarks;

/// <summary>A built runtime plus the inputs the harness advances each frame.</summary>
internal sealed class Scenario : IDisposable
{
	public static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(4);
	private static readonly long FrameTicks = (long)(FrameInterval.TotalSeconds * TimeSpan.TicksPerSecond);

	private readonly BenchStick[] _Sticks;
	private readonly BenchThrottle[] _Throttles;
	private readonly ImmutableArray<BenchOutputDevice> _Outputs;
	private readonly ManualTimeSource _Time;
	private readonly IOutputRuntimeContext<JoystickDevice, BenchOutputDevice> _Runtime;

	public string Name { get; }
	public string Description { get; }

	private Scenario(
		string name,
		string description,
		BenchStick[] sticks,
		BenchThrottle[] throttles,
		ImmutableArray<BenchOutputDevice> outputs,
		ManualTimeSource time,
		IOutputRuntimeContext<JoystickDevice, BenchOutputDevice> runtime)
	{
		Name = name;
		Description = description;
		_Sticks = sticks;
		_Throttles = throttles;
		_Outputs = outputs;
		_Time = time;
		_Runtime = runtime;
	}

	public void Step()
	{
		foreach (var stick in _Sticks) stick.Advance();
		foreach (var throttle in _Throttles) throttle.Advance();
		_Time.Now += FrameTicks;
		_Runtime.ProcessFrame();
	}

	/// <summary>Folds the outputs into one number so no work can be optimized away.</summary>
	public double Checksum()
	{
		var sum = 0.0;
		foreach (var output in _Outputs) sum += output.Checksum;
		return sum;
	}

	public void Dispose()
	{
		_Runtime.Dispose();
		foreach (var stick in _Sticks) stick.Dispose();
		foreach (var throttle in _Throttles) throttle.Dispose();
	}

	public static ImmutableArray<string> Names { get; } = ["comprehensive", "flight-typical", "large-layered"];

	public static Scenario Create(string name) => name switch
	{
		"comprehensive" => Comprehensive(),
		"flight-typical" => FlightTypical(),
		"large-layered" => LargeLayered(),
		_ => throw new ArgumentException($"Unknown scenario '{name}'. Known: {string.Join(", ", Names)}"),
	};

	private static BenchStick Stick(int id, int buttons) =>
		new(InputSequence.Generate(seed: 1000 + id, buttons))
		{
			DeviceId = id,
			Name = $"BenchStick{id}",
			InstanceName = $"BenchStick{id}",
			InstanceGuid = Guid.NewGuid(),
			ProductGuid = Guid.Empty,
			Capabilities = new(8, (uint)buttons, 0),
			PhysicalAxes = [Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz, Axis.Slider1, Axis.Slider2],
			DataAvailable = new ManualResetEvent(false),
		};

	private static BenchThrottle Throttle(int id, int buttons) =>
		new(InputSequence.Generate(seed: 2000 + id, buttons))
		{
			DeviceId = id,
			Name = $"BenchThrottle{id}",
			InstanceName = $"BenchThrottle{id}",
			InstanceGuid = Guid.NewGuid(),
			ProductGuid = Guid.Empty,
			Capabilities = new(8, (uint)buttons, 0),
			PhysicalAxes = [Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz, Axis.Slider1, Axis.Slider2],
			DataAvailable = new ManualResetEvent(false),
		};

	private static Scenario Build(
		string name,
		string description,
		BenchStick[] sticks,
		BenchThrottle[] throttles,
		int outputCount,
		Func<ImmutableArray<BenchOutputDevice>, ImmutableArray<IConfigurableRoute>> routes,
		ImmutableArray<Layer> layers = default)
	{
		var outputs = Enumerable.Range(1, outputCount)
			.Select(id => new BenchOutputDevice((uint)id))
			.ToImmutableArray();
		var time = new ManualTimeSource();
		var runtime = Runtime<JoystickDevice, BenchOutputDevice>.Build(new()
		{
			Name = name,
			TimeSource = time,
			OutputDeviceFactory = new BenchOutputDeviceFactory(outputs),
			ConnectedDevices = [..sticks, ..throttles],
			Routes = routes(outputs),
			Layers = layers.IsDefault ? [] : layers,
		});
		return new(name, description, sticks, throttles, outputs, time, runtime);
	}

	/// <summary>
	/// Every route and modifier kind once (mirrors AllocationTests' comprehensive runtime):
	/// curve, stateful blend, stateful when-pressed, merge, absolute-relative, button routes,
	/// hold + pulse zones, split-into-buttons and a press/release macro.
	/// </summary>
	private static Scenario Comprehensive()
	{
		var stick = Stick(1, 8);
		var throttle = Throttle(2, 4);
		return Build(
			"comprehensive",
			"every route + modifier kind once; 2 inputs, 2 outputs",
			[stick],
			[throttle],
			outputCount: 2,
			outputs =>
			{
				var output1 = outputs[0];
				var output2 = outputs[1];
				var blended = new BlendedAxisCurve
				{
					NormalCurve = new AxisCurve { Max = 1.0 },
					PrecisionCurve = new AxisCurve { Max = 0.5 },
					ModifierAxes = [stick.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned }],
					Stateful = true,
				};
				var whenPressed = new WhenButtonPressedAxisModifier
				{
					Buttons = [stick.BindButton(1)],
					WhenPressed = new AxisCurve { Max = 0.5 },
					WhenNotPressed = new AxisCurve { Max = 1.0 },
					Stateful = WhenButtonPressedStateful.WhenPressed,
				};
				var absoluteRelative = new AbsoluteRelativeAxisOptions
				{
					IncreaseAxis = output1.BindAxis(Axis.Slider1),
					DecreaseAxis = output1.BindAxis(Axis.Slider2),
					Minimum = 0.0,
					Maximum = 1.0,
					InitialValue = 0.5,
				};
				return
				[
					stick.BindAxis(Axis.X).RouteToSameAxisOnOutput(
						output1, modifier: new AxisCurve { Max = 0.8, Exponent = 0.5 }),
					stick.BindAxis(Axis.Y).RouteToSameAxisOnOutput(output1, modifier: whenPressed),
					stick.BindAxis(Axis.Z).RouteToSameAxisOnOutput(output1, modifier: blended),
					stick.BindAxis(Axis.X).MergeWith(
						throttle.BindAxis(Axis.X),
						new() { OutputBinding = output1.BindAxis(Axis.Rx), Mode = MergeMode.Average }),
					throttle.BindAxis(Axis.Y).RouteAbsoluteRelative(absoluteRelative),
					stick.BindButton(1).RouteTo(output1.BindButton(1)),
					stick.BindButton(2).RouteTo(output1.BindButton(2)),
					throttle.BindButton(1).RouteTo(output1.BindButton(3)),
					stick.BindAxis(Axis.X).RouteWhenInRange(0.3, 0.6, output2.BindButton(1)),
					stick.BindAxis(Axis.Y).RouteWhenInRange(0.3, 0.6, output2.BindButton(2),
						new() { Mode = AxisZoneTriggerMode.Pulse, PulseDuration = TimeSpan.FromMilliseconds(50) }),
					throttle.BindAxis(Axis.X).SplitIntoButtons(
					[
						output2.BindButton(3), output2.BindButton(4),
						output2.BindButton(5), output2.BindButton(6),
					]),
					stick.BindButton(3).ComplexRoute(new()
					{
						OnPress = [output2.BindButton(7).Press()],
						OnRelease = [output2.BindButton(7).Release()],
					}),
				];
			});
	}

	/// <summary>A common HOTAS profile: 8 curved axes and 48 buttons into one vJoy.</summary>
	private static Scenario FlightTypical()
	{
		var stick = Stick(1, 32);
		var throttle = Throttle(2, 16);
		return Build(
			"flight-typical",
			"stick + throttle -> 1 output; 8 curved axes, 48 buttons",
			[stick],
			[throttle],
			outputCount: 1,
			outputs =>
			{
				var output = outputs[0];
				var routes = ImmutableArray.CreateBuilder<IConfigurableRoute>();
				routes.Add(stick.BindAxis(Axis.X).RouteTo(output.BindAxis(Axis.X), modifier: new AxisCurve { Max = 1.0, Exponent = 1.8 }));
				routes.Add(stick.BindAxis(Axis.Y).RouteTo(output.BindAxis(Axis.Y), modifier: new AxisCurve { Max = 1.0, Exponent = 1.8 }));
				routes.Add(stick.BindAxis(Axis.Rz).RouteTo(output.BindAxis(Axis.Rz), modifier: new AxisCurve { Max = 0.8, Exponent = 1.5 }));
				routes.Add(stick.BindAxis(Axis.Slider1).RouteTo(output.BindAxis(Axis.Slider1)));
				routes.Add((throttle.BindAxis(Axis.X) with { Mode = AxisMode.Unsigned }).RouteTo(output.BindAxis(Axis.Z)));
				routes.Add((throttle.BindAxis(Axis.Y) with { Deadzone = 0.05 }).RouteTo(output.BindAxis(Axis.Rx), modifier: new AxisCurve { Max = 1.0, Exponent = 1.3 }));
				routes.Add((throttle.BindAxis(Axis.Z) with { Deadzone = 0.05 }).RouteTo(output.BindAxis(Axis.Ry), modifier: new AxisCurve { Max = 1.0, Exponent = 1.3 }));
				routes.Add((throttle.BindAxis(Axis.Slider1) with { Mode = AxisMode.Unsigned, Invert = true }).RouteTo(output.BindAxis(Axis.Slider2)));
				for (var button = 1; button <= 32; button++)
					routes.Add(stick.BindButton(button).RouteTo(output.BindButton(button)));
				for (var button = 1; button <= 16; button++)
					routes.Add(throttle.BindButton(button).RouteTo(output.BindButton(32 + button)));
				return routes.ToImmutable();
			});
	}

	/// <summary>
	/// Scale test: 4 devices, 16 curved axes, 128 buttons, and a held layer that overrides
	/// 16 buttons and 4 axes, so per-route overhead and layer selection dominate.
	/// </summary>
	private static Scenario LargeLayered()
	{
		BenchStick[] sticks = [Stick(1, 32), Stick(2, 32)];
		BenchThrottle[] throttles = [Throttle(3, 32), Throttle(4, 32)];
		var alternate = new Layer("alternate");
		return Build(
			"large-layered",
			"4 inputs -> 2 outputs; 16 curved axes, 128 buttons, held layer overriding 16 buttons + 4 axes",
			sticks,
			throttles,
			outputCount: 2,
			outputs =>
			{
				JoystickDevice[] inputs = [..sticks, ..throttles];
				var routes = ImmutableArray.CreateBuilder<IConfigurableRoute>();
				Axis[] axes = [Axis.X, Axis.Y, Axis.Z, Axis.Rz];
				for (var device = 0; device < inputs.Length; device++)
				{
					var output = outputs[device / 2];
					for (var a = 0; a < axes.Length; a++)
					{
						var outputAxis = (Axis)((device % 2) * 4 + a);
						routes.Add(inputs[device].BindAxis(axes[a]).RouteTo(
							output.BindAxis(outputAxis),
							modifier: new AxisCurve { Max = 1.0, Exponent = 1.0 + 0.3 * (a + 1) }));
					}

					for (var button = 1; button <= 32; button++)
					{
						routes.Add(inputs[device].BindButton(button)
							.RouteTo(output.BindButton((device % 2) * 32 + button)));
					}
				}

				// The alternate layer re-targets the first 8 buttons of the two sticks and
				// re-curves their X/Y axes; stick 1's last button holds it.
				for (var device = 0; device < 2; device++)
				{
					for (var button = 1; button <= 8; button++)
					{
						routes.Add(inputs[device].BindButton(button)
							.RouteTo(outputs[1].BindButton(64 + device * 8 + button))
							.In(alternate));
					}

					routes.Add(inputs[device].BindAxis(Axis.X)
						.RouteTo(outputs[0].BindAxis((Axis)(device * 4)), modifier: new AxisCurve { Max = 0.5, Exponent = 2.2 })
						.In(alternate));
					routes.Add(inputs[device].BindAxis(Axis.Y)
						.RouteTo(outputs[0].BindAxis((Axis)(device * 4 + 1)), modifier: new AxisCurve { Max = 0.5, Exponent = 2.2 })
						.In(alternate));
				}

				routes.Add(sticks[0].BindButton(32).UseLayer(alternate));
				return routes.ToImmutable();
			},
			layers: [alternate]);
	}
}
