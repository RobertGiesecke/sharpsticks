using System.Collections.Concurrent;
using System.IO.Pipes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>
/// The tray app's supervisor with the profile's end of it, over real pipes: only the process is missing, and
/// the devices are fakes. Covers running profiles, profiles that are only watched, and what both send.
/// </summary>
public abstract class ProfileWatchTestBase : IAsyncDisposable
{
	private const string Layers = """{ "id": "landing", "name": "Landing" }, { "id": "cruise", "name": "Cruise" }""";

	private const string LayerControls =
		"""
		{ "kind": "hold", "id": "hold", "layer": "landing", "source": { "kind": "button", "device": "stick", "button": 7 } },
		{ "kind": "cycle", "id": "cycle", "layers": ["cruise", "main"], "source": { "kind": "button", "device": "stick", "button": 8 } }
		""";

	private protected static readonly System.TimeSpan _Patience = Patience.Limit;

	private protected static readonly string _Routes = string.Join(",",
		AxisRoute(),
		ButtonRoute,
		"""
		{ "kind": "button", "id": "fireToo", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 2 },
		  "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }
		""",
		"""
		{ "kind": "button", "id": "toKey", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 3 },
		  "target": { "kind": "key", "key": "A" } }
		""",
		"""
		{ "kind": "button", "id": "fromKey", "layer": "main", "source": { "kind": "key", "key": "LeftShift" },
		  "target": { "kind": "outputButton", "output": "vjoy", "button": 4 } }
		""",
		"""
		{ "kind": "button", "id": "toMouse", "layer": "main", "source": { "kind": "mouseButton", "button": "right" },
		  "target": { "kind": "mouseButton", "button": "left" } }
		""",
		"""
		{ "kind": "macro", "id": "macro", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 5 },
		  "onPress": [ { "kind": "pressKey", "key": "B" } ], "onRelease": [ { "kind": "releaseKey", "key": "B" } ] }
		""",
		AxisRoute("pitch", source: "y", target: "y", extra:
			"""
			, "modifier": { "kind": "whenPressed", "buttons": [ { "kind": "button", "device": "stick", "button": 6 } ], "pressed": { "kind": "curve", "max": 0.5 } }
			"""),
		"""
		{ "kind": "axisToMouse", "id": "aim", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "z" }, "direction": "x" }
		""");

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly BlockingCollection<Child> _Started = [];
	private protected readonly ConcurrentQueue<Child> _All = [];
	private protected readonly ConcurrentQueue<string> _Failures = [];
	private protected readonly ProfileStore _Store;
	private protected readonly TelemetryHub _Hub;
	private protected readonly ProfileSupervisor _Supervisor;
	private protected readonly List<string> _Order = [];

	/// <param name="hosts">Knows the programs of profiles with custom code.</param>
	private protected ProfileWatchTestBase(IProfileHosts? hosts = null)
	{
		Save("test", _Routes);
		_Supervisor = new(Launch, null, hosts) { CanLendOutputs = true, WatchLinger = 300.Milliseconds, WatchPausedAfter = 50.Milliseconds };
		_Store = new(new ProfileCatalog(_Folder), () => _Supervisor!.Current);
		_Hub = new(_Store.Revision);
		_Supervisor.ReportTo(_Hub, _Store.FindWatched);
		_Supervisor.Failed += (_, message) => _Failures.Enqueue(message);
		_Supervisor.ApplyFailed += (_, message) => _Failures.Enqueue(message);
	}

	public async ValueTask DisposeAsync()
	{
		await _Supervisor.DisposeAsync();
		var isLeft = _All.Any(static child => !child.HasEnded);
		foreach (var fakes in _All.SelectMany(static child => child.AllFakes))
		{
			fakes.Dispose();
		}

		Directory.Delete(_Folder, recursive: true);
		Assert.False(isLeft, "A process was left running.");
	}

	/// <param name="root">What the profile has besides.</param>
	private protected void Save(string id, string routes, string root = "")
	{
		const string Throttle =
			"""
			"devices": {
			    "throttle": { "name": "Throttle", "identities": {
			        "windows": { "productName": "Throttle", "productGuid": "00000002-0000-0000-0000-504944564944" },
			        "linux": { "productName": "Throttle", "productGuid": "00000002-0000-0000-0000-504944564944" } } },
			    "rudder": { "name": "Rudder" },
			    "pedals": { "name": "Pedals", "identities": {
			        "windows": { "productName": "Pedals", "productGuid": "00000003-0000-0000-0000-504944564944" },
			        "linux": { "productName": "Pedals", "productGuid": "00000003-0000-0000-0000-504944564944" } } },
			""";
		var json = Json(routes, Layers, LayerControls).Replace("\"devices\": {", Throttle).Replace("\"id\": \"test\"", $"{root}\"id\": \"{id}\"");
		// As the app does it, because a watcher may be reading the file.
		SafeWrite.Replace(Path.Combine(_Folder, id + ".sharpsticks.json"), json);
	}

	private protected ProfileEntry Entry(string id = "test") => _Store.Find(id)!;

	/// <summary>Whether no profile can be started. A watcher still can.</summary>
	private protected volatile bool _LaunchFails;

	private protected IRunnerProcess Launch(RunnerCommand command)
	{
		if (_LaunchFails && !command.IsWatch)
		{
			throw new InvalidOperationException("It can't be started.");
		}

		var child = new Child(command, text =>
		{
			lock (_Order)
			{
				_Order.Add(text);
			}
		});
		_All.Enqueue(child);
		_Started.Add(child);
		return child;
	}

	private protected Child NextChild()
	{
		Assert.True(_Started.TryTake(out var child, _Patience), "Nothing was started.");
		return child;
	}

	private protected void AssertNothingStarts(int milliseconds = 200) => Assert.False(_Started.TryTake(out _, milliseconds));

	/// <summary>What <c>sharpsticks run</c> does, on a thread of the test and with fake devices.</summary>
	private protected sealed class Child : IRunnerProcess
	{
		private readonly AnonymousPipeServerStream _ToProfile = new(PipeDirection.Out);
		private readonly AnonymousPipeServerStream _FromProfile = new(PipeDirection.In);
		private readonly FakeOutputDeviceFactory _Outputs;
		private readonly StreamReader _Messages;
		private readonly Task _Loop;

		public Child(RunnerCommand command, Action<string> log)
		{
			Command = command;
			Plug();
			_Outputs = new(Synthesizer);
			_Outputs.Register(Output);

			var commands = new AnonymousPipeClientStream(PipeDirection.In, _ToProfile.ClientSafePipeHandle);
			var messages = new AnonymousPipeClientStream(PipeDirection.Out, _FromProfile.ClientSafePipeHandle);
			Input = new StreamWriter(_ToProfile);
			_Messages = new(_FromProfile);
			var name = $"{Path.GetFileName(command.Path).Split('.')[0]} {(command.IsWatch ? "watch" : "run")}";
			log($"+{name}");
			_Loop = Task.Factory.StartNew(() =>
			{
				var host = new SupervisedRunnerHost(new StreamReader(commands), messages, command.Steering) { Handover = RunnerMessage.ToHandover(command.Handover) };
				if (command.IsWatch)
				{
					RunnerLoop.Run(() =>
					{
						if (Interlocked.Increment(ref _Builds) > 1)
						{
							BeforeReload?.Invoke();
							Plug();
						}

						try
						{
							return ProfileRuntime.Build(LoadedProfile.Load(command.Path, command.DeviceFolder), Fakes.InputDeviceFactory, WatchOutputDeviceFactory.Instance, CustomTypes.All);
						}
						catch (Exception exception)
						{
							Failure = exception;
							throw;
						}
					}, host);
				}
				else
				{
					// As the app does it: the outputs stay open for every state of the profile.
					var kept = new ProfileOutputs<FakeOutputDevice>(_Outputs);
					RunnerLoop.Run(() =>
					{
						if (Interlocked.Increment(ref _Builds) > 1)
						{
							BeforeReload?.Invoke();
							Plug();
							Plugged?.Invoke(this);
						}

						try
						{
							return ProfileRuntime.Build(LoadedProfile.Load(command.Path), Fakes.InputDeviceFactory, _Outputs, CustomTypes.All, kept: kept,
								settings: new() { EnableLiveTuning = host.WantsTuning, KeepOutputValues = host.Handover is not null }, options: host.Options);
						}
						catch (Exception exception)
						{
							Failure = exception;
							throw;
						}
					}, host, () => kept);
				}

				log($"-{name}");
				messages.Dispose();
			}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
		}

		/// <summary>Opens the devices. Real ones can be opened twice, but a fake is a single object, so each state of the profile gets its own.</summary>
		[System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(Stick), nameof(Throttle), nameof(Fakes))]
		private void Plug()
		{
			var fakes = new FakeDeviceManager();
			// Ids as DeviceMatching gives them: the aliases in order. The pedals are not connected.
			Stick = fakes.AddInputDevice("Stick", deviceId: 1).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
			Throttle = fakes.AddInputDevice("Throttle", deviceId: 2).AddAxis(Axis.Slider1).AddButtons(3).Build();
			// The user has it, but not in the profile.
			fakes.AddInputDevice("Wheel", deviceId: 9).AddAxis(Axis.X).AddButtons(3).Build();
			Fakes = fakes;
			AllFakes.Enqueue(fakes);
		}

		private int _Builds;

		public RunnerCommand Command { get; }
		public ConcurrentQueue<FakeDeviceManager> AllFakes { get; } = [];

		/// <summary>Those of the state that was built last.</summary>
		public FakeDeviceManager Fakes { get; private set; }

		public FakeJoystickDevice Stick { get; private set; }
		public FakeJoystickDevice Throttle { get; private set; }

		/// <summary>How many states of the profile it has read.</summary>
		public int Builds => Volatile.Read(ref _Builds);

		/// <summary>Why a state couldn't be built.</summary>
		public Exception? Failure { get; private set; }

		/// <summary>Called when the process reads the file again, before anything else.</summary>
		public Action? BeforeReload { get; set; }

		/// <summary>Called with the new fakes of a state that is about to be built: what is held on a real device is still held there.</summary>
		public Action<Child>? Plugged { get; set; }
		public FakeInputSynthesizer Synthesizer { get; } = new();
		public FakeOutputDevice Output { get; } = new(1, [Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz], 16);
		public bool HasEnded => _Loop.IsCompleted;

		public TextWriter Input { get; }
		TextReader IRunnerProcess.Output => _Messages;
		public TextReader Errors { get; } = new StringReader(string.Empty);
		public Task WaitForExitAsync() => _Loop;

		/// <summary>Without its pipe, a profile ends.</summary>
		public void Kill() => _ToProfile.Dispose();

		public void Dispose() => _FromProfile.Dispose();
	}

	/// <summary>One page of the editor.</summary>
	private protected sealed class Page(TelemetryHub hub)
	{
		private readonly BlockingCollection<JsonElement> _Messages = [];

		public void Subscribe(string profile, string[] routes, int maxHz = 60, bool controls = false) =>
			hub.Subscribe(this, profile, [..routes], maxHz, Add, controls);

		public void Leave() => hub.Unsubscribe(this);

		private void Add(string line)
		{
			using var document = JsonDocument.Parse(line);
			_Messages.Add(document.RootElement.Clone());
		}

		public JsonElement Next(string what, Func<JsonElement, bool> isIt)
		{
			var end = System.Diagnostics.Stopwatch.StartNew();
			while (_Messages.TryTake(out var message, _Patience) && end.Elapsed < _Patience)
			{
				if (isIt(message))
				{
					return message;
				}
			}

			throw new Xunit.Sdk.XunitException($"No message came: {what}.");
		}

		public JsonElement Next(string type) => Next(type, message => Text(message, "type") == type);

		/// <returns>False if none comes for a moment.</returns>
		public bool TryNext(string type, out JsonElement message)
		{
			while (_Messages.TryTake(out message, 200))
			{
				if (Text(message, "type") == type)
				{
					return true;
				}
			}

			return false;
		}

		/// <summary>The next values of a route.</summary>
		public JsonElement Route(string id)
		{
			var found = default(JsonElement);
			Next($"values of {id}", message => Text(message, "type") == "telemetry"
			                                   && message.GetProperty("routes").EnumerateArray().Any(route =>
			                                   {
				                                   found = route;
				                                   return Text(route, "route") == id;
			                                   }));
			return found;
		}

		/// <summary>The next change of a stick button.</summary>
		public bool Button(int number)
		{
			var isPressed = false;
			Next($"button {number}", message => Text(message, "type") == "controls" && !message.GetProperty("full").GetBoolean()
			                                    && message.GetProperty("devices").EnumerateArray().Any(device =>
				                                    Text(device, "device") == "stick" && device.GetProperty("buttons").EnumerateArray().Any(button =>
				                                    {
					                                    isPressed = button.GetProperty("pressed").GetBoolean();
					                                    return button.GetProperty("button").GetInt32() == number;
				                                    })));
			return isPressed;
		}

		public void AssertQuiet() => Assert.False(_Messages.TryTake(out var message, 200), message.ToString());
	}

	private protected static string? Text(JsonElement message, string name) => message.TryGetProperty(name, out var value) ? value.GetString() : null;

	private protected static (double? Normalized, double? Output) Read(JsonElement route)
	{
		return (Number("normalized"), Number("output"));

		double? Number(string name) => route.GetProperty(name) is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;
	}

	private protected static void Until(Func<bool> isDone, string what) => Assert.True(SpinWait.SpinUntil(isDone, _Patience), what);

	private protected Child Run(string id = "test")
	{
		_ = _Supervisor.SwitchToAsync(Entry(id));
		var child = NextChild();
		while (child.Command.IsWatch)
		{
			child = NextChild();
		}

		return child;
	}

	/// <summary>Saves the profile as the editor does while it doesn't run.</summary>
	/// <param name="routes">The routes.</param>
	/// <param name="change">Changes the rest of the file.</param>
	/// <param name="isApply">The editor writes the file, and the Apply that follows tells everybody. Otherwise somebody else writes it.</param>
	/// <returns>Its new revision.</returns>
	private protected int Edit(string routes, Func<string, string>? change = null, bool isApply = false)
	{
		// The first look only learns what is there.
		_Store.Refresh();
		var before = _Store.Revision("test");
		Save("test", routes);
		if (change is not null)
		{
			var path = Path.Combine(_Folder, "test.sharpsticks.json");
			var text = File.ReadAllText(path);
			Assert.NotEqual(text, change(text));
			SafeWrite.Replace(path, change(text));
		}

		_Store.Refresh();
		Assert.NotEqual(before, _Store.Revision("test"));
		if (!isApply)
		{
			_Supervisor.RestartWatcher("test");
		}

		return _Store.Revision("test");
	}

	private protected static readonly string _Halved = _Routes.Replace(AxisRoute(), AxisRoute(extra: ", \"scale\": 0.5"));

	/// <summary>The pedals become another product: the registry of declared devices is process-wide, so that needs another process.</summary>
	private protected static string OtherPedals(string text) => text.Replace("00000003-0000", "00000004-0000");

	/// <summary>In Cruise, with a page that shows it.</summary>
	private protected (Child Run, Page Page) RunInCruise()
	{
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"], controls: true);
		page.Next("telemetry");
		run.Stick.PressButton(8);
		Assert.Equal("cruise", Text(page.Next("layer.changed"), "layer"));
		return (run, page);
	}

	private protected Child NextWatcher()
	{
		var watcher = NextChild();
		Assert.True(watcher.Command.IsWatch);
		return watcher;
	}

	private protected static void FromWatcher(Page page, bool isWatch = true) =>
		page.Next("values", message => Text(message, "type") == "telemetry" && Text(message, "source") == (isWatch ? "watch" : null));

	private protected static string? LayerOf(Child child) => RunnerMessage.ToHandover(child.Command.Handover)?.Layers.LastOrDefault();
}

/// <summary>A profile that runs or is only watched, and what both send.</summary>
public sealed class ProfileWatchTests : ProfileWatchTestBase
{
	/// <summary>Pressed and released, each for itself, in a run and in a watcher.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void EveryButtonRoute_IsSentWhenOnlyItsButtonChanges(bool isWatch)
	{
		var page = new Page(_Hub);
		string[] ids = ["roll", "fire", "fireToo", "toKey", "fromKey", "toMouse", "macro"];
		if (!isWatch)
		{
			Run();
		}

		page.Subscribe("test", ids, controls: true);
		var child = isWatch ? NextChild() : _All.Single();
		var first = page.Next("telemetry");
		Assert.Equal(isWatch ? "watch" : null, Text(first, "source"));
		Assert.Equal(ids, first.GetProperty("routes").EnumerateArray().Select(static route => Text(route, "route")));

		Check("fire", pressed => child.Stick.SetButtonState(1, pressed));
		Check("fireToo", pressed => child.Stick.SetButtonState(2, pressed));
		Check("toKey", pressed => child.Stick.SetButtonState(3, pressed));
		Check("fromKey", pressed => child.Fakes.HostInput.Keyboard.SetKey(NamedKey.LeftShift, pressed));
		Check("toMouse", pressed => child.Fakes.HostInput.Mouse.SetButton(NamedMouseButton.Right, pressed));
		Check("macro", pressed => child.Stick.SetButtonState(5, pressed), hasOutput: false);

		// Not a route, so only the control says it: a hold, a cycle and the button inside whenPressed.
		foreach (var button in (int[])[7, 8, 6])
		{
			child.Stick.PressButton(button);
			Assert.True(page.Button(button));
			child.Stick.ReleaseButton(button);
			Assert.False(page.Button(button));
		}

		return;

		void Check(string id, Action<bool> set, bool hasOutput = true)
		{
			set(true);
			Assert.Equal((1, hasOutput ? 1 : null), Read(page.Route(id)));
			set(false);
			Assert.Equal((0, hasOutput ? 0 : null), Read(page.Route(id)));
		}
	}

	[Fact]
	public void ButtonInsideACurve_ChangesTheRouteOfTheAxis()
	{
		var child = Run();
		var page = new Page(_Hub);
		child.Stick.SetAxisValue(Axis.Y, 1);
		page.Subscribe("test", ["pitch"]);
		Assert.Equal((1, 1), Read(page.Route("pitch")));

		child.Stick.PressButton(6);

		Assert.Equal((1, 0.5), Read(page.Route("pitch")));
	}

	[Fact]
	public void ModeButtons_AreSeenByTheMode()
	{
		var child = Run();
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		page.Next("telemetry");

		child.Stick.PressButton(7);
		var held = page.Next("layer.changed");
		Assert.Equal(("landing", "hold"), (Text(held, "layer"), Text(held, "cause")));
		child.Stick.ReleaseButton(7);
		Assert.Equal("main", Text(page.Next("layer.changed"), "layer"));
		child.Stick.PressButton(8);
		var cycled = page.Next("layer.changed");
		Assert.Equal(("cruise", "cycle"), (Text(cycled, "layer"), Text(cycled, "cause")));
	}

	/// <summary>Two messages a second, and a tap in the middle of the pause. Nothing moves afterwards, so no frame announces the end.</summary>
	[Fact]
	public void TapBetweenTwoMessages_IsShownAndTakenBack()
	{
		var child = Run();
		var page = new Page(_Hub);
		page.Subscribe("test", ["fire", "macro"], maxHz: 2, controls: true);
		page.Next("controls");

		child.Stick.PressButton(1);
		Until(() => child.Output.GetButtonState(1), "The button was not pressed.");
		child.Stick.ReleaseButton(1);
		Until(() => !child.Output.GetButtonState(1), "The button was not released.");

		Assert.Equal((1, 1), Read(page.Route("fire")));
		Assert.True(page.Button(1));
		Assert.Equal((0, 0), Read(page.Route("fire")));
		Assert.False(page.Button(1));
		page.AssertQuiet();
	}

	[Fact]
	public void Controls_AreComplete_ThenOnlyWhatChanged()
	{
		var page = new Page(_Hub);
		page.Subscribe("test", [], controls: true);
		var child = NextChild();

		var full = page.Next("controls");
		Assert.Equal(["type", "source", "revision", "t", "full", "devices", "mouse", "keyboard"], full.EnumerateObject().Select(static field => field.Name));
		Assert.True(full.GetProperty("full").GetBoolean());
		Assert.Equal(_Store.Revision("test"), full.GetProperty("revision").GetInt32());
		var devices = full.GetProperty("devices").EnumerateArray().ToArray();
		// The pedals are not connected, and the wheel is not in the profile. No route uses the throttle.
		Assert.Equal(["stick", "throttle"], devices.Select(static device => Text(device, "device")));
		Assert.Equal(["x", "y", "z"], devices[0].GetProperty("axes").EnumerateArray().Select(static axis => Text(axis, "axis")));
		Assert.Equal(Enumerable.Range(1, 8), devices[0].GetProperty("buttons").EnumerateArray().Select(static button => button.GetProperty("button").GetInt32()));
		Assert.Equal(
			"""{"device":"throttle","available":true,"axes":[{"axis":"slider1","raw":0,"rawMin":-32767,"rawMax":32767}],"buttons":[{"button":1,"pressed":false},{"button":2,"pressed":false},{"button":3,"pressed":false}]}""",
			devices[1].GetRawText());
		Assert.Equal("""{"available":true,"axes":[],"buttons":[{"button":"right","pressed":false}]}""", full.GetProperty("mouse").GetRawText());
		Assert.Equal("""{"available":true,"keys":[{"key":"LeftShift","pressed":false}]}""", full.GetProperty("keyboard").GetRawText());

		child.Stick.PressButton(4);
		Assert.Equal("""{"full":false,"devices":[{"device":"stick","available":true,"axes":[],"buttons":[{"button":4,"pressed":true}]}]}""", Changes());

		child.Throttle.SetAxisValue(Axis.Slider1, 0.5);
		Assert.Equal("""{"full":false,"devices":[{"device":"throttle","available":true,"axes":[{"axis":"slider1","raw":16384,"rawMin":-32767,"rawMax":32767}],"buttons":[]}]}""", Changes());

		// A key that the profile doesn't name is nobody's business.
		child.Fakes.HostInput.Keyboard.Press(NamedKey.Q);
		page.AssertQuiet();
		child.Fakes.HostInput.Keyboard.Press(NamedKey.LeftShift);
		Assert.Equal("""{"full":false,"devices":[],"keyboard":{"available":true,"keys":[{"key":"LeftShift","pressed":true}]}}""", Changes());

		page.Subscribe("test", [], controls: true);
		Assert.True(page.Next("controls").GetProperty("full").GetBoolean());
		return;

		string Changes()
		{
			var message = page.Next("controls");
			return "{" + string.Join(",", message.EnumerateObject().SkipWhile(static field => field.Name != "full").Select(static field => $"\"{field.Name}\":{field.Value.GetRawText()}")) + "}";
		}
	}

	/// <summary>
	/// A page ignores what is still on its way for its last question. So the answer to the next one has everything, also a
	/// button that was sent as pressed already and is only held.
	/// </summary>
	[Theory]
	[InlineData("run")]
	[InlineData("watched")]
	[InlineData("paused")]
	public void EachQuestion_IsAnsweredWithWhatIsHeld(string sender)
	{
		var page = new Page(_Hub);
		var run = sender == "watched" ? null : Run();
		Until(() => run is null || run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		page.Subscribe("test", ["fire"], controls: true);
		if (sender == "paused")
		{
			page.Next("controls");
			_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
		}

		var child = sender == "run" ? run! : NextChild();
		Assert.Equal(sender != "run", child.Command.IsWatch);
		Assert.Empty(Held());
		child.Stick.PressButton(1);
		Assert.True(page.Button(1));

		page.Subscribe("test", ["roll", "fire"], controls: true);
		Assert.Equal([1], Held());

		// Pressed for the old question or for the new one: nobody can say which.
		child.Stick.PressButton(4);
		page.Subscribe("test", ["fire"], controls: true);
		Assert.Equal([1, 4], Held());

		// For a while nobody asks for the controls.
		page.Subscribe("test", ["fire"]);
		Assert.Equal((1, 1), Read(page.Route("fire")));
		child.Stick.PressButton(6);
		child.Stick.ReleaseButton(4);
		page.Subscribe("test", [], controls: true);
		Assert.Equal([1, 6], Held());
		return;

		int[] Held()
		{
			var all = page.Next("all controls", message => Text(message, "type") == "controls" && message.GetProperty("full").GetBoolean()
			                                               && Text(message, "source") == (sender == "run" ? null : "watch"));
			var stick = all.GetProperty("devices").EnumerateArray().Single(static device => Text(device, "device") == "stick");
			return [..stick.GetProperty("buttons").EnumerateArray().Where(static button => button.GetProperty("pressed").GetBoolean()).Select(static button => button.GetProperty("button").GetInt32())];
		}
	}

	[Fact]
	public void Watcher_SendsWhatARunSends_AndNothingReachesAnOutput()
	{
		var run = Run();
		var runPage = new Page(_Hub);
		runPage.Subscribe("test", ["roll", "pitch", "fire", "toKey", "aim"]);
		var fromRun = Play(run, runPage);
		Until(() => run.Synthesizer.Events.Count > 0, "The run pressed no key.");
		_Supervisor.StopAsync().Wait(_Patience, TestContext.Current.CancellationToken);

		var watcher = NextChild();
		Assert.True(watcher.Command.IsWatch);
		var fromWatcher = Play(watcher, runPage);

		Assert.Equal(fromRun, fromWatcher);
		Assert.Empty(watcher.Synthesizer.Events);
		Assert.Equal(0, watcher.Output.GetAxisValue(Axis.X));
		Assert.False(watcher.Output.GetButtonState(1));
		Assert.Equal(["run", Entry().Path, "--supervised", "--watch"], watcher.Command.Arguments);
		return;

		static string[] Play(Child child, Page page)
		{
			var isWatch = child.Command.IsWatch;
			page.Next("the first values", message => Text(message, "type") == "telemetry" && Text(message, "source") == (isWatch ? "watch" : null));
			var values = new List<string>();
			Step("roll", () => child.Stick.SetAxisValue(Axis.X, 0.5));
			Step("pitch", () => child.Stick.SetAxisValue(Axis.Y, -0.75));
			Step("fire", () => child.Stick.PressButton(1));
			Step("toKey", () => child.Stick.PressButton(3));
			Step("aim", () => child.Stick.SetAxisValue(Axis.Z, 0.25));
			return [..values];

			void Step(string id, Action change)
			{
				change();
				values.Add(page.Route(id).GetRawText());
			}
		}
	}

	[Fact]
	public void Watcher_IsNeverARunningProfile()
	{
		var changes = 0;
		_Supervisor.Changed += () => Interlocked.Increment(ref changes);
		var page = new Page(_Hub);
		AssertNothingStarts(50);

		page.Subscribe("test", ["roll"]);
		var watcher = NextChild();
		page.Next("telemetry");

		Assert.True(watcher.Command.IsWatch);
		Assert.Null(_Supervisor.Current);
		Assert.All(_Store.List(), static profile => Assert.False(profile.IsRunning));
		page.Leave();
		Until(() => watcher.HasEnded, "The watcher goes on without a page.");
		Assert.Equal(0, changes);
		Assert.Empty(_Failures);
	}

	[Fact]
	public void PageThatComesBackSoon_KeepsTheWatcher()
	{
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		var watcher = NextChild();
		page.Next("telemetry");

		page.Leave();
		var again = new Page(_Hub);
		again.Subscribe("test", ["fire"]);

		Assert.Equal("fire", Text(again.Next("telemetry").GetProperty("routes")[0], "route"));
		AssertNothingStarts(600);
		Assert.False(watcher.HasEnded);
	}

	[Fact]
	public void Run_TakesOverFromTheWatcher_AndGivesBack()
	{
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		var watcher = NextChild();
		page.Next("telemetry");

		var run = Run();
		Assert.True(watcher.HasEnded);
		page.Next("values of the run", static message => Text(message, "type") == "telemetry" && Text(message, "source") is null);
		run.Stick.SetAxisValue(Axis.X, 0.5);
		Assert.Equal((0.5, 0.5), Read(page.Route("roll")));

		// The same profile again, as after an Apply: the same process goes on, and no watcher in between.
		_Supervisor.SwitchToAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken);
		Until(() => run.Builds == 2, "The run did not read its file again.");
		AssertNothingStarts();
		page.Next("values of the second state", static message => Text(message, "type") == "telemetry" && Text(message, "source") is null);

		_Supervisor.StopAsync().Wait(_Patience, TestContext.Current.CancellationToken);
		Assert.True(NextChild().Command.IsWatch);
		page.Next("values of the watcher", static message => Text(message, "type") == "telemetry" && Text(message, "source") == "watch");
		Assert.True(run.HasEnded);
		lock (_Order)
		{
			Assert.Equal(["+test watch", "-test watch", "+test run", "-test run", "+test watch"], _Order);
		}
	}

	/// <summary>Apply while the profile runs: its process builds the new state and lets it take over the outputs.</summary>
	[Fact]
	public void Apply_IsTakenByTheRunningProcess_AndWhatIsHeldStaysDown()
	{
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		run.Stick.PressButton(1);
		run.Stick.PressButton(3);
		run.Stick.PressButton(5);
		run.Stick.SetAxisValue(Axis.X, 0.8);
		Until(() => run.Output.GetButtonState(1) && run.Synthesizer.Events.Count == 2, "The buttons were not pressed.");
		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.X) - 0.8) < 1e-9, "The axis was not written.");
		var changes = run.Output.ButtonChanges;
		// What a person holds on a device is still held when it is opened once more.
		run.Plugged = static child =>
		{
			child.Stick.PressButton(1);
			child.Stick.PressButton(3);
			child.Stick.PressButton(5);
			child.Stick.SetAxisValue(Axis.X, 0.8);
		};
		Assert.True(_Supervisor.CanTakeOver(Entry()));

		// The key of button 3 goes, and the roll axis is halved.
		Edit(_Halved.Replace("\"key\": \"A\"", "\"key\": \"C\""));
		_Supervisor.SwitchToAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken);

		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.X) - 0.4) < 1e-9, "The new state did not take over.");
		AssertNothingStarts();
		Assert.False(run.HasEnded);
		// Button 1 was never let go, and the device was never closed.
		Assert.True(run.Output.GetButtonState(1));
		Assert.Equal(changes, run.Output.ButtonChanges);
		// The macro's key B is released, because a held button is no new press. Key A has no route anymore.
		Until(() => run.Synthesizer.Events.Count >= 5, "The keys were not handed over.");
		Assert.Equal(["KeyDown A", "KeyDown B", "KeyDown C", "KeyUp A", "KeyUp B"],
			run.Synthesizer.Events.Select(static e => $"{e.Kind} {e.Key}").Order());
		Assert.Empty(_Failures);

		_Supervisor.StopAsync().Wait(_Patience, TestContext.Current.CancellationToken);
		Assert.Equal("KeyUp C", run.Synthesizer.Events.Select(static e => $"{e.Kind} {e.Key}").Last());
	}

	/// <summary>Nothing takes over then: a macro that waits would be lost with the state before.</summary>
	[Fact]
	public void Apply_OfNamesOnly_LeavesWhatRunsAsItIs()
	{
		static string Routes(string? name, string more = "") => string.Join(",", ButtonRoute, AxisRoute(extra: more),
			$$"""
			{ "kind": "macro", "id": "macro", {{(name is null ? null : $"\"name\": \"{name}\",")}} "layer": "main", "source": { "kind": "button", "device": "stick", "button": 5 },
			  "onPress": [ { "kind": "press", "output": "vjoy", "button": 10 }, { "kind": "wait", "durationMs": 1500 },
			               { "kind": "release", "output": "vjoy", "button": 10 }, { "kind": "press", "output": "vjoy", "button": 11 } ] }
			""");

		Save("test", Routes(null));
		var page = new Page(_Hub);
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		page.Subscribe("test", ["roll"]);
		page.Next("telemetry");
		// The one that the running state reads. Nothing is held on the new one, so whoever read that would let go.
		var stick = run.Stick;
		stick.PressButton(1);
		stick.SetAxisValue(Axis.X, 0.8);
		stick.PressButton(5);
		Until(() => run.Output.GetButtonState(1) && run.Output.GetButtonState(10) && Math.Abs(run.Output.GetAxisValue(Axis.X) - 0.8) < 1e-9, "The profile does not react.");
		var changes = run.Output.ButtonChanges;

		var revision = Edit(Routes("Hold for gimbals"), static text => text.Replace("Right stick", "Left stick").Replace("\"Landing\"", "\"Final\"").Replace("Test profile", "Evening")
			.Replace("\"deviceId\": 1,", "\"deviceId\": 1, \"name\": \"Game\", \"axisNames\": { \"x\": \"Roll\" }, \"buttonNames\": { \"1\": \"Fire\" },"), isApply: true);
		_Supervisor.ApplyAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken);

		// Its values are those of the new file from now on.
		Until(() => run.Builds == 2, "The file was not read.");
		page.Next("the new state", message => Text(message, "type") == "telemetry" && message.GetProperty("revision").GetInt32() == revision);
		Assert.Equal(changes, run.Output.ButtonChanges);
		Assert.True(run.Output.GetButtonState(1) && run.Output.GetButtonState(10));
		Assert.Equal(0.8, run.Output.GetAxisValue(Axis.X), 9);
		Assert.False(stick.IsDisposed);

		Until(() => run.Output.GetButtonState(11), "The macro did not go on.");
		Assert.False(run.Output.GetButtonState(10));
		Assert.Equal(changes + 2, run.Output.ButtonChanges);

		// A setting counts as before, also beside another name.
		run.Plugged = static child => child.Stick.SetAxisValue(Axis.X, 0.8);
		Edit(Routes("Zoom", ", \"scale\": 0.5"), isApply: true);
		_Supervisor.ApplyAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken);
		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.X) - 0.4) < 1e-9, "The new state did not take over.");
		Assert.False(run.HasEnded);
		AssertNothingStarts();
		Assert.Empty(_Failures);
	}

	/// <summary>Both choices of a fine axis, tried one after the other while its lever is pulled.</summary>
	[Fact]
	public void Apply_SwitchesWhatAFineAxisDoesWithLargerValues_InTheRunningProcess()
	{
		static string Routes(string more) => string.Join(",", ButtonRoute, AxisRoute("pitch", source: "y", target: "y"),
			$$"""
			{ "kind": "fineAxis", "id": "fine", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" },
			  "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "rx" }, "fineScale": 0.1,
			  "switchAxes": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z", "mode": "unsigned" } } ] {{more}} }
			""");

		static void Hold(Child child)
		{
			child.Stick.PressButton(1);
			child.Stick.SetAxisValue(Axis.X, 0.5);
			child.Stick.SetAxisValue(Axis.Y, 0.6);
			child.Stick.SetAxisValue(Axis.Z, 1.0);
		}

		Save("test", Routes(""));
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		Hold(run);
		run.Plugged = Hold;
		bool Has(double coarse, double fine) => (run.Output.GetAxisValue(Axis.X), run.Output.GetAxisValue(Axis.Rx)) == (coarse, fine);
		Until(() => Has(0.0, 1.0) && run.Output.GetAxisValue(Axis.Y) == 0.6 && run.Output.GetButtonState(1), "The fine output is not at its end.");
		var changes = run.Output.ButtonChanges;

		foreach (var (more, coarse, fine) in new[] { (""", "overflow": "coarseTakesOver" """, 0.5, 0.0), ("", 0.0, 1.0) })
		{
			Edit(Routes(more));
			Assert.True(_Supervisor.CanTakeOver(Entry()));
			var applied = _Supervisor.SwitchToAsync(Entry());
			var others = new HashSet<double>();
			Until(() =>
			{
				others.Add(run.Output.GetAxisValue(Axis.Y));
				return applied.IsCompleted && Has(coarse, fine);
			}, "The choice did not reach the running profile.");
			Assert.Equal([0.6], others);
			Assert.Equal(changes, run.Output.ButtonChanges);
		}

		Assert.False(run.HasEnded);
		AssertNothingStarts();
		Assert.Empty(_Failures);
	}

	/// <summary>The profile is built for tuning by the first numbers that come, in its process, and what is held stays down.</summary>
	[Fact]
	public void Tune_ChangesTheRunningCurve_UntilTheNextApply()
	{
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		Action<Child> hold = static child =>
		{
			child.Stick.PressButton(1);
			child.Stick.PressButton(6);
			child.Stick.SetAxisValue(Axis.Y, 0.8);
		};
		hold(run);
		run.Plugged = hold;
		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.Y) - 0.4) < 1e-9 && run.Output.GetButtonState(1), "The profile does not react.");
		var changes = run.Output.ButtonChanges;

		Assert.True(_Supervisor.Tune(Entry(), new("route:pitch/pressed", new() { ["max"] = 0.25 })));

		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.Y) - 0.2) < 1e-9, "The curve did not change.");
		Assert.Equal(2, run.Builds);
		Assert.Equal(changes, run.Output.ButtonChanges);
		AssertNothingStarts();

		// From now on without building anything.
		Assert.True(_Supervisor.Tune(Entry(), new("route:pitch/pressed", new() { ["max"] = 1.0 })));
		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.Y) - 0.8) < 1e-9, "The curve did not change again.");
		Assert.Equal(2, run.Builds);

		// The file knows nothing of it: after an Apply the profile is what the file says.
		Edit(_Halved);
		_Supervisor.SwitchToAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken);
		Until(() => run.Builds == 3 && Math.Abs(run.Output.GetAxisValue(Axis.Y) - 0.4) < 1e-9, "The tuned numbers stayed.");
		Assert.True(_Supervisor.Tune(Entry(), new("route:pitch/pressed", new() { ["max"] = 0.5, ["exponent"] = 2.0 })));
		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.Y) - 0.32) < 1e-9, "The new state takes no numbers.");
		Assert.Equal(3, run.Builds);
		Assert.Empty(_Failures);
	}

	/// <summary>A paused profile holds nothing. The state that is built for tuning takes over paused, and has the numbers when it goes on.</summary>
	[Fact]
	public void Tune_WhileTheProfileIsPaused_PressesNothing_AndCountsWhenItGoesOn()
	{
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		Action<Child> hold = static child =>
		{
			child.Stick.PressButton(1);
			child.Stick.PressButton(6);
			child.Stick.SetAxisValue(Axis.Y, 0.8);
		};
		hold(run);
		run.Plugged = hold;
		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.Y) - 0.4) < 1e-9 && run.Output.GetButtonState(1), "The profile does not react.");

		_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
		Until(() => !run.Output.GetButtonState(1), "The profile did not pause.");
		var changes = run.Output.ButtonChanges;

		Assert.True(_Supervisor.Tune(Entry(), new("route:pitch/pressed", new() { ["max"] = 0.25 })));
		Until(() => run.Builds == 2, "The profile was not built for tuning.");
		Thread.Sleep(100);
		Assert.False(run.Output.GetButtonState(1));
		Assert.Equal(changes, run.Output.ButtonChanges);

		_Supervisor.Steer(default);
		Until(() => run.Output.GetButtonState(1) && Math.Abs(run.Output.GetAxisValue(Axis.Y) - 0.2) < 1e-9, "The tuned curve does not count.");
		AssertNothingStarts();
		Assert.Empty(_Failures);
	}
}

/// <summary>A paused profile: it is watched meanwhile, lends its outputs, and goes on where it was.</summary>
public sealed class PausedProfileWatchTests : ProfileWatchTestBase
{
	/// <summary>The profile's end of the pipes alone, without the supervisor.</summary>
	private sealed class Talk(Child child)
	{
		private readonly RunnerFrameReader _Frames = new(((IRunnerProcess)child).Frames);

		/// <summary>The next status that isn't about something else.</summary>
		public RunnerMessage Next(params RunnerStatus[] wanted)
		{
			var reading = Task.Run(() =>
			{
				while (_Frames.TryRead(out var kind, out var content))
				{
					if (kind == RunnerFrameKind.Status && RunnerMessage.FromContent(content) is { } message && wanted.Contains(message.Status))
					{
						return message;
					}
				}

				return null;
			});
			Assert.True(reading.Wait(_Patience, TestContext.Current.CancellationToken), $"The process does not say {string.Join(" or ", wanted)}.");
			return reading.Result ?? throw new Xunit.Sdk.XunitException("The process has ended.");
		}

		/// <summary>Both of them, whichever comes first: two threads of the process say them.</summary>
		public (RunnerMessage One, RunnerMessage Other) NextBoth(RunnerStatus one, RunnerStatus other)
		{
			var first = Next(one, other);
			var second = Next(first.Status == one ? other : one);
			return first.Status == one ? (first, second) : (second, first);
		}

		public void Say(string line)
		{
			child.Input.WriteLine(line);
			child.Input.Flush();
		}
	}

	/// <summary>Another profile runs: this one keeps its process, its mode and the outputs that nobody else wants.</summary>
	[Fact]
	public void TheProcess_LendsItsOutput_AndGoesOnWhereItWas()
	{
		var child = (Child)Launch(new(Entry().Path, IsWatch: false));
		var talk = new Talk(child);
		talk.Next(RunnerStatus.Running);
		child.Stick.PressButton(1);
		child.Stick.PressButton(3);
		child.Stick.PressButton(8);
		child.Stick.SetAxisValue(Axis.X, 0.8);
		Until(() => child.Output.GetButtonState(1) && child.Synthesizer.Events.Count > 0 && Math.Abs(child.Output.GetAxisValue(Axis.X) - 0.8) < 1e-9, "The profile does not react.");

		talk.Say("yield 1");
		var (yielding, yielded) = talk.NextBoth(RunnerStatus.Yielding, RunnerStatus.Yielded);
		Assert.Equal("cruise", yielding.Text);
		var handover = RunnerMessage.ToHandover(yielded.Text);
		Assert.Equal((true, "cruise"), (handover!.IsPaused, handover.Layers[^1]));
		Assert.True(child.Output.IsReleased);
		Assert.False(child.Output.GetButtonState(1));
		Assert.Equal(["KeyDown A", "KeyUp A"], child.Synthesizer.Events.Select(static e => $"{e.Kind} {e.Key}"));

		// Going on without its output would write to a device that somebody else has.
		talk.Say(RunnerMessage.ResumeCommand);
		child.Output.WriteAsAnother(Axis.X, -0.3);
		child.Output.FailReclaimWith = "taken";
		talk.Say("regain 1");
		Assert.Equal("taken", talk.Next(RunnerStatus.RegainFailed).Text);
		Assert.Equal((true, -0.3), (child.Output.IsReleased, child.Output.GetAxisValue(Axis.X)));

		child.Output.FailReclaimWith = null;
		talk.Say(RunnerMessage.PauseCommand);
		talk.Say("regain 1");
		talk.Next(RunnerStatus.Regained);
		Assert.Equal((0, false), (child.Output.GetAxisValue(Axis.X), child.Output.GetButtonState(1)));

		talk.Say(RunnerMessage.ResumeCommand);
		Until(() => child.Output.GetButtonState(1) && Math.Abs(child.Output.GetAxisValue(Axis.X) - 0.8) < 1e-9, "The profile does not go on.");
		Assert.Equal(1, child.Builds);
		talk.Say(RunnerMessage.StopCommand);
		talk.Next(RunnerStatus.Stopped);
		Until(() => child.HasEnded, "The process does not end.");
	}

	/// <summary>The button that pauses the profile. What the next state has instead counts at once.</summary>
	[Fact]
	public void TheProcess_SaysWhenItsButtonPausesIt()
	{
		static string PausedBy(int button) => $$""" "pausedWhile": { "kind": "button", "device": "stick", "button": {{button}} }, """;
		Save("test", _Routes, PausedBy(7));
		var child = (Child)Launch(new(Entry().Path, IsWatch: false));
		var talk = new Talk(child);
		talk.Next(RunnerStatus.Running);
		child.Stick.PressButton(7);
		talk.Next(RunnerStatus.PausedByButton);
		child.Stick.ReleaseButton(7);
		talk.Next(RunnerStatus.PauseButtonOff);
		child.Stick.PressButton(7);
		talk.Next(RunnerStatus.PausedByButton);
		talk.Say(RunnerMessage.StopCommand);
		talk.Next(RunnerStatus.Stopped);
		Until(() => child.HasEnded, "The process does not end.");
	}

	/// <summary>There and back with both ends of the pipes. <see cref="SeveralProfilesTests"/> has everything that can go wrong.</summary>
	[Fact]
	public void APausedProfile_IsWhereItWas_WhenItGoesOn()
	{
		Save("other", _Routes);
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		run.Stick.PressButton(1);
		run.Stick.PressButton(3);
		run.Stick.PressButton(8);
		run.Stick.SetAxisValue(Axis.X, 0.8);
		Until(() => run.Output.GetButtonState(1) && run.Synthesizer.Events.Count > 0, "The profile does not react.");

		Assert.True(_Supervisor.PauseAndSwitchToAsync(Entry("other"), default).Wait(_Patience, TestContext.Current.CancellationToken));
		var other = NextChild();
		Assert.Contains("other", other.Command.Path);
		Assert.Equal((true, false), (run.Output.IsReleased, other.Output.IsReleased));
		Assert.Equal(["KeyDown A", "KeyUp A"], run.Synthesizer.Events.Select(static e => $"{e.Kind} {e.Key}"));
		other.Stick.PressButton(1);
		Until(() => other.Output.GetButtonState(1), "The other profile does not run.");

		Assert.True(_Supervisor.PauseAndSwitchToAsync(Entry(), default).Wait(_Patience, TestContext.Current.CancellationToken));
		Until(() => run.Output.GetButtonState(1) && Math.Abs(run.Output.GetAxisValue(Axis.X) - 0.8) < 1e-9, "The profile does not go on.");
		Assert.Equal((false, true, false), (run.Output.IsReleased, other.Output.IsReleased, other.Output.GetButtonState(1)));
		// It was in Cruise, so the button leads back to Main. From Main it would lead to Cruise.
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"], controls: true);
		page.Next("controls");
		run.Stick.ReleaseButton(8);
		Assert.False(page.Button(8));
		run.Stick.PressButton(8);
		Assert.Equal("main", Text(page.Next("a cycled mode", static message => Text(message, "cause") == "cycle"), "layer"));
		AssertNothingStarts();
		Assert.Equal((1, 1), (run.Builds, other.Builds));
		Assert.Empty(_Failures);
	}

	/// <summary>Its own process does nothing while it is paused. The buttons that change the mode are seen, and it stays where it was.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void APausedProfile_IsWatchedInItsMode_AndGoesOnItself(bool forAnother)
	{
		Save("other", _Routes);
		var (run, page) = RunInCruise();
		Child[] started;
		if (forAnother)
		{
			Assert.True(_Supervisor.PauseAndSwitchToAsync(Entry("other"), default).Wait(_Patience, TestContext.Current.CancellationToken));
			// On a busy PC, the one that is paused can be watched before the other one has started.
			started = [NextChild(), NextChild()];
			Assert.Single(started, static child => !child.Command.IsWatch);
		}
		else
		{
			_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
			started = [NextChild()];
		}

		var watcher = Assert.Single(started, static child => child.Command.IsWatch);
		Assert.Equal("cruise", LayerOf(watcher));
		FromWatcher(page);
		foreach (var button in (int[])[7, 8])
		{
			watcher.Stick.PressButton(button);
			Assert.True(page.Button(button));
			watcher.Stick.ReleaseButton(button);
			Assert.False(page.Button(button));
		}

		watcher.Stick.SetAxisValue(Axis.X, 0.5);
		Assert.Equal((0.5, 0.5), Read(page.Route("roll")));
		Assert.False(page.TryNext("layer.changed", out _));
		Assert.Equal("cruise", _Supervisor.DetailsOf(Entry()).Mode);

		if (forAnother)
		{
			Assert.True(_Supervisor.PauseAndSwitchToAsync(Entry(), default).Wait(_Patience, TestContext.Current.CancellationToken));
		}
		else
		{
			_Supervisor.Steer(default);
		}

		FromWatcher(page, isWatch: false);
		Assert.True(watcher.HasEnded);
		run.Stick.SetAxisValue(Axis.X, 0.25);
		Assert.Equal((0.25, 0.25), Read(page.Route("roll")));
		AssertNothingStarts();
		Assert.Equal(1, run.Builds);
		Assert.Empty(_Failures);
	}

	/// <summary>One that starts paused hasn't had a single frame yet.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void APausedProfile_ThatNoPageShows_IsNotWatched(bool startsPaused)
	{
		if (startsPaused)
		{
			_ = _Supervisor.SwitchToAsync(Entry(), new(IsPaused: true, HoldsInputBack: false));
			NextChild();
		}
		else
		{
			var run = Run();
			run.Stick.SetAxisValue(Axis.X, 0.5);
			// Its output can move before the supervisor counts it as the one that runs, and until then nothing would be paused.
			Until(() => run.Output.GetAxisValue(Axis.X) > 0.4 && _Supervisor.Current is not null, "The profile does not run.");
			_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
		}

		Until(() => _Supervisor.DetailsOf(Entry()).Mode == "main", "It doesn't say where it is.");
		AssertNothingStarts();

		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		Assert.Equal(startsPaused ? null : "main", LayerOf(NextWatcher()));
		FromWatcher(page);
	}

	/// <summary>
	/// The watcher shows the new version too, in the same mode, or in the nearest one below if that is gone. The profile's own process
	/// says once more where it is when it has the new version, and that changes nothing for the watcher.
	/// </summary>
	[Theory]
	[InlineData(false, "at the same time")]
	[InlineData(true, "at the same time")]
	[InlineData(false, "the watcher is first")]
	[InlineData(true, "the watcher is first")]
	[InlineData(false, "the watcher is last")]
	[InlineData(true, "the watcher is last")]
	public void Apply_ToAPausedProfile_IsSeenInTheWatcher(bool withoutTheMode, string order)
	{
		var (run, page) = RunInCruise();
		_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
		var watcher = NextWatcher();
		FromWatcher(page);
		using var goesOn = new ManualResetEventSlim();
		if (order != "at the same time")
		{
			(order == "the watcher is first" ? run : watcher).BeforeReload = () => goesOn.Wait(_Patience);
		}

		// The new state has a stick of its own, and a move of the one before is lost. That one is closed when the new state has taken over.
		var (ownStick, watchedStick) = (run.Stick, watcher.Stick);
		Edit(_Halved, withoutTheMode ? static text => text.Replace("cruise", "cruising") : null, isApply: true);
		_Supervisor.ApplyAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken);
		if (order == "the watcher is last")
		{
			Until(() => ownStick.IsDisposed, "The process hasn't taken the new state.");
			// Until it has said where it is, and nobody waits for that anymore.
			Thread.Sleep(100);
			goesOn.Set();
		}

		Until(() => watchedStick.IsDisposed, "The watcher hasn't taken the new state.");
		SeesOf(0.5);
		goesOn.Set();
		Until(() => ownStick.IsDisposed, "The process hasn't taken the new state.");
		Thread.Sleep(100);
		SeesOf(1);
		Assert.Equal((2, 2), (run.Builds, watcher.Builds));
		watcher.Stick.PressButton(7);
		Assert.True(page.Button(7));
		Assert.False(page.TryNext("layer.changed", out _));
		Assert.Equal(withoutTheMode ? "main" : "cruise", _Supervisor.DetailsOf(Entry()).Mode);
		AssertNothingStarts();
		Assert.Empty(_Failures);

		void SeesOf(double value)
		{
			watcher.Stick.SetAxisValue(Axis.X, value);
			page.Next($"the new curve at {value}", message => Text(message, "type") == "telemetry" && message.GetProperty("routes").EnumerateArray()
				.Any(route => Read(route) == (value, value / 2)));
		}
	}

	/// <summary>From then on it is a profile that doesn't run, and its buttons change the mode.</summary>
	[Fact]
	public void APausedProfileThatIsStopped_IsWatchedAnew()
	{
		var (_, page) = RunInCruise();
		_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
		var watcher = NextWatcher();
		FromWatcher(page);

		_Supervisor.StopAsync().Wait(_Patience, TestContext.Current.CancellationToken);
		var next = NextWatcher();
		Assert.True(watcher.HasEnded);
		Assert.Null(next.Command.Handover);
	}

	/// <summary>Another process takes its place, paused: it is asked itself where it is, and the page never waits for two.</summary>
	[Fact]
	public void ApplyWithOtherDevices_ToAProfileThatIsWatchedWhilePaused_KeepsTheMode()
	{
		var (run, page) = RunInCruise();
		_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
		var watcher = NextWatcher();
		FromWatcher(page);

		Edit(_Routes, OtherPedals, isApply: true);
		_Supervisor.ApplyAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken);
		// While builds keep every core busy, nobody waits long enough for them.
		Until(() => run.HasEnded && watcher.HasEnded, "Both are still there.");
		var second = NextChild();
		Assert.Equal((false, "cruise"), (second.Command.IsWatch, LayerOf(second)));
		Assert.Equal("cruise", LayerOf(NextWatcher()));
		FromWatcher(page);
		Assert.Empty(_Failures);
	}

	/// <summary>Alt+Tab there and back: no process is started for that, and the page has its values all the time.</summary>
	[Fact]
	public void AProfileThatGoesOnAtOnce_IsNotWatched()
	{
		var (run, page) = RunInCruise();
		for (var turn = 0; turn < 10; turn++)
		{
			_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
			_Supervisor.Steer(default);
		}

		AssertNothingStarts();
		run.Stick.SetAxisValue(Axis.X, 0.5);
		page.Next("its own values", static message => Text(message, "type") == "telemetry" && Text(message, "source") is null
			&& message.GetProperty("routes").EnumerateArray().Any(static route => Read(route) == (0.5, 0.5)));
	}

	/// <summary>A mode is renamed or removed, and that is undone, both with an Apply while the profile is paused. It has left the mode with the first one.</summary>
	[Fact]
	public void TheModeAfterAnUndoneApply_IsTheOneItGoesOnIn()
	{
		var (run, page) = RunInCruise();
		_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
		NextWatcher();
		FromWatcher(page);
		Assert.Equal("cruise", _Supervisor.DetailsOf(Entry()).Mode);

		Apply(_Routes, static text => text.Replace("cruise", "cruising"), builds: 2);
		Apply(_Halved, null, builds: 3);
		SpinWait.SpinUntil(() => _Supervisor.DetailsOf(Entry()).Mode == "main", 2000);
		Assert.Equal("main", _Supervisor.DetailsOf(Entry()).Mode);

		page.Subscribe("test", ["roll"], controls: true);
		_Supervisor.Steer(default);
		FromWatcher(page, isWatch: false);
		run.Stick.PressButton(8);
		// The button leads from Main to Cruise. From Cruise it would lead back.
		Assert.Equal("cruise", Text(page.Next("a cycled mode", static message => Text(message, "cause") == "cycle"), "layer"));
		Assert.Empty(_Failures);

		// Until the process goes on with the new state: only then it closes the devices of the one before.
		void Apply(string routes, Func<string, string>? change, int builds)
		{
			var before = run.Stick;
			Edit(routes, change, isApply: true);
			Assert.True(_Supervisor.ApplyAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken));
			Until(() => run.Builds == builds && before.IsDisposed, "It hasn't taken the new state.");
		}
	}

	/// <summary>Its output comes back in the moment in which it goes on, and its buttons are released when it ends.</summary>
	[Theory]
	[InlineData("regain 1 on", new[] { "KeyDown A", "KeyUp A", "KeyDown A", "KeyUp A" })]
	[InlineData("regain 1 held", new[] { "KeyDown A", "KeyUp A" })]
	public void TheProcess_GoesOnWithItsOutput_InOneStep(string line, string[] keys)
	{
		var child = (Child)Launch(new(Entry().Path, IsWatch: false));
		var talk = new Talk(child);
		talk.Next(RunnerStatus.Running);
		child.Stick.PressButton(1);
		child.Stick.PressButton(3);
		child.Stick.SetAxisValue(Axis.X, 0.8);
		Until(() => child.Output.GetButtonState(1) && child.Synthesizer.Events.Count > 0, "The profile does not react.");
		talk.Say("yield 1");
		talk.Next(RunnerStatus.Yielded);

		child.Output.FailReclaimWith = "taken";
		talk.Say(line);
		Assert.Equal("taken", talk.Next(RunnerStatus.RegainFailed).Text);
		Assert.True(child.Output.IsReleased);

		child.Output.FailReclaimWith = null;
		talk.Say(line);
		talk.Next(RunnerStatus.Regained);
		Assert.Equal((0.8, true), (Math.Round(child.Output.GetAxisValue(Axis.X), 6), child.Output.GetButtonState(1)));

		talk.Say(RunnerMessage.StopCommand);
		talk.Next(RunnerStatus.Stopped);
		Until(() => child.HasEnded, "The process does not end.");
		Assert.Equal((0.8, false), (Math.Round(child.Output.GetAxisValue(Axis.X), 6), child.Output.GetButtonState(1)));
		Assert.Equal(keys, child.Synthesizer.Events.Select(static e => $"{e.Kind} {e.Key}"));
	}

	/// <summary>An Apply right before the profile goes on: what the user has just replaced must not come back for a moment.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void TheProcess_ThatGoesOnWhileItReadsItsNewFile_WaitsForIt(bool isGood)
	{
		using var reads = new ManualResetEventSlim();
		var child = (Child)Launch(new(Entry().Path, IsWatch: false));
		var talk = new Talk(child);
		talk.Next(RunnerStatus.Running);
		child.Stick.SetAxisValue(Axis.X, 0.8);
		Until(() => Math.Abs(child.Output.GetAxisValue(Axis.X) - 0.8) < 1e-9, "The profile does not react.");
		talk.Say(RunnerMessage.PauseCommand);
		Until(() => child.Output.GetAxisValue(Axis.X) == 0, "It does not pause.");

		child.BeforeReload = () => reads.Wait(_Patience);
		child.Plugged = static next => next.Stick.SetAxisValue(Axis.X, 0.8);
		if (isGood)
		{
			Edit(_Halved);
		}
		else
		{
			File.WriteAllText(Entry().Path, "{");
		}

		var writes = new ConcurrentQueue<double>();
		talk.Say(RunnerMessage.ReloadCommand);
		talk.Say(RunnerMessage.ResumeCommand);
		Until(() => child.Builds == 2, "The file was not read again.");
		for (var look = 0; look < 20; look++)
		{
			writes.Enqueue(child.Output.GetAxisValue(Axis.X));
			Thread.Yield();
		}

		Assert.All(writes, static value => Assert.Equal(0, value));
		reads.Set();
		Until(() => Math.Abs(child.Output.GetAxisValue(Axis.X) - (isGood ? 0.4 : 0.8)) < 1e-9, "It does not go on.");
		talk.Say(RunnerMessage.StopCommand);
		Until(() => child.HasEnded, "The process does not end.");
	}

	/// <summary>An Apply while another profile has the output: the new state waits in the same mode, and writes nothing.</summary>
	[Fact]
	public void TheProcess_TakesANewFile_WhileItsOutputIsLent()
	{
		var child = (Child)Launch(new(Entry().Path, IsWatch: false));
		var talk = new Talk(child);
		talk.Next(RunnerStatus.Running);
		child.Stick.PressButton(8);
		child.Stick.PressButton(1);
		Until(() => child.Output.GetButtonState(1), "The profile does not react.");
		talk.Say("yield 1");
		talk.Next(RunnerStatus.Yielded);

		child.Plugged = static next => next.Stick.SetAxisValue(Axis.X, 0.8);
		Edit(_Halved);
		talk.Say(RunnerMessage.ReloadCommand);
		Until(() => child.Builds == 2, "The file was not read again.");
		talk.Say("yield 1");
		Assert.Equal("cruise", RunnerMessage.ToHandover(talk.Next(RunnerStatus.Yielded).Text)!.Layers[^1]);
		Assert.True(child.Output.IsReleased);

		talk.Say("regain 1");
		talk.Next(RunnerStatus.Regained);
		talk.Say(RunnerMessage.ResumeCommand);
		Until(() => Math.Abs(child.Output.GetAxisValue(Axis.X) - 0.4) < 1e-9, "The new state does not go on.");
		Assert.Null(child.Failure);
		talk.Say(RunnerMessage.StopCommand);
		talk.Next(RunnerStatus.Stopped);
		Until(() => child.HasEnded, "The process does not end.");
	}

	[Theory]
	[InlineData("yield ", false, new uint[0])]
	[InlineData("yield 1,3", false, new uint[] { 1, 3 })]
	[InlineData("regain 16", true, new uint[] { 16 })]
	[InlineData("regain 1,3 on", true, new uint[] { 1, 3 })]
	[InlineData("regain  held", true, new uint[0])]
	public void ARequestForOutputs_IsALine(string line, bool isBack, uint[] ids)
	{
		var request = OutputsRequest.FromLine(line)!;
		Assert.Equal((isBack, line), (request.IsBack, request.ToLine()));
		Assert.Equal(ids, request.DeviceIds.Order());
		Assert.Null(OutputsRequest.FromLine(line + ",x"));
		Assert.Null(OutputsRequest.FromLine(RunnerMessage.ReleaseCommand));
	}

	[Fact]
	public void ApplyWithOtherDevices_WhileTheProfileIsPaused_StartsTheNewProcessPaused()
	{
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		run.Stick.PressButton(1);
		Until(() => run.Output.GetButtonState(1), "The button was not pressed.");
		_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
		Until(() => !run.Output.GetButtonState(1), "The profile did not pause.");

		Edit(_Routes, OtherPedals);
		Assert.True(_Supervisor.SwitchToAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken));
		var second = NextChild();

		Until(() => run.HasEnded, "The old process goes on.");
		Assert.True(second.Command.Steering.IsPaused);
		Assert.True(_Supervisor.Steering.IsPaused);
		Assert.True(RunnerMessage.ToHandover(second.Command.Handover)!.IsPaused);
		// Somebody holds the button on the new one's stick too. Paused, that presses nothing.
		second.Stick.PressButton(1);
		Thread.Sleep(100);
		Assert.Equal(0, second.Output.ButtonChanges);

		_Supervisor.Steer(default);
		Until(() => second.Output.GetButtonState(1), "The new process does not go on.");
		Assert.Empty(_Failures);
	}
}

/// <summary>A new version, other devices, another profile or another branch, while one runs or is watched.</summary>
public sealed class ChangedProfileWatchTests : ProfileWatchTestBase
{
	[Fact]
	public void ApplyThatCantBeBuilt_LeavesTheProfileRunning_AndSaysWhy()
	{
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		run.Stick.PressButton(1);
		Until(() => run.Output.GetButtonState(1), "The button was not pressed.");

		// The rudder was never assigned to a device. One that is only not connected would not stop it.
		Edit(_Routes + "," + AxisRoute("yaw", target: "z").Replace("\"stick\"", "\"rudder\""));
		_Supervisor.SwitchToAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken);

		Until(() => !_Failures.IsEmpty, "Nobody was told.");
		Assert.Contains("Rudder", Assert.Single(_Failures));
		Assert.False(run.HasEnded);
		Assert.True(run.Output.GetButtonState(1));
		Assert.NotNull(_Supervisor.Current);

		// The next state that can be built is taken.
		run.Plugged = static child => child.Stick.SetAxisValue(Axis.X, 0.8);
		Edit(_Halved);
		_Supervisor.SwitchToAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken);
		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.X) - 0.4) < 1e-9, "The new state did not take over.");
		AssertNothingStarts();
	}

	[Fact]
	public void ApplyWithOtherOutputs_StartsTheProcessAgain()
	{
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");

		Edit(_Routes, static text => text.Replace("\"buttonCount\": 16", "\"buttonCount\": 20"));
		Assert.False(_Supervisor.CanTakeOver(Entry()));
		var second = Run();

		Assert.NotSame(run, second);
		Assert.True(run.HasEnded);
	}

	[Fact]
	public void ApplyWithOtherDevices_GivesTheOutputsToANewProcess_AsTheyAre()
	{
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		run.Stick.PressButton(1);
		run.Stick.PressButton(3);
		run.Stick.PressButton(8);
		Until(() => run.Output.GetButtonState(1) && run.Synthesizer.Events.Count > 0, "The buttons were not pressed.");
		var changes = run.Output.ButtonChanges;

		Edit(_Routes, OtherPedals);
		Assert.False(_Supervisor.CanTakeOver(Entry()));
		Assert.True(_Supervisor.SwitchToAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken));
		var second = NextChild();

		Until(() => run.HasEnded, "The old process goes on.");
		Assert.False(second.HasEnded);
		Assert.Equal(Entry().Path, _Supervisor.Current?.Path);
		Assert.Empty(_Failures);
		// The old one let go of its key, but of no button: its device was given up as it was.
		Assert.Equal(["KeyDown A", "KeyUp A"], run.Synthesizer.Events.Select(static e => $"{e.Kind} {e.Key}"));
		Assert.Equal(changes, run.Output.ButtonChanges);
		Assert.True(run.Output.IsReleased);
		// It said where it was.
		var handover = RunnerMessage.ToHandover(second.Command.Handover);
		Assert.NotNull(handover);
		Assert.Equal(["main", "cruise"], handover.Layers);
		Assert.Equal([new HeldOutputButton(1, 1)], handover.HeldButtons);
		// Nobody holds the button on the new one's stick, so the new one lets go of it.
		Assert.Equal(1, second.Output.ButtonWrites);
		Assert.False(second.Output.GetButtonState(1));

		second.Stick.SetAxisValue(Axis.X, 0.5);
		Until(() => Math.Abs(second.Output.GetAxisValue(Axis.X) - 0.5) < 1e-9, "The new process does not run.");
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ApplyWithOtherDevices_KeepsAStateThatIsSwitchedOn(bool isPaused)
	{
		const string gearRoute =
			"""
			{ "kind": "button", "id": "gearOut", "layer": "main", "source": { "kind": "computed", "source": "gear" },
			  "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } }
			""";
		static string WithGear(string text) => text.Replace("\"curves\": {",
			"""
			"computed": { "gear": { "name": "Gear", "type": "buttonState", "settings": { "button": { "kind": "button", "device": "stick", "button": 4 }, "how": "toggle" } } },
			"curves": {
			""");
		Edit(_Routes + "," + gearRoute, WithGear);
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		// A button that is down when the profile starts is no press, so it has to run first.
		run.Stick.PressButton(1);
		Until(() => run.Output.GetButtonState(1), "The profile does not read its stick.");
		run.Stick.ReleaseButton(1);
		run.Stick.PressButton(4);
		Until(() => run.Output.GetButtonState(9), "The state was not switched on.");
		run.Stick.ReleaseButton(4);
		if (isPaused)
		{
			_Supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
			Until(() => !run.Output.GetButtonState(9), "The profile did not pause.");
		}

		Edit(_Routes + "," + gearRoute, static text => OtherPedals(WithGear(text)));
		Assert.True(_Supervisor.SwitchToAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken));
		var second = NextChild();

		Until(() => run.HasEnded, "The old process goes on.");
		Assert.True(RunnerMessage.ToHandover(second.Command.Handover)!.Toggles["gear"]);
		if (isPaused)
		{
			Thread.Sleep(100);
			Assert.Equal(0, second.Output.ButtonChanges);
			_Supervisor.Steer(default);
		}

		// Nobody has pressed anything on the new one's stick.
		Until(() => second.Output.GetButtonState(9), "The state is off in the new process.");
		Assert.Empty(_Failures);
	}

	[Fact]
	public void ApplyWithOtherDevices_ThatCantBeBuilt_GivesTheOutputsBack()
	{
		var run = Run();
		Until(() => run.Builds == 1 && _Supervisor.Current is not null, "The profile does not run.");
		run.Stick.PressButton(1);
		Until(() => run.Output.GetButtonState(1), "The button was not pressed.");
		var changes = run.Output.ButtonChanges;

		// The rudder was never assigned to a device. One that is only not connected would not stop it.
		Edit(_Routes + "," + AxisRoute("yaw", target: "z").Replace("\"stick\"", "\"rudder\""), OtherPedals);
		Assert.True(_Supervisor.SwitchToAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken));
		var second = NextChild();

		Until(() => second.HasEnded, "The new process goes on.");
		Until(() => !_Failures.IsEmpty, "Nobody was told.");
		Assert.Contains("Rudder", Assert.Single(_Failures));
		Assert.False(run.HasEnded);
		Assert.NotNull(_Supervisor.Current);
		// The old one has its device back and goes on. The button was never let go.
		Until(() => !run.Output.IsReleased, "The old process did not take its outputs back.");
		run.Stick.SetAxisValue(Axis.X, 0.5);
		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.X) - 0.5) < 1e-9, "The old process does not run anymore.");
		Assert.True(run.Output.GetButtonState(1));
		Assert.Equal(changes, run.Output.ButtonChanges);

		// It is still the profile's process: an Apply that it can take is taken by it.
		Edit(_Halved);
		_Supervisor.SwitchToAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken);
		Assert.True(run.HasEnded || !run.Output.IsReleased);
	}

	[Fact]
	public void AnotherProfile_CanBeWatchedWhileOneRuns()
	{
		Save("other", _Routes);
		var run = Run();
		Until(() => _Supervisor.Current is not null, "The profile does not run.");
		var page = new Page(_Hub);

		page.Subscribe("other", ["roll"]);
		var watcher = NextChild();
		page.Next("telemetry");

		Assert.True(watcher.Command.IsWatch);
		Assert.Equal("test", _Supervisor.Current?.Id);
		run.Stick.SetAxisValue(Axis.X, 0.5);
		page.AssertQuiet();

		// The page moves on to the profile that runs. Nobody wants the watcher any more.
		page.Subscribe("test", ["roll"]);
		page.Next("telemetry");
		Until(() => watcher.HasEnded, "The watcher goes on without a page.");
		AssertNothingStarts();
	}

	[Fact]
	public void PageThatShowsAnotherProfile_TakesTheWatcherAlong()
	{
		Save("other", _Routes);
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		var first = NextChild();
		page.Next("telemetry");

		page.Subscribe("other", ["roll"]);

		var second = NextChild();
		Assert.Contains("other", second.Command.Path);
		Assert.Equal("watch", Text(page.Next("telemetry"), "source"));
		Until(() => first.HasEnded, "The first watcher goes on without a page.");
		Assert.False(second.HasEnded);
	}

	/// <summary>Two windows of the editor with the same profile share what reads the devices.</summary>
	[Fact]
	public void TwoPagesWithOneProfile_BothGetItsValues_AndOneGoesOnAlone()
	{
		var (page, otherPage) = (new Page(_Hub), new Page(_Hub));
		page.Subscribe("test", ["roll"], controls: true);
		var watcher = NextChild();
		page.Next("controls");
		otherPage.Subscribe("test", ["roll"], controls: true);
		otherPage.Next("controls");

		watcher.Stick.SetAxisValue(Axis.X, 0.5);
		WaitFor(page, 0.5);
		WaitFor(otherPage, 0.5);
		watcher.Stick.PressButton(4);
		Assert.True(page.Button(4));
		Assert.True(otherPage.Button(4));

		page.Leave();
		watcher.Stick.SetAxisValue(Axis.X, 1);
		WaitFor(otherPage, 1);
		Assert.False(watcher.HasEnded);
		AssertNothingStarts();

		// Each new page makes the watcher send all values once more, so older ones can come first.
		static void WaitFor(Page page, double value)
		{
			while (Read(page.Route("roll")) != (value, value))
			{
			}
		}
	}

	/// <summary>Two windows of the editor, each with a profile of its own.</summary>
	[Fact]
	public void TwoPages_EachGetTheValuesOfTheirProfile()
	{
		Save("other", _Routes);
		var (page, otherPage) = (new Page(_Hub), new Page(_Hub));
		page.Subscribe("test", ["roll"], controls: true);
		var watcher = NextChild();
		page.Next("controls");
		otherPage.Subscribe("other", ["roll"], controls: true);
		var otherWatcher = NextChild();
		otherPage.Next("controls");

		watcher.Stick.SetAxisValue(Axis.X, 0.5);
		otherWatcher.Stick.SetAxisValue(Axis.X, -0.25);
		Assert.Equal((0.5, 0.5), Read(page.Route("roll")));
		Assert.Equal((-0.25, -0.25), Read(otherPage.Route("roll")));
		watcher.Stick.PressButton(4);
		Assert.True(page.Button(4));
		otherWatcher.Stick.PressButton(5);
		Assert.True(otherPage.Button(5));

		// An edit of one is nothing to the other.
		var revision = Edit(_Halved);
		page.Next("the new state", message => message.GetProperty("revision").GetInt32() == revision);
		Assert.Equal((2, 1), (watcher.Builds, otherWatcher.Builds));

		page.Leave();
		Until(() => watcher.HasEnded, "The first watcher goes on without a page.");
		otherWatcher.Stick.SetAxisValue(Axis.X, 1);
		Assert.Equal((1, 1), Read(otherPage.Route("roll")));
		AssertNothingStarts();
	}

	[Fact]
	public void Run_EndsOnlyTheWatcherOfItsOwnProfile()
	{
		Save("other", _Routes);
		var (page, otherPage) = (new Page(_Hub), new Page(_Hub));
		page.Subscribe("test", ["roll"]);
		var watcher = NextChild();
		page.Next("telemetry");
		otherPage.Subscribe("other", ["roll"]);
		var otherWatcher = NextChild();
		otherPage.Next("telemetry");

		var run = Run();

		Assert.Equal((true, false), (watcher.HasEnded, otherWatcher.HasEnded));
		page.Next("values of the run", static message => Text(message, "type") == "telemetry" && Text(message, "source") is null);
		run.Stick.SetAxisValue(Axis.X, 0.5);
		Assert.Equal((0.5, 0.5), Read(page.Route("roll")));
		otherWatcher.Stick.SetAxisValue(Axis.X, 0.25);
		Assert.Equal((0.25, 0.25), Read(otherPage.Route("roll")));
	}

	/// <summary>A window can show another branch than the one that runs, and wants to see the devices all the same.</summary>
	[Fact]
	public void BranchThatDoesNotRun_IsWatched_BesideTheOneThatRuns()
	{
		var text = _Store.Read("test")!;
		var branch = _Store.CreateBranch("test", BranchList.MainId, "Halved", text.Replace(AxisRoute(), AxisRoute(extra: ", \"scale\": 0.5")));
		var (page, otherPage) = (new Page(_Hub), new Page(_Hub));
		page.Subscribe("test", ["roll"]);
		var before = NextChild();
		otherPage.Subscribe(WatchKey.Of("test", branch), ["roll"], controls: true);
		var watcher = NextChild();
		Assert.Equal(0, otherPage.Next("telemetry").GetProperty("revision").GetInt32());

		var run = Run();

		Assert.Equal((true, false), (before.HasEnded, watcher.HasEnded));
		page.Next("values of the run", static message => Text(message, "type") == "telemetry" && Text(message, "source") is null);
		run.Stick.SetAxisValue(Axis.X, 0.5);
		watcher.Stick.SetAxisValue(Axis.X, 0.5);
		Assert.Equal((0.5, 0.5), Read(page.Route("roll")));
		Assert.Equal((0.5, 0.25), Read(otherPage.Route("roll")));
	}

	[Fact]
	public void NewStateOfABranch_IsWatched()
	{
		var text = _Store.Read("test")!;
		var branch = _Store.CreateBranch("test", BranchList.MainId, "From a script", text);
		var page = new Page(_Hub);
		page.Subscribe(WatchKey.Of("test", branch), ["roll"]);
		var old = NextChild();
		page.Next("telemetry");

		_Store.KeepImport("test", branch, text.Replace(AxisRoute(), AxisRoute(extra: ", \"scale\": 0.5")), "flight.cs", "Imported again");
		_Supervisor.RestartWatcher("test");

		var watcher = NextChild();
		Assert.True(old.HasEnded);
		watcher.Stick.SetAxisValue(Axis.X, 1);
		page.Next("the new scale", static message => Text(message, "type") == "telemetry" && message.GetProperty("routes").EnumerateArray().Any(static route => Read(route) == (1, 0.5)));
	}

	/// <summary>The values come from the same process, which has never stopped sending them.</summary>
	[Fact]
	public void Edit_IsWatchedByTheSameProcess_WithoutAPause()
	{
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		var watcher = NextChild();
		var first = page.Next("telemetry").GetProperty("revision").GetInt32();
		using var isReading = new ManualResetEventSlim();
		using var goOn = new ManualResetEventSlim();
		watcher.BeforeReload = () =>
		{
			isReading.Set();
			goOn.Wait(_Patience);
		};

		var revision = Edit(_Halved);

		// The new state isn't there yet, and what comes is still said to be of the old one.
		Assert.True(isReading.Wait(_Patience, TestContext.Current.CancellationToken));
		watcher.Stick.SetAxisValue(Axis.X, 0.8);
		var old = page.Next("telemetry");
		Assert.Equal(first, old.GetProperty("revision").GetInt32());
		Assert.Equal(0.8, old.GetProperty("routes")[0].GetProperty("output").GetDouble(), 3);
		goOn.Set();

		var next = page.Next("the new state", message => message.GetProperty("revision").GetInt32() == revision);
		Assert.Equal("telemetry", Text(next, "type"));
		Assert.Equal(["roll"], next.GetProperty("routes").EnumerateArray().Select(static route => Text(route, "route")));
		watcher.Stick.SetAxisValue(Axis.X, 1);
		Assert.Equal((1, 0.5), Read(page.Route("roll")));
		AssertNothingStarts();
		Assert.False(watcher.HasEnded);
	}

	[Fact]
	public void Edit_BringsNewRoutesAndControlsAgain()
	{
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll", "late"], controls: true);
		var watcher = NextChild();
		page.Next("controls");

		var revision = Edit(_Routes + "," + ButtonRoute.Replace("\"fire\"", "\"late\"").Replace("\"button\": 1", "\"button\": 4"));

		Assert.Equal((0, 0), Read(page.Route("late")));
		var controls = page.Next("controls");
		Assert.Equal((revision, true), (controls.GetProperty("revision").GetInt32(), controls.GetProperty("full").GetBoolean()));
		watcher.Throttle.SetButtonState(2, true);
		var device = Assert.Single(page.Next("controls").GetProperty("devices").EnumerateArray());
		Assert.Equal("throttle", Text(device, "device"));
		AssertNothingStarts();
	}

	/// <summary>Where an axis rests decides how it is read. No process has to be started for that either.</summary>
	[Fact]
	public void EditOfADeviceAxis_IsTakenOverToo()
	{
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		NextChild();
		page.Next("telemetry");

		var revision = Edit(_Routes, static text => text.Replace("\"name\": \"Right stick\",", "\"name\": \"Right stick\", \"axes\": { \"x\": { \"neutral\": { \"kind\": \"min\" } } },"));

		page.Next("the new state", message => message.GetProperty("revision").GetInt32() == revision);
		AssertNothingStarts();
	}

	/// <summary>Whoever edits a mode has it active, and wants to see its values right after the edit.</summary>
	[Fact]
	public void Edit_LeavesTheModeAsItIs()
	{
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		var watcher = NextChild();
		page.Next("telemetry");
		watcher.Stick.PressButton(8);
		Assert.Equal("cruise", Text(page.Next("layer.changed"), "layer"));
		watcher.Stick.ReleaseButton(8);

		var revision = Edit(_Halved);

		var next = page.Next("the new state", message => Text(message, "type") == "telemetry" && message.GetProperty("revision").GetInt32() == revision);
		Assert.Equal("cruise", Text(next, "layer"));
		JsonElement changed;
		var clock = System.Diagnostics.Stopwatch.StartNew();
		do
		{
			Assert.True(clock.Elapsed < _Patience, "The mode did not change.");
			// Each time, because it may read the last state twice, which brings new fake devices.
			watcher.Stick.PressButton(8);
		} while (!page.TryNext("layer.changed", out changed));

		Assert.Equal(("main", "cruise"), (Text(changed, "layer"), Text(changed, "previous")));
	}

	[Fact]
	public void ManyEdits_EndWithTheLastOne()
	{
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		var watcher = NextChild();
		page.Next("telemetry");
		var revision = 0;
		for (var number = 1; number <= 10; number++)
		{
			revision = Edit(_Routes.Replace(AxisRoute(), AxisRoute(extra: $", \"scale\": 0.{number:00}")));
		}

		page.Next("the last state", message => message.GetProperty("revision").GetInt32() == revision);
		Assert.Null(watcher.Failure);
		(double?, double?) values;
		do
		{
			// Each time, because it may read the last state twice, which brings new fake devices.
			watcher.Stick.SetAxisValue(Axis.X, 1);
			values = Read(page.Route("roll"));
		} while (values.Item1 != 1);

		Assert.Equal((1, 0.1), values);
		AssertNothingStarts();
		Assert.Null(watcher.Failure);
	}

	/// <summary>The devices and outputs are declared for the whole process, so a change there needs a new one.</summary>
	[Theory]
	[InlineData("00000003-0000-0000-0000-504944564944", "00000004-0000-0000-0000-504944564944")]
	[InlineData("\"buttonCount\": 16", "\"buttonCount\": 17")]
	public void OtherDevices_NeedANewProcess(string before, string after)
	{
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		var old = NextChild();
		page.Next("telemetry");

		var revision = Edit(_Routes, text => text.Replace(before, after));

		NextChild();
		Assert.True(old.HasEnded);
		Assert.Equal(1, old.Builds);
		page.Next("the new state", message => message.GetProperty("revision").GetInt32() == revision);
	}

	[Fact]
	public void EditThatCantRun_EndsTheWatcher_AndTheNextOneStartsIt()
	{
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		var old = NextChild();
		page.Next("telemetry");

		// The rudder was never assigned to a device. One that is only not connected would not stop it.
		Edit(AxisRoute().Replace("\"stick\"", "\"rudder\""));
		Until(() => old.HasEnded, "It goes on with values that aren't true anymore.");
		AssertNothingStarts();
		Edit(_Halved);

		NextChild();
		page.Next("telemetry");
		Assert.Empty(_Failures);
	}

	[Fact]
	public void Run_EndsAWatcherThatHasReadItsFileAgain()
	{
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		var watcher = NextChild();
		page.Next("telemetry");
		var revision = Edit(_Halved);
		page.Next("the new state", message => message.GetProperty("revision").GetInt32() == revision);

		var running = Run();

		Assert.False(running.Command.IsWatch);
		Assert.True(watcher.HasEnded);
	}

	[Theory]
	[InlineData("\"output\": \"vjoy\"", "\"output\": \"nowhere\"", "problems")]
	// Without an axis of this name, the file can't be read at all.
	[InlineData("\"axis\": \"x\"", "\"axis\": \"nonsense\"", "missing")]
	public void ProfileThatCantRun_IsNotWatched_AndOnlyItsPageIsTold(string before, string after, string reason)
	{
		Assert.Contains(before, AxisRoute());
		Save("test", AxisRoute().Replace(before, after));
		var page = new Page(_Hub);

		page.Subscribe("test", ["roll"]);
		page.Subscribe("test", ["fire"]);
		AssertNothingStarts();
		Assert.Empty(_Failures);
		Assert.Equal(reason, Text(page.Next("telemetry.state"), "reason"));

		Save("test", _Routes);
		_Supervisor.RestartWatcher("test");
		NextChild();
		page.Next("the reason is gone", static message => Text(message, "type") == "telemetry.state" && Text(message, "reason") is null);
		page.Next("telemetry");
	}

	/// <summary>A device is missing, which only the process finds out.</summary>
	[Fact]
	public void WatcherThatFails_IsNotStartedOverAndOver()
	{
		Save("test", AxisRoute().Replace("\"stick\"", "\"rudder\""));
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		var watcher = NextChild();
		Until(() => watcher.HasEnded, "It runs without its device.");
		var state = page.Next("telemetry.state");
		Assert.Equal("failed", Text(state, "reason"));
		Assert.Contains("Rudder", Text(state, "text"));

		page.Subscribe("test", ["fire"]);
		page.Subscribe("test", ["roll"]);

		AssertNothingStarts(400);
		Assert.Empty(_Failures);
	}

	[Fact]
	public async Task EndOfTheApp_EndsTheWatcher()
	{
		var page = new Page(_Hub);
		page.Subscribe("test", ["roll"]);
		var watcher = NextChild();
		page.Next("telemetry");

		await _Supervisor.DisposeAsync();

		Assert.True(watcher.HasEnded);
		page.Subscribe("test", ["fire"]);
		AssertNothingStarts();
	}
}
