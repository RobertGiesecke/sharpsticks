using SharpSticks.InputAbstractions;
using SharpSticks.OutputAbstractions;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>A profile's process from start to end, for any devices.</summary>
internal static class RunnerLoop
{
	/// <returns>The exit code.</returns>
	public static int Run<TInputDevice, TOutputDevice>(Func<ProfileRuntime<TInputDevice, TOutputDevice>> build, IRunnerHost host)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		using var stop = new CancellationTokenSource();
		using var hostStop = host.StopWhenAsked(stop);
		try
		{
			using var profile = build();
			host.OfferTelemetry(profile.ReportTo);
			host.Report(new(RunnerStatus.Running));
			profile.Run(stop.Token);
		}
		// Everything ends up here on purpose: the message is all that the user gets to see.
		catch (Exception exception)
		{
			host.Report(new(RunnerStatus.Failed, exception.Message));
			return 1;
		}

		host.Report(new(RunnerStatus.Stopped));
		return 0;
	}
}
