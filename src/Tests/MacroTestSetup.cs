using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.Tests;

/// <summary>A stick, a virtual device, and a runtime with macros on a made-up clock. Sounds, speech and programs are only written down.</summary>
public abstract class MacroTestSetup : IDisposable
{
	private protected static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(4);
	private protected static readonly Layer Other = new("Other");
	private readonly List<IDisposable> _Runtimes = [];
	private protected readonly FakeDeviceManager Fakes = new();
	private protected readonly FakeJoystickDevice Stick;
	private protected readonly FakeOutputDevice Output;
	private protected readonly FakeInputSynthesizer Synthesizer = new();
	private protected FakeMacroHost Host = new();
	private protected readonly MacroStepsLog Log = new();
	private protected IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> Runtime = null!;
	private protected ImmutableArray<PausedAxisOutput> WhilePaused = [];
	private protected ImmutableArray<SmoothedAxisOutput> SmoothedOutputs = [];
	private protected ImmutableArray<StartAxisOutput> AtStart = [];

	protected MacroTestSetup()
	{
		Stick = Fakes.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Y).AddButtons(8).Build();
		Output = Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
	}

	public void Dispose()
	{
		foreach (var runtime in _Runtimes)
		{
			runtime.Dispose();
		}

		Fakes.Dispose();
	}

	private protected IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> Make(params ImmutableArray<IConfigurableRoute> routes) =>
		Make(static options => options, routes);

	private protected IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> Make(
		Func<RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>, RuntimeBuilder.BuildOptions<FakeJoystickDevice, FakeOutputDevice>> change,
		params ImmutableArray<IConfigurableRoute> routes)
	{
		var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(change(new()
		{
			Name = "test",
			ConnectedDevices = Fakes.InputDevices,
			OutputDeviceFactory = Fakes.OutputDeviceFactory,
			InputSynthesizer = Synthesizer,
			MacroHost = Host,
			TimeSource = Fakes.TimeSource,
			HostInput = Fakes.HostInput,
			DeviceOwnership = DeviceOwnership.Caller,
			Routes = routes,
			Layers = [Other],
			WhilePaused = WhilePaused,
			SmoothedOutputs = SmoothedOutputs,
			AtStart = AtStart,
		}));
		_Runtimes.Add(runtime);
		return runtime;
	}

	/// <summary>Builds it and runs one frame, in which nothing is pressed.</summary>
	private protected void Start(params ImmutableArray<IConfigurableRoute> routes)
	{
		Runtime = Make(routes);
		Runtime.ProcessFrame();
	}

	/// <summary>Another setup takes over, as after a change in the editor.</summary>
	private protected void ChangeTo(params ImmutableArray<IConfigurableRoute> routes)
	{
		var old = Runtime;
		Runtime = Make(routes);
		((IHandoverRuntime)Runtime).TakeOverFrom((IHandoverRuntime)old);
	}

	/// <summary>One frame, this much later.</summary>
	private protected void Pass(double ms)
	{
		Fakes.TimeSource.Advance(TimeSpan.FromMilliseconds(ms));
		Runtime.ProcessFrame();
	}

	/// <summary>In small frames, as the loop makes them.</summary>
	/// <returns>The steps that ran.</returns>
	private protected string Run(double ms)
	{
		for (var passed = 0.0; passed < ms; passed += Frame.TotalMilliseconds)
		{
			Pass(Frame.TotalMilliseconds);
		}

		return Log.Take();
	}

	/// <returns>The steps that ran at once.</returns>
	private protected string Press(int button = 1)
	{
		Stick.PressButton(button);
		Pass(0);
		return Log.Take();
	}

	/// <inheritdoc cref="Press"/>
	private protected string Release(int button = 1)
	{
		Stick.ReleaseButton(button);
		Pass(0);
		return Log.Take();
	}

	private protected string Tap(int button = 1) => (Press(button) + " " + Release(button)).Trim();

	private protected static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);
}