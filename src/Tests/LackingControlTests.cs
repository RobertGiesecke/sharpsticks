using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What is read from a connected device that doesn't have it, such as after another device was assigned: it counts as let go.</summary>
public sealed class LackingControlTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeOutputDevice _Output;

	public LackingControlTests()
	{
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	/// <summary>Has X, two buttons and one hat.</summary>
	/// <param name="id">Of the device.</param>
	/// <param name="z">Where the system says that an axis is which the device doesn't have: Windows at -1, Linux at 0.</param>
	private FakeJoystickDevice Stick(int id = 1, double z = -1)
	{
		var stick = _Fakes.AddInputDevice("Stick", id).AddAxis(Axis.X).AddButtons(2).AddHats(1).ReadingTravel().Build();
		foreach (var axis in (Axis[])[Axis.Z, Axis.Slider1])
		{
			stick.SetAxisValue(axis, z);
		}

		return stick;
	}

	private IFakesOutputRuntimeContext Build(LostDevices lost, params IConfigurableRoute[] routes) => _Fakes.BuildRuntime(new()
	{
		Name = "test", ConnectedDevices = _Fakes.InputDevices, LostDevices = lost, Routes = [..routes],
	});

	/// <summary>Read as a position, it held the output at full deflection on Windows.</summary>
	[Theory]
	[InlineData(-1.0)]
	[InlineData(0.0)]
	public void AnAxisThatTheDeviceLacks_IsAtRest(double reads)
	{
		var stick = Stick(z: reads);
		using var runtime = Build(LostDevices.Neutral,
			stick.BindAxis(Axis.Z).RouteTo(_Output.BindAxis(Axis.X)),
			(stick.BindAxis(Axis.Z) with { Invert = true }).RouteTo(_Output.BindAxis(Axis.Y)));

		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal((0.0, 0.0), (_Output.GetAxisValue(Axis.X), _Output.GetAxisValue(Axis.Y)));
	}

	[Theory]
	[InlineData(-1.0)]
	[InlineData(0.0)]
	public void ItRestsWhereTheProfileSays_AndASliderAtItsStart(double reads)
	{
		var stick = Stick(z: reads);
		using var runtime = Build(LostDevices.Neutral,
			stick.BindAxis(Axis.Z).FallbackTo(AxisDefault.Max).RouteTo(_Output.BindAxis(Axis.X)),
			stick.BindAxis(Axis.Slider1).RouteTo(_Output.BindAxis(Axis.Y)));

		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal((1.0, -1.0), (_Output.GetAxisValue(Axis.X), _Output.GetAxisValue(Axis.Y)));
	}

	/// <summary>Nobody has let them go, so nothing that is made from them is on, inverted or not.</summary>
	[Fact]
	public void StatesOfWhatTheDeviceLacks_AreOff()
	{
		var stick = Stick();
		var hat = stick.BindHat(2, HatDirection.Up);
		using var runtime = Build(LostDevices.Neutral,
			stick.BindButton(18).RouteTo(_Output.BindButton(1)),
			stick.BindButton(18).Inverted().RouteTo(_Output.BindButton(2)),
			hat.Inverted().RouteTo(_Output.BindButton(3)),
			stick.BindAxis(Axis.Z).InZone(-0.5, 0.5).RouteTo(_Output.BindButton(4)),
			stick.BindAxis(Axis.Z).InZone(0.5, 1).Inverted().RouteTo(_Output.BindButton(5)),
			// What it has goes on.
			stick.BindButton(2).Inverted().RouteTo(_Output.BindButton(6)),
			stick.BindAxis(Axis.X).InZone(-0.5, 0.5).RouteTo(_Output.BindButton(7)),
			stick.BindHat(1, HatDirection.Up).Inverted().RouteTo(_Output.BindButton(8)));

		runtime.ProcessWithDefaultFrameTime();
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal([false, false, false, false, false, true, true, true], Enumerable.Range(1, 8).Select(_Output.GetButtonState));
	}

	/// <summary>Found out when the device is set, so another one with the same name can have other controls.</summary>
	[Fact]
	public void ADeviceThatComesBackWithOtherControls_IsAskedAgain()
	{
		var stick = _Fakes.AddInputDevice("Stick", 1).AddAxis(Axis.X).AddAxis(Axis.Z).AddButtons(8).ReadingTravel().Build();
		using var runtime = Build(LostDevices.Neutral,
			stick.BindAxis(Axis.Z).RouteTo(_Output.BindAxis(Axis.X)),
			stick.BindButton(8).Inverted().RouteTo(_Output.BindButton(1)));
		stick.SetAxisValue(Axis.Z, 0.7);
		Assert.Equal((0.7, true), Step());

		runtime.SetDevice(1, Stick(id: 40));
		Assert.Equal((0.0, false), Step());
		Assert.Equal((0.0, false), Step());

		var full = _Fakes.AddInputDevice("Stick", 41).AddAxis(Axis.X).AddAxis(Axis.Z).AddButtons(8).ReadingTravel().Build();
		full.SetAxisValue(Axis.Z, -0.3);
		runtime.SetDevice(1, full);
		Assert.Equal(-0.3, Step().Axis);
		// As after a loss: the state comes on again once the button has been pressed.
		full.PressButton(8);
		Step();
		full.ReleaseButton(8);
		Assert.Equal((-0.3, true), Step());

		(double Axis, bool Inverted) Step()
		{
			runtime.ProcessWithDefaultFrameTime();
			return (Math.Round(_Output.GetAxisValue(Axis.X), 3), _Output.GetButtonState(1));
		}
	}

	[Fact]
	public void WithLostDevicesUnavailable_ItIsUnavailableToo()
	{
		var stick = _Fakes.AddInputDevice("Stick", 1).AddAxis(Axis.Z).AddButtons(8).ReadingTravel().Build();
		using var runtime = Build(LostDevices.Unavailable,
			stick.BindAxis(Axis.Z).RouteTo(_Output.BindAxis(Axis.X)),
			stick.BindButton(8).Inverted().RouteTo(_Output.BindButton(1)));
		stick.SetAxisValue(Axis.Z, 0.7);
		runtime.ProcessWithDefaultFrameTime();

		runtime.SetDevice(1, Stick(id: 40));
		runtime.ProcessWithDefaultFrameTime();

		Assert.Equal((0.7, false), (Math.Round(_Output.GetAxisValue(Axis.X), 3), _Output.GetButtonState(1)));
	}

	/// <summary>The live values say the same as the outputs: at rest, and nothing that was read.</summary>
	[Fact]
	public void TheLiveValues_AreThoseOfAnAxisAtRest()
	{
		// The first of its controls is the one that goes.
		var stick = _Fakes.AddInputDevice("Stick", 1).AddAxis(Axis.Z).AddAxis(Axis.X).AddButtons(2).ReadingTravel().Build();
		using var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory,
			TimeSource = _Fakes.TimeSource, HostInput = _Fakes.HostInput,
			Routes = [stick.BindAxis(Axis.X).RouteTo(_Output.BindAxis(Axis.X)), stick.BindAxis(Axis.Z).RouteTo(_Output.BindAxis(Axis.Y))],
		});
		var trace = ((ITraceableRuntime)runtime).EnableTrace();
		var frame = trace.CreateFrame();
		trace.Watch([0, 1], controls: true);
		var controls = new TelemetryControls(((ITraceableRuntime)runtime).Controls, ImmutableDictionary<int, string>.Empty.Add(1, "stick"), [], [], []);
		stick.SetAxisValue(Axis.Z, 0.7);
		Read();
		Assert.NotNull(frame.Samples[1].Raw);
		Assert.True(ControlOf(Axis.Z).IsAvailable);
		Message();

		runtime.SetDevice(1, Stick(id: 40));
		Read();

		Assert.Equal((true, null, 0.0, 0.0), (frame.Samples[1].Available, frame.Samples[1].Raw, frame.Samples[1].Normalized, frame.Samples[1].Output));
		Assert.False(ControlOf(Axis.Z).IsAvailable);
		Assert.NotNull(frame.Samples[0].Raw);
		Assert.True(ControlOf(Axis.X).IsAvailable);
		// The page is told once that the axis has no position anymore, and the device is still there.
		Assert.Contains("""{"device":"stick","available":true,"axes":[{"axis":"z","raw":null}]""", Message());
		controls.Restart();
		Assert.DoesNotContain("\"z\"", Message());

		void Read()
		{
			_Fakes.TimeSource.Advance(DefaultFrameTime);
			runtime.ProcessFrame();
			Assert.True(trace.TryRead(frame));
		}

		string Message()
		{
			controls.Read(frame);
			var buffer = new System.Buffers.ArrayBufferWriter<byte>();
			using (var json = new Utf8JsonWriter(buffer))
			{
				json.WriteStartObject();
				controls.Write(json);
				json.WriteEndObject();
			}

			return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
		}

		ControlSample ControlOf(Axis axis) => frame.Controls[((ITraceableRuntime)runtime).Controls.IndexOf(new(RuntimeControlKind.Axis, 1, (int)axis))];
	}

	[Fact]
	public void AFrameAllocatesNothing()
	{
		var stick = Stick();
		using var runtime = Build(LostDevices.Neutral,
			stick.BindAxis(Axis.Z).RouteTo(_Output.BindAxis(Axis.X)),
			stick.BindButton(18).Inverted().RouteTo(_Output.BindButton(1)),
			stick.BindHat(3, HatDirection.Up).RouteTo(_Output.BindButton(2)));
		for (var warmUp = 0; warmUp < 200; warmUp++)
		{
			runtime.ProcessWithDefaultFrameTime();
		}

		var before = AllocatedBytes.Start();
		for (var index = 0; index < 1000; index++)
		{
			runtime.ProcessWithDefaultFrameTime();
		}

		Assert.Equal(0, AllocatedBytes.Since(before));
	}
}
