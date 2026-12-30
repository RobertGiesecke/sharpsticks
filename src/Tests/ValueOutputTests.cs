namespace SharpSticks.Tests;

/// <summary>Outputs with values of their own. The light here only writes down what it is told.</summary>
public sealed class ValueOutputTests : IDisposable
{
	internal enum Level { Off, Half, Full }

	internal readonly record struct Color(Level Red, Level Green);

	internal sealed record Light(string Name) : OutputTarget<Color>
	{
		/// <summary>Not part of what makes two of them equal.</summary>
		public required Log Log { get; init; }

		public override IOutputSink<Color> CreateRuntimeSink(IOutputSinkContext context)
		{
			Log.Add($"{Name} open");
			return Name == "broken" ? throw new IOException("Unlucky.") : new Sink(this);
		}

		private sealed class Sink(Light light) : IOutputSink<Color>, IDisposable
		{
			public void Set(Color value) => light.Log.Add($"{light.Name} {value.Red}/{value.Green}");
			public void Release() => light.Log.Add($"{light.Name} back");
			public void Dispose() => light.Log.Add($"{light.Name} close");
		}
	}

	internal sealed class Log
	{
		private readonly List<string> _Lines = [];

		// What was opened for a test is closed on another thread.
		public void Add(string line)
		{
			lock (_Lines)
			{
				_Lines.Add(line);
			}
		}

		public string[] Take()
		{
			lock (_Lines)
			{
				string[] lines = [.._Lines];
				_Lines.Clear();
				return lines;
			}
		}

		public override bool Equals(object? obj) => obj is Log;
		public override int GetHashCode() => 0;
	}

	private static readonly Color _Green = new(Level.Off, Level.Full);
	private static readonly Color _Amber = new(Level.Full, Level.Half);

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly Log _Log = new();
	private readonly List<IDisposable> _Running = [];

	public ValueOutputTests() => _Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(8).Build();

	public void Dispose()
	{
		foreach (var running in _Running)
		{
			running.Dispose();
		}

		_Fakes.Dispose();
	}

	private static ButtonBinding Button(int number) => new(0, number);

	private Light Lamp(string name = "lamp") => new(name) { Log = _Log };

	private Runtime<FakeJoystickDevice, FakeOutputDevice> Build(ImmutableArray<OutputRules> outputs, ImmutableArray<Layer> layers = default,
		ImmutableArray<IConfigurableRoute> routes = default, bool opens = true)
	{
		var runtime = (Runtime<FakeJoystickDevice, FakeOutputDevice>)Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "Test", ConnectedDevices = [_Stick], OutputDeviceFactory = new FakeOutputDeviceFactory(), DeviceOwnership = DeviceOwnership.Caller,
			Outputs = outputs, Layers = layers.IsDefault ? [] : layers, Routes = routes.IsDefault ? [] : routes, OpensExtensionOutputs = opens,
		});
		_Running.Add(runtime);
		return runtime;
	}

	private string[] Frame(Runtime<FakeJoystickDevice, FakeOutputDevice> runtime)
	{
		runtime.ProcessFrame();
		return _Log.Take();
	}

	/// <summary>Also in a setup without any route.</summary>
	[Fact]
	public void TheFirstRuleThatHolds_Counts()
	{
		var runtime = Build([Lamp().Show(new(Button(1), _Green), new(Button(2), _Amber))]);
		Assert.Equal(["lamp open"], _Log.Take());
		Assert.Empty(Frame(runtime));

		_Stick.PressButton(2);
		Assert.Equal(["lamp Full/Half"], Frame(runtime));
		Assert.Empty(Frame(runtime));
		_Stick.PressButton(1);
		Assert.Equal(["lamp Off/Full"], Frame(runtime));
		_Stick.ReleaseButton(1);
		Assert.Equal(["lamp Full/Half"], Frame(runtime));
		_Stick.ReleaseButton(2);
		Assert.Equal(["lamp back"], Frame(runtime));

		runtime.Dispose();
		Assert.Equal(["lamp close"], _Log.Take());
	}

	[Fact]
	public void TwoRulesWithOneValue_WriteItOnce()
	{
		var runtime = Build([Lamp().Show(new(Button(1), _Green), new(Button(2), _Green))]);
		_Stick.PressButton(2);
		Assert.Equal(["lamp open", "lamp Off/Full"], Frame(runtime));
		_Stick.PressButton(1);
		Assert.Empty(Frame(runtime));
	}

	/// <summary>A layer counts in the same frame in which it is chosen, and also while one that is based on it is active.</summary>
	[Fact]
	public void ALayer_HoldsWithThoseOnTopOfIt()
	{
		var flight = new Layer("flight");
		var landing = new Layer("landing", flight);
		var runtime = Build([Lamp().ShowWhile(landing, _Amber), Lamp("other").ShowWhile(flight, _Green)], [flight, landing],
			[Button(1).UseLayer(flight), Button(2).UseLayer(landing)]);
		_Log.Take();
		_Stick.PressButton(1);
		Assert.Equal(["other Off/Full"], Frame(runtime));
		_Stick.PressButton(2);
		Assert.Equal(["lamp Full/Half"], Frame(runtime));
		_Stick.ReleaseButton(1);
		_Stick.ReleaseButton(2);
		Assert.Equal(["lamp back", "other back"], Frame(runtime));
	}

	[Fact]
	public void APause_GivesItBack_AndGoesOnAfterwards()
	{
		var runtime = Build([Lamp().ShowWhile(Button(1), _Green)]);
		_Stick.PressButton(1);
		Frame(runtime);
		runtime.Pause();
		Assert.Equal(["lamp back"], _Log.Take());
		runtime.Resume();
		Assert.Equal(["lamp Off/Full"], _Log.Take());
	}

	/// <summary>One that both have isn't given back in between. What only the old one has goes back before the new one writes: it can be the same light.</summary>
	[Fact]
	public void AnApply_OnlyGivesBackWhatIsGone()
	{
		var old = Build([Lamp().ShowWhile(Button(1), _Green), Lamp("gone").ShowWhile(Button(1), _Green),
			Lamp("unlit").ShowWhile(Button(1), _Green)]);
		_Stick.PressButton(1);
		Frame(old);
		var next = Build([Lamp().ShowWhile(Button(1), _Amber), Lamp("new").ShowWhile(Button(1), _Green),
			Lamp("unlit").ShowWhile(Button(2), _Green)]);
		_Log.Take();

		next.TakeOverFrom(old);
		Assert.Equal(["gone back", "unlit back", "lamp Full/Half", "new Off/Full"], _Log.Take());
		old.Dispose();
		Assert.Equal(["lamp close", "gone close", "unlit close"], _Log.Take());
		next.Dispose();
		Assert.Equal(["lamp back", "lamp close", "new back", "new close", "unlit close"], _Log.Take());
	}

	/// <summary>The rules go on in the meantime, and only say something again when the test is over.</summary>
	[Fact]
	public void ATest_ShowsItsValue_WhateverTheRulesSay()
	{
		var runtime = Build([Lamp().Show(new(Button(1), _Green), new(Button(2), _Amber))]);
		_Stick.PressButton(1);
		Frame(runtime);

		Assert.True(runtime.TestOutput(Lamp().ShowWhile(Layer.Main, _Amber)));
		Assert.Empty(_Log.Take());
		Assert.Equal(["lamp Full/Half"], Frame(runtime));
		Assert.True(runtime.TestOutput(Lamp().ShowWhile(Layer.Main, _Amber)));
		_Stick.ReleaseButton(1);
		Assert.Empty(Frame(runtime));

		_Stick.PressButton(1);
		Assert.True(runtime.TestOutput(null));
		Assert.Equal(["lamp Off/Full"], Frame(runtime));

		runtime.TestOutput(Lamp().ShowWhile(Layer.Main, _Amber));
		Frame(runtime);
		_Stick.ReleaseButton(1);
		runtime.TestOutput(null);
		Assert.Equal(["lamp back"], Frame(runtime));
	}

	/// <summary>Also in a setup without any output: that is how one finds out which number is which light.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ATest_OpensWhatTheSetupDoesntHave_AndClosesIt(bool hasOutputs)
	{
		var runtime = Build(hasOutputs ? [Lamp().ShowWhile(Button(1), _Green)] : []);
		_Log.Take();

		runtime.TestOutput(Lamp("two").ShowWhile(Layer.Main, _Amber));
		Assert.Equal(["two open", "two Full/Half"], Frame(runtime));
		runtime.TestOutput(Lamp("two").ShowWhile(Layer.Main, _Green));
		Assert.Equal(["two Off/Full"], Frame(runtime));
		runtime.TestOutput(Lamp("three").ShowWhile(Layer.Main, _Green));
		Assert.Equal(["three open", "two back", "three Off/Full"], Frame(runtime).Where(static line => line != "two close"));

		runtime.TestOutput(null);
		List<string> closed = [..Frame(runtime)];
		Assert.Contains("three back", closed);
		for (var tries = 0; tries < 200 && !closed.Contains("three close"); tries++)
		{
			await Task.Delay(5, TestContext.Current.CancellationToken);
			closed.AddRange(_Log.Take());
		}

		Assert.Contains("three close", closed);
	}

	[Fact]
	public void ATestThatNoFrameHasSeen_IsClosedToo()
	{
		var runtime = Build([]);
		runtime.TestOutput(Lamp("two").ShowWhile(Layer.Main, _Amber));
		runtime.TestOutput(null);
		Assert.Equal(["two open", "two close"], Frame(runtime));
		Assert.Throws<IOException>(() => runtime.TestOutput(Lamp("broken").ShowWhile(Layer.Main, _Amber)));
		Assert.Equal(["broken open"], Frame(runtime));
	}

	[Fact]
	public void APause_AnApply_AndTheEnd_EndTheTest()
	{
		var runtime = Build([Lamp().ShowWhile(Button(1), _Green)]);
		_Log.Take();
		runtime.TestOutput(Lamp().ShowWhile(Layer.Main, _Amber));
		Frame(runtime);
		runtime.Pause();
		Assert.Equal(["lamp back"], _Log.Take());
		Assert.False(runtime.TestOutput(Lamp().ShowWhile(Layer.Main, _Amber)));
		runtime.Resume();
		Assert.Empty(_Log.Take());

		runtime.TestOutput(Lamp("two").ShowWhile(Layer.Main, _Amber));
		Frame(runtime);
		var next = Build([Lamp().ShowWhile(Button(1), _Green)]);
		_Log.Take();
		next.TakeOverFrom(runtime);
		Assert.Equal(["two back", "two close"], _Log.Take());
		Assert.False(runtime.TestOutput(Lamp().ShowWhile(Layer.Main, _Amber)));

		next.TestOutput(Lamp().ShowWhile(Layer.Main, _Amber));
		Frame(next);
		next.Dispose();
		Assert.Equal(["lamp back", "lamp close"], _Log.Take());
		Assert.False(next.TestOutput(Lamp().ShowWhile(Layer.Main, _Amber)));
	}

	[Fact]
	public void ARuntimeThatOnlyShowsValues_NeverOpensIt()
	{
		var runtime = Build([Lamp().ShowWhile(Button(1), _Green)], opens: false);
		_Stick.PressButton(1);
		Assert.Empty(Frame(runtime));
	}

	[Fact]
	public void TwoListsForOneOutput_AreRefused()
	{
		var exception = Assert.Throws<InvalidOperationException>(() =>
			Build([Lamp().ShowWhile(Button(1), _Green), Lamp().ShowWhile(Button(2), _Amber)]));
		Assert.Contains("two lists of rules", exception.Message);
		Assert.Empty(_Log.Take());
	}

	[Fact]
	public void WhatCantBeBuilt_ClosesWhatWasOpened()
	{
		Assert.Throws<IOException>(() => Build([Lamp().ShowWhile(Button(1), _Green), Lamp("broken").ShowWhile(Button(1), _Green)]));
		Assert.Equal(["lamp open", "broken open", "lamp close"], _Log.Take());
		Assert.Throws<InvalidOperationException>(() => Build([Lamp().ShowWhile(new Layer("nowhere"), _Green)]));
		Assert.Empty(_Log.Take());
	}

	/// <summary>The frame loop knows nothing about the type, and still nothing is made in a frame.</summary>
	[Fact]
	public void Changes_AllocateNothing()
	{
		var quiet = new Quiet();
		var runtime = Build([quiet.Show(new(Button(1), _Green), new(Button(2), _Amber))]);
		_Stick.PressButton(2);
		// The first ones may make something.
		Change(200);
		Assert.Equal(0, Change(200));

		long Change(int rounds)
		{
			var allocated = 0L;
			for (var round = 0; round < rounds; round++)
			{
				if (round % 2 == 0)
				{
					_Stick.PressButton(1);
				}
				else
				{
					_Stick.ReleaseButton(1);
				}

				var before = GC.GetAllocatedBytesForCurrentThread();
				runtime.ProcessFrame();
				allocated += GC.GetAllocatedBytesForCurrentThread() - before;
			}

			return allocated;
		}
	}

	private sealed record Quiet : OutputTarget<Color>, IOutputSink<Color>
	{
		public override IOutputSink<Color> CreateRuntimeSink(IOutputSinkContext context) => this;

		public void Set(Color value)
		{
		}

		public void Release()
		{
		}
	}
}
