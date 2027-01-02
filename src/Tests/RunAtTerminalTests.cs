using SharpSticks.App;
using SharpSticks.Profiles;
using SharpSticks.Testing;

namespace SharpSticks.Tests;

/// <summary>What <c>sharpsticks run</c> says in a terminal about the devices of a profile.</summary>
public sealed class RunAtTerminalTests
{
	private static readonly Guid Stick = new("00000001-0000-0000-0000-504944564944");

	/// <summary>The one for a terminal, which a test can stop and read.</summary>
	private sealed class Terminal : IRunnerHost
	{
		private readonly StringWriter _Text = new();
		private readonly ConsoleRunnerHost _Host;
		private readonly TaskCompletionSource<CancellationTokenSource> _Stop = new();

		public Terminal() => _Host = new(TextWriter.Synchronized(_Text));

		public string[] Lines => _Text.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
		public void Stop() => _Stop.Task.Result.Cancel();

		public void Report(RunnerMessage message) => _Host.Report(message);
		public void OfferTelemetry(Func<TelemetrySink, TelemetryReporter> report) => _Host.OfferTelemetry(report);
		public void WaitsFor(ImmutableArray<string> names) => _Host.WaitsFor(names);
		public void ReportDevice(ProfileDeviceEvent change) => _Host.ReportDevice(change);

		public IDisposable StopWhenAsked(CancellationTokenSource stop)
		{
			_Stop.SetResult(stop);
			return new StringReader(string.Empty);
		}
	}

	/// <param name="isNamed">Whether the user has given the device a name.</param>
	private static string Profile(bool isNamed) => ProfileTestData.Json(ProfileTestData.ButtonRoute)
		.Replace("\"productName\": \"Stick\", \"productGuid\": \"00000001-0000-0000-0000-504944564944\"", "\"productName\": \"Test stick\"", StringComparison.Ordinal)
		.Replace("\"name\": \"Right stick\",", isNamed ? "\"name\": \"Right stick\"," : string.Empty, StringComparison.Ordinal);

	/// <param name="keepsOutputs">As the app runs it. A program with the user's code runs it without.</param>
	private static void Run(bool isNamed, bool keepsOutputs, FakePlugBoard board, Action<Terminal> act)
	{
		using var fakes = new FakeDeviceManager();
		fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddAxis(Axis.Rx).AddAxis(Axis.Ry).AddAxis(Axis.Rz).AddButtons(16).Build();
		var terminal = new Terminal();
		var kept = keepsOutputs ? new ProfileOutputs<FakeOutputDevice>(fakes.OutputDeviceFactory) : null;
		var running = Task.Run(() => RunnerLoop.Run(
			() => ProfileRuntime.Build(ProfileTestData.Load(Profile(isNamed)), board, kept?.Devices ?? fakes.OutputDeviceFactory, kept: kept), terminal, kept is null ? null : () => kept));
		try
		{
			act(terminal);
		}
		finally
		{
			terminal.Stop();
			Assert.Equal(0, running.WaitAsync(FromSeconds(10)).GetAwaiter().GetResult());
		}
	}

	private static void Until(Terminal terminal, params string[] lines)
	{
		SpinWait.SpinUntil(() => terminal.Lines.Length >= lines.Length, Patience.Limit);
		Assert.Equal(lines, terminal.Lines);
	}

	[Theory]
	[InlineData(false, true)]
	[InlineData(true, true)]
	[InlineData(true, false)]
	public void ADeviceThatIsNotThere_IsSaidOnce_AndAgainWhenItComesAndGoes(bool isNamed, bool keepsOutputs)
	{
		const string running = "The profile is running. Press Ctrl+C to stop.";
		var name = isNamed ? "Right stick" : "Test stick";
		using var board = new FakePlugBoard();
		Run(isNamed, keepsOutputs, board, terminal =>
		{
			Until(terminal, running, $"Waiting for {name}.");
			var stick = board.Add("Test stick", Stick);
			Until(terminal, running, $"Waiting for {name}.", $"{name} is there now.");
			board.Announce();
			board.Unplug(stick);
			Until(terminal, running, $"Waiting for {name}.", $"{name} is there now.", $"{name} is gone. Waiting for it.");
			board.PlugIn(stick);
			Until(terminal, running, $"Waiting for {name}.", $"{name} is there now.", $"{name} is gone. Waiting for it.", $"{name} is there now.");
		});
	}

	[Fact]
	public void TwoDevicesWithTheName_SayWhyNoneIsUsed()
	{
		using var board = new FakePlugBoard();
		board.Add("Test stick", Stick).DeviceId = 7;
		board.Add("Test stick", Stick).DeviceId = 8;
		Run(isNamed: false, keepsOutputs: true, board, static terminal => Until(terminal, "The profile is running. Press Ctrl+C to stop.", "Waiting for Test stick.",
			"2 connected devices could be Test stick, so none of them is used for it. Unplug the others, or choose the right one in the editor and run the profile again."));
	}

	[Fact]
	public void WhenEverythingIsThere_NothingIsSaidAboutIt()
	{
		using var board = new FakePlugBoard();
		board.Add("Test stick", Stick);
		Run(isNamed: false, keepsOutputs: true, board, static terminal => Until(terminal, "The profile is running. Press Ctrl+C to stop."));
	}

	[Fact]
	public void SeveralDevices_AreOneLine()
	{
		using var text = new StringWriter();
		var host = new ConsoleRunnerHost(text);
		host.WaitsFor(["Stick", "Pedals", "Throttle"]);
		Assert.Equal("Waiting for Stick, Pedals and Throttle.", text.ToString().TrimEnd());
		Assert.Equal("Only one connected device could be Left or Right, so it isn't used. Choose in the editor which one it is, and run the profile again.",
			ConsoleRunnerHost.TextOf(new()
			{
				Kind = DeviceEventKind.NeedsChoice, Aliases = ["l", "r"], Names = ["Left", "Right"],
				Candidates = [new() { ProductName = "Stick", ProductGuid = Stick }],
			}));
	}
}
