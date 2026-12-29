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
				outputs ??= ProfileRuntime.KeepOutputs<PlatformDefaultOutputDevice>(), settings: new() { EnableLiveTuning = host.WantsTuning, KeepOutputValues = host.Handover is not null }, options: host.Options),
			host, () => outputs);
	}
}
