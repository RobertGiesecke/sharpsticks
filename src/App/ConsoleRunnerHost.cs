using System.Collections.Immutable;
using System.Runtime.InteropServices;
using SharpSticks.OutputAbstractions;
// Also a global using of the app, but the built programs compile this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>For a person at a terminal.</summary>
/// <param name="output">Where it is said how the profile goes. The console if null.</param>
internal sealed class ConsoleRunnerHost(TextWriter? output = null) : IRunnerHost
{
	private TextWriter Out => output ?? Console.Out;

	public void Report(RunnerMessage message)
	{
		switch (message.Status)
		{
			case RunnerStatus.Running:
				Out.WriteLine("The profile is running. Press Ctrl+C to stop.");
				break;
			case RunnerStatus.Failed:
				Console.Error.WriteLine(message.Text);
				break;
		}
	}

	public void WaitsFor(ImmutableArray<string> names) => Out.WriteLine($"Waiting for {Join(names, "and")}.");

	public void ReportProblems(ImmutableArray<string> texts)
	{
		foreach (var text in texts)
		{
			Out.WriteLine(text);
		}
	}

	/// <summary>Each change once: whoever reports them doesn't repeat itself.</summary>
	public void ReportDevice(ProfileDeviceEvent change) => Out.WriteLine(TextOf(change));

	internal static string TextOf(ProfileDeviceEvent change) => change switch
	{
		{ Kind: DeviceEventKind.Lost } => $"{change.Names[0]} is gone. Waiting for it.",
		{ Kind: DeviceEventKind.Reconnected } => $"{change.Names[0]} is there now.",
		{ Candidates.Length: 1 } => $"Only one connected device could be {Join(change.Names, "or")}, so it isn't used. Choose in the editor which one it is, and run the profile again.",
		_ => $"{change.Candidates.Length} connected devices could be {Join(change.Names, "or")}, so none of them is used for it. Unplug the others, or choose the right one in the editor and run the profile again.",
	};

	/// <summary>"A", "A and B", "A, B and C".</summary>
	private static string Join(ImmutableArray<string> names, string last) =>
		names is [.. var first, var end] && !first.IsEmpty ? $"{string.Join(", ", first)} {last} {end}" : string.Join(", ", names);

	/// <summary>No editor watches this profile, so it runs without the means for it.</summary>
	public void OfferTelemetry(Func<TelemetrySink, TelemetryReporter> report)
	{
	}

	private CancellationTokenSource? _Stop;

	/// <summary>A step can end the profile. Only the app can start another one.</summary>
	public ProfileRunOptions Options => new() { Stop = () => RunnerStop.Cancel(_Stop) };

	public IDisposable StopWhenAsked(CancellationTokenSource stop)
	{
		_Stop = stop;
		return new Signals(stop);
	}

	private sealed class Signals : IDisposable
	{
		private readonly CancellationTokenSource _Stop;
		private readonly PosixSignalRegistration _Interrupt;
		private readonly PosixSignalRegistration _Terminate;

		public Signals(CancellationTokenSource stop)
		{
			_Stop = stop;
			_Interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
			_Terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
		}

		private void Stop(PosixSignalContext context)
		{
			// Not cancelled, the process would end before the outputs are released.
			context.Cancel = true;
			_Stop.Cancel();
		}

		public void Dispose()
		{
			_Interrupt.Dispose();
			_Terminate.Dispose();
		}
	}
}
