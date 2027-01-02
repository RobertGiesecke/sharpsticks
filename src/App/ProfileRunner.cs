namespace SharpSticks.App;

/// <summary>Runs one profile in this process.</summary>
internal static class ProfileRunner
{
	/// <summary>Only reads the inputs: nothing reaches an output device, the mouse or the keyboard.</summary>
	/// <param name="path">The profile's file.</param>
	/// <param name="deviceFolder">Where its device file is. Null if it is beside the profile.</param>
	/// <param name="host">Whoever started it.</param>
	public static int Watch(string path, string? deviceFolder, IRunnerHost host) =>
		RunnerLoop.Run(() => ProfileRuntime.Watch<PlatformDefaultInputDevice>(LoadedProfile.Load(path, deviceFolder).WithThisPc()), host);

	/// <param name="path">The profile's file.</param>
	/// <param name="host">Whoever started it.</param>
	public static int Run(string path, IRunnerHost host)
	{
		// Kept open over the states of the profile, so that an Apply doesn't let go of anything. Made by the first build,
		// where a failure becomes a message.
		ProfileOutputs<PlatformDefaultOutputDevice>? outputs = null;
		return RunnerLoop.Run(
			() => ProfileRuntime.Build<PlatformDefaultInputDevice, PlatformDefaultOutputDevice>(LoadedProfile.Load(path).WithThisPc(),
				outputs ??= ProfileRuntime.KeepOutputs<PlatformDefaultOutputDevice>(), settings: new() { EnableLiveTuning = host.WantsTuning, KeepOutputValues = host.Handover is not null }, options: host.Options),
			host, () => outputs);
	}
}
