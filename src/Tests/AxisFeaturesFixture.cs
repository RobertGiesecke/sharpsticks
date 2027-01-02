namespace SharpSticks.Tests;

/// <summary>A stick, a second one and an output with a made-up clock, for what moves axes over time.</summary>
public abstract class AxisFeaturesFixture : IDisposable
{
	protected FakeDeviceManager Fakes { get; } = new();
	protected FakeJoystickDevice Stick { get; private set; }
	protected FakeJoystickDevice Lever { get; private set; }
	protected FakeOutputDevice Output { get; }
	protected OutputAxisBinding OutX { get; }
	protected static Layer Mode { get; } = new("mode");

	protected AxisFeaturesFixture()
	{
		Stick = Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
		Lever = Fakes.AddInputDevice("Lever").AddAxis(Axis.Z).AddButtons(8).Build();
		Output = Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
		OutX = Output.BindAxis(Axis.X);
	}

	public void Dispose() => Fakes.Dispose();

	protected static TimeSpan Ms(double milliseconds) => FromTicks((long)(milliseconds * TicksPerMillisecond));

	protected RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> Options(params IConfigurableRoute[] routes) => new()
	{
		Name = "test", ConnectedDevices = Fakes.InputDevices, OutputDeviceFactory = Fakes.OutputDeviceFactory, HostInput = Fakes.HostInput, EnableLiveTuning = true,
		TimeSource = Fakes.TimeSource, Layers = [Mode], Routes = [..routes], DeviceOwnership = DeviceOwnership.Caller,
	};

	protected static Runtime<FakeJoystickDevice, FakeOutputDevice> Build(RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice> options) =>
		(Runtime<FakeJoystickDevice, FakeOutputDevice>)Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(options);

	protected Runtime<FakeJoystickDevice, FakeOutputDevice> Build(params IConfigurableRoute[] routes) => Build(Options(routes));

	protected double X => Output.GetAxisValue(Axis.X);

	/// <summary>Runs frames until this time has passed.</summary>
	/// <returns>Where the output axis X is then.</returns>
	protected double Run(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime, double ms, double step = 4.0)
	{
		for (var left = ms; left > 1e-6; left -= step)
		{
			Fakes.TimeSource.Advance(Ms(Math.Min(step, left)));
			runtime.ProcessFrame();
		}

		return X;
	}

	/// <summary>One frame without any time.</summary>
	protected double Frame(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime)
	{
		runtime.ProcessFrame();
		return X;
	}

	protected double Move(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime, double position)
	{
		Stick.SetAxisValue(Axis.X, position);
		return Frame(runtime);
	}

	/// <summary>Presses a button of the stick and lets it go, each in a frame without any time.</summary>
	protected double Press(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime, int button)
	{
		Stick.PressButton(button);
		runtime.ProcessFrame();
		Stick.ReleaseButton(button);
		return Frame(runtime);
	}

	/// <summary>The stick is plugged in again, which makes another object of it. Everything on it is as the device was made.</summary>
	/// <param name="runtime">What gets it.</param>
	/// <param name="position">Where the axis X is then.</param>
	/// <param name="button">One that is down.</param>
	protected void PlugInStick(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime, double position, int button = 0)
	{
		Stick = new(Stick.DeviceId, "Stick", [Axis.X, Axis.Y], 8);
		Stick.SetAxisValue(Axis.X, position);
		if (button > 0)
		{
			Stick.PressButton(button);
		}

		runtime.SetDevice(Stick.DeviceId, Stick);
	}

	protected void PlugInLever(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime, double position)
	{
		Lever = new(Lever.DeviceId, "Lever", [Axis.Z], 8);
		Lever.SetAxisValue(Axis.Z, position);
		runtime.SetDevice(Lever.DeviceId, Lever);
	}

	/// <summary>As an Apply in the editor, or as the start of another process.</summary>
	protected static void TakeOver(Runtime<FakeJoystickDevice, FakeOutputDevice> next, Runtime<FakeJoystickDevice, FakeOutputDevice> old, bool isOtherProcess = false)
	{
		if (isOtherProcess)
		{
			((IHandoverRuntime)next).TakeOver(((IHandoverRuntime)old).CaptureHandover());
		}
		else
		{
			((IHandoverRuntime)next).TakeOverFrom(old);
		}
	}

	protected bool IsIdle(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime) => runtime.ComputeWaitTimeoutMs() == Timeout.Infinite;
}
