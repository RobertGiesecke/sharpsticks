using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using SharpSticks.App;
using SharpSticks.InputSynthesis;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>
/// While pages show live values and nobody clicks, the app makes no garbage: a collection would stop everything in it, and
/// there is nothing to collect.
/// </summary>
/// <remarks>
/// Counted over all threads of a process of its own, because the values change threads on the way and the other tests make
/// garbage all the time. That process is this program with only the test <see cref="Run"/>.
/// </remarks>
public sealed class LiveGarbageTests
{
	private const string PagesVariable = "SHARPSTICKS_TEST_PAGES";
	private const string ResultVariable = "SHARPSTICKS_TEST_RESULT";

	// Until the arrays are there and every method is compiled for good.
	private const int WarmUp = 5_000;
	private const int Messages = 20_000;

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	public Task LiveValues_LeaveNothingToCollect(int pages) => CountAsync($"{typeof(LiveGarbageTests).FullName}.{nameof(Run)}", pages);

	/// <summary>The same with a real connection, which has its own way to send.</summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	public Task LiveValues_LeaveNothingToCollect_OverARealConnection(int pages) => CountAsync($"{typeof(LiveGarbageTests).FullName}.{nameof(RunOverSockets)}", pages);

	/// <summary>In the process of the profile a collection would even stop the frames.</summary>
	[Fact]
	public Task AProfileThatIsWatched_LeavesNothingToCollect() => CountAsync($"{typeof(LiveGarbageTests).FullName}.{nameof(RunProfile)}", 0);

	/// <param name="test">The test that runs in a process of its own, and calls <see cref="MeasureAsync"/>.</param>
	/// <param name="pages">For that test.</param>
	internal static async Task CountAsync(string test, int pages)
	{
		var result = Path.GetTempFileName();
		try
		{
			var program = Path.Combine(AppContext.BaseDirectory, "SharpSticks.Tests" + (OperatingSystem.IsWindows() ? ".exe" : null));
			using var process = Process.Start(new ProcessStartInfo(program, ["-explicit", "only", "-method", test, "-noLogo"])
			{
				RedirectStandardOutput = true,
				CreateNoWindow = true,
				Environment = { [PagesVariable] = pages.ToString(CultureInfo.InvariantCulture), [ResultVariable] = result },
			})!;
			var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken).WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
			await process.WaitForExitAsync(TestContext.Current.CancellationToken);
			Assert.True(process.ExitCode == 0, output);

			var numbers = (await File.ReadAllTextAsync(result, TestContext.Current.CancellationToken)).Split(' ').Select(static number => long.Parse(number, CultureInfo.InvariantCulture)).ToArray();
			TestContext.Current.TestOutputHelper?.WriteLine($"{numbers[0] / (double)Messages:0.00} bytes for each message, {numbers[1]} collections");
			// Whatever else runs in a process makes a little, up to 20 KB and not more with more messages.
			Assert.InRange(numbers[0], 0, 2 * Messages);
			// The collections are only written down: so little can't cause one, but a PC that is short of memory can.
		}
		finally
		{
			File.Delete(result);
		}
	}

	/// <summary>The whole way through the app, with a made-up process at one end and made-up browsers at the other.</summary>
	[Fact(Explicit = true)]
	public Task Run() => RunAsync(async (server, key, pages, child) =>
	{
		Browser[] browsers = [..Enumerable.Range(0, pages).Select(_ => new Browser(key))];
		var talks = browsers.Select(browser => server.TalkAsync(browser)).ToArray();
		foreach (var browser in browsers)
		{
			browser.Subscribed.Wait(Patience.Limit);
		}

		SemaphoreSlim[] received = [..browsers.Select(static browser => browser.Received)];
		await MeasureAsync(count => SendAll(child, received, count));
		foreach (var browser in browsers)
		{
			browser.Close();
		}

		await Task.WhenAll(talks).WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
	});

	/// <summary>The same with the pages at the other end of real connections.</summary>
	[Fact(Explicit = true)]
	public Task RunOverSockets() => RunAsync(async (server, key, pages, child) =>
	{
		server.Start();
		SocketPage[] browsers = [..Enumerable.Range(0, pages).Select(_ => new SocketPage(server, static message => message.SequenceEqual(_Values)))];
		foreach (var browser in browsers)
		{
			foreach (var request in Requests(key))
			{
				browser.Send(request);
				Assert.True(browser.Replies.Wait(Patience.Limit));
			}
		}

		SemaphoreSlim[] received = [..browsers.Select(static browser => browser.Received)];
		await MeasureAsync(count => SendAll(child, received, count));
		foreach (var browser in browsers)
		{
			browser.Dispose();
		}
	});

	private static async Task RunAsync(Func<EditorServer, string, int, Child, Task> measure)
	{
		var folder = Directory.CreateTempSubdirectory("sharpsticks-tests-");
		try
		{
			await File.WriteAllTextAsync(Path.Combine(folder.FullName, "test.sharpsticks.json"), Json(AxisRoute()), TestContext.Current.CancellationToken);
			var child = new Child();
			await using var supervisor = new ProfileSupervisor(_ => child, null);
			var store = new ProfileStore(new ProfileCatalog(folder.FullName), () => supervisor.Current);
			var hub = new TelemetryHub(store.Revision);
			supervisor.ReportTo(hub, store.FindWatched);
			await supervisor.SwitchToAsync(store.Find("test")!);
			var address = new EditorAddress();
			using var server = new EditorServer(folder.FullName, store, services: new() { Telemetry = hub }, address: address);
			var pages = int.TryParse(Environment.GetEnvironmentVariable(PagesVariable), CultureInfo.InvariantCulture, out var asked) ? asked : 1;
			await measure(server, address.Current, pages, child);
			child.Kill();
		}
		finally
		{
			folder.Delete(recursive: true);
		}
	}

	/// <summary>From the frames of a profile to its pipe.</summary>
	[Fact(Explicit = true)]
	public async Task RunProfile()
	{
		const string Stick = "\"kind\": \"axis\", \"device\": \"stick\"";
		var profile = Load(Json(string.Join(",", AxisRoute(), ButtonRoute,
			$$"""
			{ "kind": "fineAxis", "id": "fine", "layer": "main", "source": { {{Stick}}, "axis": "y" }, "coarse": { "output": "vjoy", "axis": "z" }, "fine": { "output": "vjoy", "axis": "rx" }, "fineScale": 0.4,
			  "modifier": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.5 }, "factors": [ { "kind": "axisValue", "source": { {{Stick}}, "axis": "z" } } ] } }
			""",
			"""{ "kind": "button", "id": "key", "layer": "main", "source": { "kind": "key", "key": "G" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 8 } }""",
			"""{ "kind": "button", "id": "state", "layer": "main", "source": { "kind": "computed", "source": "zone" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 11 } }""",
			"""
			{ "kind": "macro", "id": "macro", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 2 },
			  "onPress": [ { "kind": "pressKey", "key": "W" }, { "kind": "press", "output": "vjoy", "button": 5 } ], "onRelease": [ { "kind": "releaseKey", "key": "W" }, { "kind": "release", "output": "vjoy", "button": 5 } ] }
			"""), """{ "id": "landing", "name": "Landing" }""", """{ "kind": "hold", "id": "hold", "source": { "kind": "button", "device": "stick", "button": 7 }, "layer": "landing" }""")
			.Replace("\"curves\": {", $$"""
			"computed": { "zone": { "type": "axisZone", "settings": { "axis": { {{Stick}}, "axis": "x" }, "min": 0.5, "max": 1 } } }, "curves": {
			"""));
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).AddHats(1).Build();
		fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Z).AddAxis(Axis.Rx).AddButtons(16).Build();
		var compiled = ProfileCompiler.Compile(profile, DeviceMatching.AssignIds(profile.Devices, DeviceMatching.Windows));
		var runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = compiled.Name, ConnectedDevices = fakes.InputDevices, OutputDeviceFactory = fakes.OutputDeviceFactory, InputSynthesizer = new NoInput(),
			TimeSource = fakes.TimeSource, HostInput = fakes.HostInput, MainLayer = compiled.MainLayer, Layers = compiled.Layers, Routes = compiled.Routes,
		});
		using var running = new ProfileRuntime<FakeJoystickDevice, FakeOutputDevice>(runtime, null, compiled.Origins, ImmutableDictionary<int, string>.Empty.Add(0, "stick"))
		{
			ComputedSources = compiled.ComputedSources,
			OutputIds = profile.Document.Outputs!.ToImmutableDictionary(static output => output.Value.DeviceId, static output => output.Key),
		};
		var watch = new TelemetryWatch { Routes = [..profile.Document.Routes!.Value.Select(static route => route.Id)], MaxHz = 240, Revision = 1, Controls = true, Number = 1, Profile = "test" };
		using var pipe = new CountingStream();
		var host = new SupervisedRunnerHost(new StringReader(watch.ToLine()), pipe);
		using var stop = new CancellationTokenSource();
		using var asked = host.StopWhenAsked(stop);
		host.OfferTelemetry(running.ReportTo);
		var frame = 0;
		await MeasureAsync(count =>
		{
			var clock = Stopwatch.StartNew();
			for (var written = 0; written < count; frame++)
			{
				Assert.True(clock.Elapsed < Patience.Limit);
				stick.SetAxisValue(Axis.X, frame % 200 / 100.0 - 1.0);
				stick.SetAxisValue(Axis.Y, frame % 300 / 150.0 - 1.0);
				stick.SetAxisValue(Axis.Z, frame % 700 / 350.0 - 1.0);
				stick.SetButtonState(frame % 8 + 1, frame % 16 < 8);
				stick.SetHat(1, frame % 9 == 8 ? null : (HatDirection)(frame % 9));
				fakes.TimeSource.Advance(DefaultFrameTime);
				runtime.ProcessFrame();
				// None comes for a frame that is too soon after the one before.
				if (pipe.Written.Wait(5))
				{
					written++;
				}
			}
		});
	}

	internal static async Task MeasureAsync(Action<int> send)
	{
		send(WarmUp);
		// What isn't collected by now would be counted with a collection of the messages.
		GC.Collect();
		var collections = GC.CollectionCount(0);
		var start = GC.GetTotalAllocatedBytes(precise: true);
		send(Messages);
		var bytes = GC.GetTotalAllocatedBytes(precise: true) - start;
		collections = GC.CollectionCount(0) - collections;
		if (Environment.GetEnvironmentVariable(ResultVariable) is { } file)
		{
			await File.WriteAllTextAsync(file, string.Create(CultureInfo.InvariantCulture, $"{bytes} {collections}"), TestContext.Current.CancellationToken);
		}
	}

	/// <summary>The fake one keeps a list of what it was asked to do.</summary>
	private sealed class NoInput : IInputSynthesizer
	{
		public void KeyDown(Key key) { }
		public void KeyUp(Key key) { }
		public void MouseButtonDown(OutputMouseButton button) { }
		public void MouseButtonUp(OutputMouseButton button) { }
		public void MoveMouseRelative(int dx, int dy) { }
		public void MoveMouseAbsolute(double x, double y) { }
		public void Scroll(int vertical, int horizontal, MouseScrollUnit unit = MouseScrollUnit.Notch) { }
		public void Flush() { }
	}

	private sealed class CountingStream : MemoryStream
	{
		public SemaphoreSlim Written { get; } = new(0);
		public override void Write(ReadOnlySpan<byte> buffer) => Written.Release();
		public override void Write(byte[] buffer, int offset, int count) => Written.Release();
	}

	/// <summary>One after the other, so that every thread on the way waits for each of them.</summary>
	private static void SendAll(Child child, SemaphoreSlim[] pages, int count)
	{
		for (var number = 0; number < count; number++)
		{
			child.Send();
			foreach (var received in pages)
			{
				Assert.True(received.Wait(Patience.Limit));
			}
		}
	}

	/// <summary>Runs, and says the same again and again.</summary>
	private sealed class Child : IRunnerProcess
	{
		private readonly FrameStream _Frames = new();
		private readonly TaskCompletionSource _Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public void Send() => _Frames.Wanted.Release();

		public TextWriter Input { get; } = TextWriter.Null;
		public TextReader Output => TextReader.Null;
		Stream IRunnerProcess.Frames => _Frames;
		public TextReader Errors => TextReader.Null;
		public Task WaitForExitAsync() => _Ended.Task;

		public void Kill()
		{
			_Frames.IsOver = true;
			_Frames.Wanted.Release();
			_Ended.TrySetResult();
		}

		public void Dispose()
		{
		}
	}

	private sealed class FrameStream : MemoryStream
	{
		private readonly byte[] _Status = Frame(RunnerFrameKind.Status, new RunnerMessage(RunnerStatus.Running).ToContent());
		private readonly byte[] _Live = Frame(RunnerFrameKind.Live, _Values);
		private bool _HasStarted;

		public SemaphoreSlim Wanted { get; } = new(0);
		public volatile bool IsOver;

		private static byte[] Frame(RunnerFrameKind kind, ReadOnlySpan<byte> content)
		{
			var stream = new MemoryStream();
			new RunnerFrameWriter(stream).Write(kind, content);
			return stream.ToArray();
		}

		public override int Read(byte[] buffer, int offset, int count)
		{
			if (!_HasStarted)
			{
				_HasStarted = true;
				_Status.CopyTo(buffer, offset);
				return _Status.Length;
			}

			Wanted.Wait();
			if (IsOver)
			{
				return 0;
			}

			_Live.CopyTo(buffer, offset);
			return _Live.Length;
		}
	}

	private static readonly byte[] _Values = Values();

	private static byte[] Values()
	{
		var layout = new LiveLayout { Number = 1, Profile = "test", Modes = ["main"], Routes = [new("roll", false, [])] };
		var writer = new LiveMessageWriter();
		writer.BeginRoutes(layout, false, 1.5, 0);
		writer.AddRoute(0, new() { Active = true, Available = true, Raw = 16384, RawMin = -32767, RawMax = 32767, Normalized = 0.5, Scaled = 0.25, Modified = 0.25, Output = 0.25 });
		return writer.Written.ToArray();
	}

	/// <summary>What a page asks before it gets values.</summary>
	private static string[] Requests(string key) =>
	[
		$$"""{ "type": "hello", "id": 1, "protocol": {{EditorSession.ProtocolVersion}}, "token": "{{key}}" }""",
		"""{ "type": "telemetry.subscribe", "id": 2, "profile": "test", "routes": ["roll"], "maxHz": 60 }""",
	];

	/// <summary>Asks for the values and takes them.</summary>
	private sealed class Browser(string key) : WebSocket
	{
		private readonly ConcurrentQueue<string> _Requests = new(Requests(key));

		private readonly TaskCompletionSource<WebSocketReceiveResult> _Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private int _Replies;
		private WebSocketState _State = WebSocketState.Open;

		public ManualResetEventSlim Subscribed { get; } = new();
		public SemaphoreSlim Received { get; } = new(0);

		public override WebSocketCloseStatus? CloseStatus => null;
		public override string? CloseStatusDescription => null;
		public override WebSocketState State => _State;
		public override string? SubProtocol => null;

		public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
		{
			if (!_Requests.TryDequeue(out var request))
			{
				return _Closed.Task;
			}

			var length = Encoding.UTF8.GetBytes(request, buffer.AsSpan());
			return Task.FromResult(new WebSocketReceiveResult(length, WebSocketMessageType.Text, true));
		}

		public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
		{
			if (buffer.Span.SequenceEqual(_Values))
			{
				Received.Release();
			}
			else if (++_Replies == 2)
			{
				Subscribed.Set();
			}

			return ValueTask.CompletedTask;
		}

		public void Close()
		{
			_State = WebSocketState.CloseReceived;
			_Closed.SetResult(new(0, WebSocketMessageType.Close, true));
		}

		public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
			SendAsync(buffer.AsMemory(), messageType, endOfMessage, cancellationToken).AsTask();

		public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
		public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;

		public override void Abort()
		{
		}

		public override void Dispose()
		{
		}
	}
}
