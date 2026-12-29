using System.Runtime.InteropServices;

namespace SharpSticks.App;

/// <summary>Runs one profile in this process.</summary>
internal static class ProfileRunner
{
	/// <param name="path">The profile's file.</param>
	/// <param name="host">Whoever started it.</param>
	/// <param name="isWatch">Nothing reaches an output device, the mouse or the keyboard.</param>
	public static int Run(string path, IRunnerHost host, bool isWatch = false)
	{
		if (isWatch)
		{
			return RunnerLoop.Run(() => ProfileRuntime.Watch<PlatformDefaultInputDevice>(LoadedProfile.Load(path)), host);
		}

		// Kept open over the states of the profile, so that an Apply doesn't let go of anything. Made by the first build,
		// where a failure becomes a message.
		ProfileOutputs<PlatformDefaultOutputDevice>? outputs = null;
		return RunnerLoop.Run(
			() => ProfileRuntime.Build<PlatformDefaultInputDevice, PlatformDefaultOutputDevice>(LoadedProfile.Load(path),
				outputs ??= ProfileRuntime.KeepOutputs<PlatformDefaultOutputDevice>(), options: host.Options),
			host, () => outputs);
	}
}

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
