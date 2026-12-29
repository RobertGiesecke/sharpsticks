using System.Runtime.InteropServices;
// Also a global using of the app, but the built programs compile this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>For a person at a terminal.</summary>
internal sealed class ConsoleRunnerHost : IRunnerHost
{
	public void Report(RunnerMessage message)
	{
		switch (message.Status)
		{
			case RunnerStatus.Running:
				Console.WriteLine("The profile is running. Press Ctrl+C to stop.");
				break;
			case RunnerStatus.Failed:
				Console.Error.WriteLine(message.Text);
				break;
		}
	}

	/// <summary>No editor watches this profile, so it runs without the means for it.</summary>
	public void OfferTelemetry(Func<TelemetrySink, TelemetryReporter> report)
	{
	}

	public IDisposable StopWhenAsked(CancellationTokenSource stop) => new Signals(stop);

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
